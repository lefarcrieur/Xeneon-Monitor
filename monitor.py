#!/usr/bin/env python3
"""
monitor.py — serveur local de monitoring pour le Xeneon Edge.

Sources de données :
  - LibreHardwareMonitor (Remote Web Server, port 8085)
                                      -> températures, puissances CPU/GPU
  - nvidia-smi                        -> charge GPU, puissance, VRAM, températures
  - PresentMon                        -> FPS, 1 % low, 0.1 % low, temps par frame
  - psutil                            -> CPU, RAM, disques, réseau, processus
  - ping                              -> latence, gigue, perte vers plusieurs cibles

Expose GET /stats (JSON) et GET / (la page) sur http://127.0.0.1:8770
"""
from __future__ import annotations

import ctypes
import json
import os
import platform
import re
import shutil
import socket
import subprocess
import sys
import threading
import urllib.parse
import urllib.request
import time
from collections import deque
from pathlib import Path

try:
    import psutil
except ImportError:
    print("psutil manquant.  ->  pip install psutil", file=sys.stderr)
    raise

# --------------------------------------------------------------------------- #
#  Configuration
# --------------------------------------------------------------------------- #
HERE = Path(__file__).resolve().parent
PORT = 8770
HOST = "127.0.0.1"

PING_TARGETS = [
    ("Cloudflare 1.1.1.1", "1.1.1.1"),
    ("Google 8.8.8.8", "8.8.8.8"),
    ("Riot EU-West", "104.160.141.3"),
    ("Steam CDN Paris", "185.25.182.1"),
]
PING_INTERVAL = 30.0      # secondes entre deux séries de ping
PING_COUNT = 3            # paquets par cible : 3 suffit pour une moyenne,
                          # et 10 faisait durer chaque cible près de 10 s
SPEEDTEST_INTERVAL = 1800  # secondes entre deux tests de débit (30 min)
SPEEDTEST_CMD = None      # ex: ["speedtest.exe", "--format=json"] si tu l'as

# --------------------------------------------------------------------------- #
#  Lancement de programmes externes
# --------------------------------------------------------------------------- #
#  Sous Windows, chaque appel a ping / nvidia-smi / ipconfig ouvre une console
#  si on ne le demande pas explicitement. CREATE_NO_WINDOW l'empeche.
NOWINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def run_quiet(cmd, timeout=10):
    """Lance un programme sans ouvrir de fenetre, et renvoie sa sortie brute."""
    return subprocess.run(cmd, capture_output=True, timeout=timeout,
                          creationflags=NOWINDOW)


# --------------------------------------------------------------------------- #
#  Réglages persistants
# --------------------------------------------------------------------------- #
#  La couleur de l'interface est écrite ici : le stockage du navigateur ne
#  survit pas d'un lancement à l'autre avec WebView2, qui repart d'un profil
#  neuf à chaque ouverture de la fenêtre.
REGLAGES = HERE / "reglages.json"


def lire_reglages() -> dict:
    try:
        if REGLAGES.exists():
            return json.loads(REGLAGES.read_text(encoding="utf-8"))
    except Exception:
        pass
    return {}


def ecrire_reglages(d: dict) -> None:
    try:
        REGLAGES.write_text(json.dumps(d, ensure_ascii=False, indent=2),
                            encoding="utf-8")
    except Exception as e:
        print(f"[monitor] reglages non ecrits : {e}", file=sys.stderr)


# --------------------------------------------------------------------------- #
#  État partagé
# --------------------------------------------------------------------------- #
_lock = threading.Lock()
_state: dict = {
    "ping": None, "ping_jitter": None, "ping_min": None, "ping_max": None,
    "ping_target": PING_TARGETS[0][1], "ping_servers": [], "packet_loss": 0.0,
    "speedtest": {}, "fps": None, "fps_min": None, "fps_max": None,
    "fps_low1": None, "fps_low01": None, "frame_time": None, "game": None,
}
_hw = {}          # dernier instantané capteurs (LHM)
_nv = {}          # dernier instantané nvidia-smi
_fps_ring = deque(maxlen=600)


def _set(**kw):
    with _lock:
        _state.update(kw)


def _get():
    with _lock:
        return dict(_state)


# --------------------------------------------------------------------------- #
#  Capteurs — LibreHardwareMonitor (serveur web local, port 8085)
# --------------------------------------------------------------------------- #
class LHMReader:
    """
    Lit les capteurs exposés par LibreHardwareMonitor.

    Prérequis : LibreHardwareMonitor lancé EN ADMINISTRATEUR, avec
    « Options > Remote Web Server » coché ET démarré (la case seule ne
    suffit pas), sur le port 8085.

    LHM publie un arbre JSON en clair :
      { "id": 85, "Text": "Core (Tctl/Tdie)",
        "Value": "64,6 °C", "Min": ..., "Max": ... }
    Les valeurs sont du TEXTE, avec virgule décimale et unité collée.
    """

    URL = "http://127.0.0.1:8085/data.json"

    # Un motif par clé, testé dans l'ordre : le premier qui correspond gagne.
    # « (?:^|>) » permet de matcher la fin d'un chemin (« GPU > Core »).
    # Règle de lecture : le NOM seul ne suffit pas chez NVIDIA, où « GPU Core »
    # désigne à la fois une température (59,8 °C), une fréquence (2925 MHz) et
    # une charge (44 %). Le champ « Type » de LHM tranche, donc chaque motif
    # impose le type attendu.
    #
    # (motif sur le nom, type exigé, clé de sortie)
    # Motifs élargis à plusieurs fabricants : AMD et Intel pour le CPU,
    # NVIDIA / AMD / Intel pour le GPU. Le premier motif qui correspond gagne,
    # donc les plus spécifiques passent en tête.
    #
    # Le champ « Type » de LHM tranche entre des capteurs homonymes : chez
    # NVIDIA, « GPU Core » désigne à la fois une température, une fréquence
    # et une charge. Une mesure absente est simplement omise, jamais affichée
    # en tiret.
    #
    # (motif sur le nom, type exigé, clé de sortie)
    PATTERNS = [
        # ---- processeur : température ----
        (r"tctl/tdie",              "Temperature", "cpu_package_temp"),
        (r"tdctl/tdie",             "Temperature", "cpu_package_temp"),
        (r"cpu package",            "Temperature", "cpu_package_temp"),
        (r"^cpu \(.*\)$",          "Temperature", "cpu_package_temp"),
        (r"core average",           "Temperature", "cpu_package_temp"),
        (r"^ccd\s*\d*$",            "Temperature", "cpu_ccd_temp"),
        (r"^cpu ccd",               "Temperature", "cpu_ccd_temp"),
        # ---- processeur : puissance ----
        (r"^package$",              "Power",       "cpu_ppt"),
        (r"cpu package",            "Power",       "cpu_ppt"),
        (r"^cpu package$",          "Power",       "cpu_ppt"),
        (r"^cores$",                "Power",       "cpu_power"),
        (r"^core #\s*\d+\s*\(smu\)$", "Power",  "cpu_core_pwr"),
        (r"^core #\s*\d+$",        "Power",       "cpu_core_pwr"),
        # ---- processeur : charge ----
        (r"^cpu total$",            "Load",        "cpu_load"),
        (r"^cpu core #\s*\d+$",    "Load",        "cpu_core_load"),
        # ---- carte graphique : températures ----
        (r"^gpu core$",             "Temperature", "gpu_temp"),
        (r"^gpu edge$",             "Temperature", "gpu_temp"),
        (r"^gpu die$",              "Temperature", "gpu_temp"),
        (r"^gpu temperature$",      "Temperature", "gpu_temp"),
        (r"hot ?spot",              "Temperature", "gpu_hotspot"),
        (r"memory junction",        "Temperature", "gpu_mem_temp"),
        (r"^gpu memory$",           "Temperature", "gpu_mem_temp"),
        # ---- carte graphique : puissance / charge / horloge ----
        (r"^gpu package$",          "Power",       "gpu_power"),
        (r"^gpu power$",            "Power",       "gpu_power"),
        (r"^gpu board power$",      "Power",       "gpu_power"),
        (r"^gpu core$",             "Load",        "gpu_load"),
        (r"^gpu d3d$",              "Load",        "gpu_load"),
        (r"^gpu core$",             "Clock",       "gpu_clock_mhz"),
        (r"^gpu core clock$",       "Clock",       "gpu_clock_mhz"),
        (r"^gpu fan ?\d*$",         "Control",     "gpu_fan"),
        (r"^gpu memory used$",      "SmallData",   "gpu_vram_used"),
        (r"^gpu memory total$",     "SmallData",   "gpu_vram_total"),
        # ---- mémoire vive ----
        (r"^dimm #?\d+$",           "Temperature", "ram_temp"),
        # ---- carte mère / stockage (utiles mais non affichés) ----
        (r"vrm",                    "Temperature", "vrm_temp"),
    ]

    def __init__(self):
        self.ok = False
        self.last_error = None

    @staticmethod
    def _num(text):
        """« 64,6 °C » -> 64.6 ;  « 1 234,5 MHz » -> 1234.5"""
        if text is None:
            return None
        t = str(text)
        t = t.replace("\u00a0", " ").replace(" ", "")
        m = re.search(r"-?\d+(?:[.,]\d+)?", t)
        if not m:
            return None
        try:
            return float(m.group(0).replace(",", "."))
        except Exception:
            return None

    # Zones racines reconnues, pour désambiguïser les capteurs homonymes.
    ZONES = ("CPU", "GPU", "Motherboard", "Storage", "Memory", "SuperIO",
             "Network", "RAM")

    def _walk(self, node, zone, group, acc):
        """
        Aplatit l'arbre JSON de LHM.

        On retient pour chaque capteur terminal : sa zone racine (CPU, GPU...),
        son groupe fonctionnel (Temperatures, Powers, Clocks, Load...) et son
        type déclaré. Ces trois éléments servent ensuite à choisir la bonne
        case, car un même nom peut désigner plusieurs mesures.
        """
        if not isinstance(node, dict):
            return
        text = (node.get("Text") or "").strip()
        children = node.get("Children") or []

        z, g = zone, group
        if text in self.ZONES:
            z = text
        elif text in ("Temperatures", "Powers", "Clocks", "Load", "Voltages",
                      "Fans", "Controls", "Data", "Throughput", "Levels"):
            g = text

        if not children:
            val = node.get("Value")
            typ = node.get("Type") or ""
            if text and val not in (None, "", "-"):
                acc.append((z or "", g or "", text, typ, val))
            return
        for c in children:
            self._walk(c, z, g, acc)

    def read(self) -> dict:
        """Retourne {clé: (nom_lisible, valeur)} pour les capteurs reconnus."""
        import urllib.request
        out = {}
        try:
            with urllib.request.urlopen(self.URL, timeout=2.5) as r:
                data = json.loads(r.read().decode("utf-8", "ignore"))
            self.ok = True
            self.last_error = None
        except Exception as e:
            self.ok = False
            self.last_error = str(e)
            return out

        acc = []
        self._walk(data, "", "", acc)

        for zone, group, label, typ, rawval in acc:
            v = self._num(rawval)
            if v is None:
                continue
            low = label.lower()

            key = None
            for pat, want_type, k in self.PATTERNS:
                if want_type != typ:
                    continue
                if re.search(pat, low):
                    key = k
                    break
            if key is None:
                continue

            # Le capteur de disque ne doit pas écraser les températures CPU/GPU
            if key == "nvme_temp" and zone not in ("Storage", "Motherboard"):
                continue

            prev = out.get(key)
            if prev is None:
                out[key] = (label, round(v, 2))
            elif key.endswith("_temp") and abs(v) <= 150:
                # parmi plusieurs températures, garder la plus élevée
                if prev[1] < v:
                    out[key] = (label, round(v, 2))

        # --- coeur le plus sollicite ---
        # LHM publie la puissance par coeur sous « Core #N (SMU) » (watts).
        # On retient le plus gourmand : sur un 9800X3D c'est le meilleur
        # indicateur d'un coeur qui decroche, faute de temperature par coeur.
        pwr = []
        for k, v in out.items():
            if k in ("cpu_core_pwr",):
                pwr.append(v)
        for lbl, val in pwr:
            m = re.search(r"#\s*(\d+)", lbl)
            if m:
                pass
        cores = {}
        for lbl, val in pwr:
            m = re.search(r"#\s*(\d+)", lbl)
            if m:
                n = int(m.group(1))
                if n not in cores or val > cores[n]:
                    cores[n] = val
        if cores:
            n, w = max(cores.items(), key=lambda kv: kv[1])
            out["cpu_core_hot"] = (f"Core #{n}", round(w, 1))
            out["cpu_core_count"] = ("coeurs", len(cores))
        out.pop("cpu_core_pwr", None)
        # charge du coeur le plus sollicite, si LHM la publie par coeur
        loads = {}
        for k, (lbl, val) in list(out.items()):
            if k == "cpu_core_load":
                m = re.search(r"#\s*(\d+)", lbl)
                if m:
                    loads[int(m.group(1))] = val
        if loads:
            n, v = max(loads.items(), key=lambda kv: kv[1])
            out["cpu_core_hot_load"] = (f"Core #{n}", v)
        out.pop("cpu_core_load", None)

        # --- memoire vive : temperature et puissance de barrette ---
        # Si la puissance n'est pas publiee, on l'estime a partir de la
        # tension et du debit, mais uniquement si les deux sont connus.
        if "ram_volt" in out and "ram_watt" not in out:
            out.pop("ram_volt", None)

        # --- VRAM : calcul du pourcentage et conversion en Go ---
        used = out.get("gpu_vram_used")
        total = out.get("gpu_vram_total")
        if used and total and total[1] > 0:
            out["gpu_vram_pct"] = ("VRAM", round(100.0 * used[1] / total[1], 1))
            out["gpu_vram_used"] = ("VRAM utilisée", round(used[1] / 1024.0, 1))
            out["gpu_vram_total"] = ("VRAM totale", round(total[1] / 1024.0, 1))

        # --- fréquence GPU : MHz -> GHz ---
        clk = out.get("gpu_clock_mhz")
        if clk:
            out["gpu_clock"] = ("GPU core", round(clk[1] / 1000.0, 2))

        # Sécurité : aucune température plausible au-delà de 150 °C
        for k in list(out.keys()):
            if k.endswith("_temp") and not (0 <= out[k][1] <= 150):
                del out[k]

        return out

        acc = []
        self._walk(data, [], acc)

        for zone, label, rawval in acc:
            v = self._num(rawval)
            if v is None:
                continue
            low = label.lower()

            key = None
            for k, pat in self.PATTERNS:
                if re.search(pat, low):
                    key = k
                    break
            if key is None:
                continue
            # « Core » seul n'est retenu que dans la zone CPU ou GPU
            if low == "core" and zone not in ("CPU", "GPU"):
                continue
            # Les températures de disques sont dans la zone Storage
            if key == "nvme_temp" and zone not in ("Storage", "Motherboard"):
                continue

            # Une même clé peut matcher plusieurs capteurs : on garde le plus
            # élevé pour les températures, le premier trouvé sinon.
            prev = out.get(key)
            if prev is None:
                out[key] = (label, round(v, 2))
            elif key.endswith("_temp"):
                # ne pas laisser une sonde de disque écraser le CPU/GPU
                if zone in ("CPU", "GPU") and prev[1] < v:
                    out[key] = (label, round(v, 2))
        return out

# --------------------------------------------------------------------------- #
#  nvidia-smi
# --------------------------------------------------------------------------- #
_NV_QUERY = ("name,utilization.gpu,temperature.gpu,memory.used,memory.total,"
             "power.draw,power.limit,clocks.current.graphics,temperature.memory")


def nvidia_smi() -> dict:
    exe = shutil.which("nvidia-smi")
    if not exe:
        return {}
    try:
        r = subprocess.run(
            [exe, f"--query-gpu={_NV_QUERY}", "--format=csv,noheader,nounits"],
            capture_output=True, text=True, timeout=4,
            creationflags=NOWINDOW,
        )
        if r.returncode != 0 or not r.stdout.strip():
            return {}
        parts = [p.strip() for p in r.stdout.strip().splitlines()[0].split(",")]
        def f(i):
            try:
                return float(parts[i])
            except Exception:
                return None
        used, total = f(3), f(4)
        return {
            "name": parts[0],
            "util": f(1),
            "temp": f(2),
            "vram_used": round(used / 1024, 1) if used else None,
            "vram_total": round(total / 1024, 1) if total else None,
            "vram_pct": round(100 * used / total) if used and total else None,
            "watt": f(5),
            "watt_limit": f(6),
            "clock": f(7),
            "mem_temp": f(8),
        }
    except Exception:
        return {}


# --------------------------------------------------------------------------- #
#  PresentMon — FPS
# --------------------------------------------------------------------------- #
_PM_RE = re.compile(
    r"^\s*(?P<app>\S.*?)\s*,\s*(?P<pid>\d+)\s*,\s*.*?,\s*"
    r"(?P<ms>[\d.]+)\s*,\s*(?P<ft>[\d.]+)\s*,",
    re.IGNORECASE,
)

_pm_proc = None


def presentmon_available() -> str | None:
    """
    Trouve PresentMon, quelle que soit sa version.

    Le nom du fichier change a chaque publication (PresentMon-2.6.1-x64.exe,
    PresentMon.exe, PresentMon-x.y.z.exe...) : on accepte donc tout fichier
    du dossier qui commence par « presentmon » et finit par « .exe », en
    preferant le plus recent si plusieurs sont presents.
    """
    candidats = []
    try:
        for f in sorted(HERE.iterdir()):
            nom = f.name.lower()
            if nom.startswith("presentmon") and nom.endswith(".exe"):
                candidats.append(f)
    except Exception:
        pass

    if candidats:
        # le plus recemment modifie : c'est celui que l'utilisateur vient de poser
        candidats.sort(key=lambda f: f.stat().st_mtime, reverse=True)
        return str(candidats[0])

    # repli : sur le PATH
    for nom in ("PresentMon.exe", "PresentMon", "presentmon.exe"):
        w = shutil.which(nom)
        if w:
            return w
    return None


def start_presentmon():
    """
    Démarre PresentMon en tâche de fond (aucune fenêtre).
    Il publie une ligne CSV par frame ; on s'en sert pour calculer les FPS.
    """
    global _pm_proc
    exe = presentmon_available()
    if not exe:
        print("[monitor] PresentMon introuvable — les FPS resteront vides.",
              file=sys.stderr)
        return
    try:
        # Options valides de PresentMon 2.x. « --no_top » n'existe plus :
        # sa presence faisait echouer le demarrage, d'ou une tuile Jeu vide.
        # « --stop_existing_session » evite le conflit si une session traine.
        _pm_proc = subprocess.Popen(
            [exe, "--output_stdout", "--stop_existing_session",
             "--no_console_stats"],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            text=True, bufsize=1,
            creationflags=NOWINDOW,
        )
    except Exception as e:
        print(f"[monitor] PresentMon n'a pas démarré : {e}", file=sys.stderr)
        return

    def surveiller():
        """Signale la sortie de PresentMon et l'erreur qu'il a ecrite."""
        err = ""
        try:
            err = _pm_proc.stderr.read() or ""
        except Exception:
            pass
        code = _pm_proc.wait()
        if code != 0 and err.strip():
            print(f"[monitor] PresentMon s'est arrete (code {code}) : "
                  f"{err.strip()[:300]}", file=sys.stderr)

    threading.Thread(target=surveiller, daemon=True).start()
    threading.Thread(target=_pm_reader, args=(_pm_proc,), daemon=True).start()


def _pm_reader(proc):
    """
    Lit la sortie de PresentMon et alimente l'anneau de frames.

    On se repere sur les NOMS de colonnes donnes par l'en-tete, jamais sur
    leur position : PresentMon 2.x publie 28 colonnes, et compter depuis la
    fin renvoyait des « NA ». La duree entre deux images est « MsBetweenPresents ».
    """
    idx_temps = None      # colonne « TimeInMs », le temps absolu de l'image
    idx_intervalle = None # colonne « MsBetweenPresents »
    colonnes = None

    for line in proc.stdout:
        line = line.strip()
        if not line:
            continue

        # en-tete : on releve la position de chaque colonne utile
        if line.lower().startswith("application"):
            colonnes = [c.strip() for c in line.split(",")]
            for i, c in enumerate(colonnes):
                bas = c.lower()
                if bas == "timeinms":
                    idx_temps = i
                elif bas == "msbetweenpresents":
                    idx_intervalle = i
            continue

        # lignes de commentaire eventuelles
        if line.startswith("warning") or line.startswith("error"):
            continue
        if colonnes is None:
            continue

        parts = [p.strip() for p in line.split(",")]
        if len(parts) < 3:
            continue

        app = parts[0]
        try:
            if idx_intervalle is not None and idx_intervalle < len(parts):
                intervalle = float(parts[idx_intervalle])
                temps = None
                if idx_temps is not None and idx_temps < len(parts):
                    temps = parts[idx_temps]
                # deux lignes consecutives d'une meme image : on garde le temps
                if intervalle <= 0:
                    continue
                temps = float(temps) if temps not in (None, "NA", "") else None
            else:
                # repli : les anciennes versions mettent l'intervalle en colonne 10
                intervalle = float(parts[10])
                temps = float(parts[8]) if parts[8] != "NA" else None
        except (ValueError, IndexError):
            continue

        with _lock:
            _fps_ring.append((app, intervalle, temps))
        if not app.startswith("<"):
            _set(game=app)


# Derniere mesure connue : PresentMon publie ses lignes par rafales, et un
# jeu qui charge n'affiche presque aucune image. Sans memoire, la tuile se
# vidait entre deux rafales et pendant les chargements.
_dernier_fps = {}


def fps_snapshot() -> dict:
    """
    Calcule FPS instantane, min/max, 1 % et 0.1 % low sur la fenetre recente.

    L'anneau contient (application, duree entre images en ms, temps absolu).
    Les percentiles se calculent sur les durees : le 99e centile des durees
    correspond au 1 % low, le 99,9e au 0,1 % low.

    Si le calcul est impossible (pas encore de jeu, rafale en cours, partie
    qui charge), on renvoie la derniere mesure connue plutot que rien : la
    tuile reste remplie au lieu de clignoter.
    """
    global _dernier_fps

    with _lock:
        data = list(_fps_ring)
    if len(data) < 20:
        return dict(_dernier_fps)

    # on ignore les lignes des processus non identifies et de l'explorateur
    jeu = None
    for app, _, _ in reversed(data):
        if not app.startswith("<") and "explorer" not in app.lower():
            jeu = app
            break
    if jeu is None:
        return dict(_dernier_fps)

    durees = [d for app, d, _ in data if app == jeu and d and d > 0]
    if len(durees) < 20:
        return dict(_dernier_fps)

    recent = durees[-240:]
    tri = sorted(recent)
    moyenne = sum(recent) / len(recent)
    if moyenne <= 0:
        return dict(_dernier_fps)

    def centile(p):
        k = max(1, min(len(tri), int(round(len(tri) * p))))
        return tri[k - 1]

    mesure = {
        "fps": round(1000 / moyenne),
        "fps_min": round(1000 / tri[-1]),
        "fps_max": round(1000 / tri[0]),
        "fps_low1": round(1000 / centile(0.99)),
        "fps_low01": round(1000 / centile(0.999)),
        "frame_time": round(moyenne, 2),
        "game": jeu,
    }
    _dernier_fps = mesure
    return dict(mesure)


def ping_target(host: str, count: int = PING_COUNT) -> dict:
    """Ping une cible et retourne moyenne, min, max, gigue et perte."""
    if os.name == "nt":
        cmd = ["ping", "-n", str(count), "-w", "1000", host]
    else:
        cmd = ["ping", "-c", str(count), "-W", "1", host]
    try:
        # Windows renvoie la sortie de ping dans l'encodage local (cp850/cp1252),
        # pas en UTF-8 : on décode en bytes puis on essaie plusieurs encodages.
        # Plafond absolu : meme si le systeme traine, le serveur ne doit
        # jamais rester bloque plus de six secondes sur un ping.
        r = run_quiet(cmd, timeout=min(6.0, count * 1.2 + 3))
        raw = r.stdout or b""
        out = ""
        for enc in ("utf-8", "cp850", "cp1252", "latin-1"):
            try:
                out = raw.decode(enc)
                break
            except UnicodeDecodeError:
                continue
    except Exception:
        return {}
    times = [float(x) for x in re.findall(r"(?:time|temps)[=<]\s*([\d.]+)\s*ms", out)]
    if os.name == "nt":
        lost = re.search(r"\((\d+)%\s*(?:perte|loss)", out)
        loss = float(lost.group(1)) if lost else (0.0 if times else 100.0)
    else:
        lost = re.search(r"([\d.]+)%\s*packet loss", out)
        loss = float(lost.group(1)) if lost else (0.0 if times else 100.0)
    if not times:
        return {"ping": None, "loss": loss}
    avg = sum(times) / len(times)
    jit = (sum(abs(times[i] - times[i - 1]) for i in range(1, len(times)))
           / max(1, len(times) - 1))
    return {
        "ping": round(avg), "min": round(min(times)), "max": round(max(times)),
        "jitter": round(jit, 1), "loss": round(loss, 1),
    }


def ping_loop():
    while True:
        results, main = [], None
        for name, host in PING_TARGETS:
            r = ping_target(host)
            if not r or r.get("ping") is None:
                results.append({"name": name, "ping": None, "jitter": None, "loss": r.get("loss", 100)})
                continue
            entry = {"name": name, "ping": r["ping"], "jitter": r["jitter"], "loss": r["loss"]}
            results.append(entry)
            if main is None:
                main = (host, r)
        if main:
            host, r = main
            _set(ping=r["ping"], ping_min=r["min"], ping_max=r["max"],
                 ping_jitter=r["jitter"], ping_target=host,
                 packet_loss=r["loss"])
        _set(ping_servers=results)
        # si toutes les cibles ont echoue, on attend plus longtemps avant de
        # recommencer : inutile de marteler le reseau
        rate = all(r.get("ping") is None for r in results) if results else True
        time.sleep(PING_INTERVAL * (2 if rate else 1))


# --------------------------------------------------------------------------- #
#  Test de débit réel (optionnel)
# --------------------------------------------------------------------------- #
def speedtest_loop():
    while True:
        if SPEEDTEST_CMD:
            try:
                r = subprocess.run(SPEEDTEST_CMD, capture_output=True, text=True, timeout=120)
                j = json.loads(r.stdout)
                _set(speedtest={
                    "down": round(j.get("download", {}).get("bandwidth", 0) * 8 / 1e6, 1),
                    "up": round(j.get("upload", {}).get("bandwidth", 0) * 8 / 1e6, 1),
                    "ping": round(j.get("ping", {}).get("latency", 0), 1),
                    "server": j.get("server", {}).get("name", "—"),
                    "at": time.strftime("%H:%M"),
                    "running": False,
                })
            except Exception as e:
                print(f"[monitor] speedtest : {e}", file=sys.stderr)
        time.sleep(SPEEDTEST_INTERVAL)


# --------------------------------------------------------------------------- #
#  Instantané complet
# --------------------------------------------------------------------------- #
_boot = time.time()
_net_prev = None
_net_ts = None


def net_rates():
    global _net_prev, _net_ts
    now = time.time()
    counters = psutil.net_io_counters()
    if _net_prev is None:
        _net_prev, _net_ts = counters, now
        return 0.0, 0.0
    dt = max(0.2, now - _net_ts)
    down = (counters.bytes_recv - _net_prev.bytes_recv) * 8 / 1e6 / dt
    up = (counters.bytes_sent - _net_prev.bytes_sent) * 8 / 1e6 / dt
    _net_prev, _net_ts = counters, now
    return round(max(0, down), 2), round(max(0, up), 2)


def temps_list():
    """Assemble la liste des températures affichées dans l'égaliseur."""
    out = []
    def add(label, key):
        v = _hw.get(key)
        if v and v[1]:
            out.append({"label": label, "value": v[1]})
    add("CPU package", "cpu_package_temp")
    add("CPU CCD", "cpu_ccd_temp")
    add("GPU core", "gpu_temp")
    add("GPU hotspot", "gpu_hotspot")
    add("GPU mémoire", "gpu_mem_temp")
    add("NVMe", "nvme_temp")
    # replis si LibreHardwareMonitor n'est pas joignable
    if not out:
        if _nv.get("temp"):
            out.append({"label": "GPU core", "value": _nv["temp"]})
        for name, entries in (psutil.sensors_temperatures() or {}).items() if hasattr(psutil, "sensors_temperatures") else []:
            for e in entries[:2]:
                out.append({"label": (e.label or name)[:14], "value": round(e.current)})
    return out[:6]


# La charge CPU est mesuree par une boucle dediee : si on la demandait dans
# snapshot(), chaque appel reinitialiserait le compteur et la plupart des
# lectures renverraient 0.
_cpu_load = 0.0


def cpu_loop():
    global _cpu_load
    psutil.cpu_percent(interval=None)      # amorce
    while True:
        time.sleep(1.0)
        try:
            _cpu_load = psutil.cpu_percent(interval=None)
        except Exception:
            pass


def snapshot() -> dict:
    cpu = _cpu_load if _cpu_load else psutil.cpu_percent(interval=None)
    vm = psutil.virtual_memory()
    sm = psutil.swap_memory()
    freq = getattr(psutil.cpu_freq(), "current", None) if psutil.cpu_freq() else None
    down, up = net_rates()

    ip = ""
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.connect(("1.1.1.1", 80))
        ip = s.getsockname()[0]
        s.close()
    except Exception:
        pass

    # passerelle et DNS : lus depuis la sortie de ipconfig sous Windows
    gateway, dns = None, None
    if os.name == "nt":
        try:
            r = run_quiet(["ipconfig", "/all"], timeout=4)
            raw = r.stdout or b""
            out_txt = ""
            for enc in ("utf-8", "cp850", "cp1252", "latin-1"):
                try:
                    out_txt = raw.decode(enc)
                    break
                except UnicodeDecodeError:
                    continue
            gm = re.findall(r"(?:Passerelle|Default Gateway)[^:]*:\s*([0-9.]+)",
                            out_txt, re.I)
            if gm:
                gateway = gm[0]
            dm = re.findall(r"(?:Serveurs DNS|DNS Servers)[^:]*:\s*([0-9.]+)",
                            out_txt, re.I)
            if dm:
                dns = dm[0]
                # la 2e adresse DNS apparait en retrait sur la ligne suivante
                first = out_txt.find(dm[0])
                tail = out_txt[first + len(dm[0]):first + 120]
                m2 = re.search(r"^\s+([0-9.]+)\s*$", tail, re.M)
                if m2:
                    dns = dns + " · " + m2.group(1)
        except Exception:
            pass

    disks = []
    for part in psutil.disk_partitions(all=False):
        if "cdrom" in part.opts or not part.fstype:
            continue
        try:
            u = psutil.disk_usage(part.mountpoint)
        except Exception:
            continue
        if u.total < 8 * 1024 ** 3:
            continue
        disks.append({
            "mount": part.device.rstrip("\\/"),
            "pct": round(u.percent),
            "used": round(u.used / 1024 ** 3),
            "total": round(u.total / 1024 ** 3),
        })
    disks.sort(key=lambda d: -d["pct"])

    procs = []
    for p in sorted(psutil.process_iter(["name", "cpu_percent", "memory_info"]),
                    key=lambda x: (x.info.get("cpu_percent") or 0), reverse=True)[:5]:
        mi = p.info.get("memory_info")
        procs.append({
            "name": p.info.get("name") or "?",
            "cpu": round(p.info.get("cpu_percent") or 0, 1),
            "mem": round((mi.rss if mi else 0) / 1024 ** 3, 1),
        })

    bat = None
    plugged = None
    try:
        b = psutil.sensors_battery()
        if b:
            bat, plugged = round(b.percent), b.power_plugged
    except Exception:
        pass

    try:
        iface = psutil.net_if_stats()
        active = [k for k, v in iface.items() if v.isup and not k.lower().startswith("loop")]
        net_iface = active[0] if active else "—"
    except Exception:
        net_iface = "—"

    tcp = 0
    try:
        tcp = len([c for c in psutil.net_connections(kind="inet") if c.status == "ESTABLISHED"])
    except Exception:
        pass

    f = fps_snapshot()
    st = _get()
    out = {
        "hostname": socket.gethostname(),
        "os": f"{platform.system()} {platform.release()}",
        "cpu_model": platform.processor() or (HWCPU_NAME or "—"),
        "cpu_threads": psutil.cpu_count(logical=True),
        "cpu_pct": round(cpu),
        "cpu_clock": round((freq or 0) / 1000, 2) if freq else None,
        "cpu_temp": (_hw.get("cpu_package_temp") or (None, None))[1],
        "cpu_ppt": (_hw.get("cpu_ppt") or (None, None))[1],
        "cpu_core_hot": _hw.get("cpu_core_hot"),
        "cpu_core_hot_load": _hw.get("cpu_core_hot_load"),
        "ram_pct": round(vm.percent),
        "ram_used_gb": round(vm.used / 1024 ** 3, 1),
        "ram_total_gb": round(vm.total / 1024 ** 3, 1),
        "swap_pct": round(sm.percent),
        "ram_clock": (_hw.get("ram_clock") or (None, None))[1],
        "ram_temp": (_hw.get("ram_temp") or (None, None))[1],
        "ram_watt": (_hw.get("ram_watt") or (None, None))[1],
        "gpu_name": _nv.get("name") or (_hw.get("gpu_temp") or ("",))[0] or None,
        "gpu_pct": round(_nv["util"]) if _nv.get("util") is not None else None,
        "gpu_temp": (_nv.get("temp") if _nv.get("temp") is not None
                     else (_hw.get("gpu_temp") or (None, None))[1]),
        "gpu_hotspot": (_hw.get("gpu_hotspot") or (None, None))[1],
        "gpu_mem_temp": (_nv.get("mem_temp") if _nv.get("mem_temp") is not None
                         else (_hw.get("gpu_mem_temp") or (None, None))[1]),
        "gpu_vram_used": _nv.get("vram_used"),
        "gpu_vram_total": _nv.get("vram_total"),
        "gpu_vram_pct": _nv.get("vram_pct"),
        "gpu_watt": round(_nv["watt"]) if _nv.get("watt") is not None else (_hw.get("gpu_power") or (None, None))[1],
        "gpu_watt_limit": round(_nv["watt_limit"]) if _nv.get("watt_limit") is not None else None,
        "gpu_clock": _nv.get("clock"),
        "uptime": int(time.time() - psutil.boot_time()),
        "boot_time": time.strftime("%d/%m/%Y %H:%M", time.localtime(psutil.boot_time())),
        "net_down_mbps": down, "net_up_mbps": up,
        "net_iface": net_iface, "ip": ip,
        "gateway": gateway or None, "dns": dns or None,
        "tcp_connections": tcp,
        "packet_loss": st.get("packet_loss", 0.0),
        "ping": st.get("ping"), "ping_jitter": st.get("ping_jitter"),
        "ping_min": st.get("ping_min"), "ping_max": st.get("ping_max"),
        "ping_target": st.get("ping_target"), "ping_servers": st.get("ping_servers", []),
        "speedtest": st.get("speedtest", {}),
        "disks": disks[:3], "temps": temps_list(), "processes": procs,
        "battery_pct": bat, "battery_plugged": plugged,
        "sensors_ok": bool(_hw), "presentmon": bool(f.get("fps")),
        "lhm_ok": bool(_hw),
    }
    out.update({k: v for k, v in f.items() if v is not None})
    return out


HWCPU_NAME = None


def lhm_start_server():
    """
    Tente de demarrer le serveur web de LibreHardwareMonitor.

    LHM expose une commande locale (/StartServer) ; si elle repond, le
    serveur web s'ouvre et les capteurs redeviennent lisibles sans que
    l'utilisateur ait a cliquer Run dans le menu.
    """
    cibles = ("http://127.0.0.1:8085/StartServer",
              "http://localhost:8085/StartServer")
    for url in cibles:
        try:
            with urllib.request.urlopen(url, timeout=2.5) as r:
                r.read()
            print("[monitor] serveur web de LibreHardwareMonitor demarre.",
                  file=sys.stderr)
            return True
        except Exception:
            continue
    return False


def background():
    """
    Boucle de fond : lit LibreHardwareMonitor et nvidia-smi.

    La connexion a LHM n'est PAS tentee une seule fois au demarrage :
    LibreHardwareMonitor met souvent plusieurs secondes a ouvrir son
    serveur web, ou peut etre relance en cours de route. On interroge
    donc en continu, et on ne signale l'absence qu'une fois, au bout de
    dix secondes sans reponse (pour ne pas inonder la console).
    """
    global _hw, _nv, HWCPU_NAME
    reader = LHMReader()
    try:
        HWCPU_NAME = platform.uname().processor
    except Exception:
        pass

    warned = False
    silence = 0
    while True:
        try:
            h = reader.read()
        except Exception:
            h = {}
        if h:
            _hw = h
            silence = 0
            if warned:
                print("[monitor] LibreHardwareMonitor joignable : capteurs lus.",
                      file=sys.stderr)
                warned = False
        else:
            silence += 1
            # des le deuxieme echec, on tente d'ouvrir son serveur web
            if silence == 2:
                lhm_start_server()
            if silence == 10 and not warned:
                print("[monitor] Aucune reponse de LibreHardwareMonitor "
                      "(port 8085) apres 10 s. Verification en continu...",
                      file=sys.stderr)
                print("[monitor] Lance-le EN ADMINISTRATEUR, coche ET demarre "
                      "Options > Remote Web Server.", file=sys.stderr)
                warned = True
        try:
            _nv = nvidia_smi() or _nv
        except Exception:
            pass
        time.sleep(1.0)


# --------------------------------------------------------------------------- #
#  Serveur HTTP (stdlib, aucune dépendance web)
# --------------------------------------------------------------------------- #
def _shutdown():
    """
    Arret demande depuis la page : on laisse le temps a la reponse de partir,
    puis on ferme TOUT ce que le moniteur a lance : le serveur, la fenetre
    d'affichage et PresentMon.

    La fenetre est tuee explicitement : elle ne se ferme pas d'elle-meme de
    facon fiable, car pywebview garde la main sur sa boucle d'evenements.
    """
    time.sleep(0.4)
    print("[monitor] arret demande depuis l'interface.", file=sys.stderr)

    # PresentMon
    if _pm_proc:
        try:
            _pm_proc.terminate()
        except Exception:
            pass

    # La fenetre d'affichage : on tue le pythonw qui fait tourner viewer.py.
    # On ne touche PAS au pythonw qui heberge le serveur (le notre).
    import subprocess as _sp
    try:
        me = os.getpid()
        out = _sp.run(["wmic", "process", "where", "name='pythonw.exe'",
                       "get", "ProcessId,CommandLine"],
                      capture_output=True, timeout=5,
                      creationflags=NOWINDOW)
        raw = out.stdout or b""
        txt = ""
        for enc in ("utf-8", "cp850", "cp1252", "latin-1"):
            try:
                txt = raw.decode(enc)
                break
            except UnicodeDecodeError:
                continue
        for line in txt.splitlines():
            if "viewer.py" in line:
                m = re.search(r"(\d+)\s*$", line.strip())
                if m:
                    pid = int(m.group(1))
                    if pid != me:
                        _sp.run(["taskkill", "/F", "/PID", str(pid)],
                                capture_output=True, timeout=5,
                                creationflags=NOWINDOW)
    except Exception as e:
        print(f"[monitor] fermeture de la fenetre : {e}", file=sys.stderr)

    os._exit(0)


def serve():
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

    page_path = HERE / "index.html"

    class H(BaseHTTPRequestHandler):
        # On ne journalise rien : le navigateur interroge /stats chaque seconde.
        def log_message(self, *a):
            pass

        # Une requete interrompue par le navigateur (rechargement, onglet ferme)
        # ne doit JAMAIS faire de bruit ni interrompre le serveur : c'est le cas
        # normal, pas une panne.
        def handle_one_request(self):
            try:
                super().handle_one_request()
            except (ConnectionAbortedError, ConnectionResetError, BrokenPipeError):
                self.close_connection = True
            except Exception:
                self.close_connection = True

        def _send(self, code, body: bytes, ctype: str):
            try:
                self.send_response(code)
                self.send_header("Content-Type", ctype)
                self.send_header("Content-Length", str(len(body)))
                self.send_header("Cache-Control", "no-store")
                self.end_headers()
                self.wfile.write(body)
            except (ConnectionAbortedError, ConnectionResetError, BrokenPipeError):
                # le client a raccroche : sans importance
                self.close_connection = True

        def do_GET(self):
            try:
                if self.path.startswith("/stats"):
                    body = json.dumps(snapshot(), ensure_ascii=False).encode("utf-8")
                    self._send(200, body, "application/json; charset=utf-8")
                elif self.path in ("/", "/index.html"):
                    if page_path.exists():
                        self._send(200, page_path.read_bytes(), "text/html; charset=utf-8")
                    else:
                        self._send(404, b"index.html manquant", "text/plain; charset=utf-8")
                elif self.path == "/favicon.ico":
                    self._send(204, b"", "image/x-icon")
                elif self.path.startswith("/theme"):
                    # /theme            -> la couleur memorisee
                    # /theme?set=#xxxxxx -> on l'enregistre
                    if "set=" in self.path:
                        val = self.path.split("set=", 1)[1].split("&")[0]
                        val = urllib.parse.unquote(val).strip()
                        if re.match(r"^#[0-9a-fA-F]{6}$", val):
                            d = lire_reglages()
                            d["couleur"] = val
                            ecrire_reglages(d)
                            self._send(200, b'{"ok":true}', "application/json")
                        else:
                            self._send(400, b'{"ok":false}', "application/json")
                    else:
                        d = lire_reglages()
                        body = json.dumps({"couleur": d.get("couleur", "")},
                                          ensure_ascii=False).encode("utf-8")
                        self._send(200, body, "application/json; charset=utf-8")
                elif self.path == "/quit":
                    self._send(200, b'{"ok":true}', "application/json")
                    # la reponse doit partir avant l'arret
                    threading.Thread(target=_shutdown, daemon=True).start()
                else:
                    self._send(404, b"not found", "text/plain; charset=utf-8")
            except (ConnectionAbortedError, ConnectionResetError, BrokenPipeError):
                self.close_connection = True
            except Exception:
                self.close_connection = True

    ThreadingHTTPServer.daemon_threads = True
    ThreadingHTTPServer.allow_reuse_address = True
    srv = ThreadingHTTPServer((HOST, PORT), H)
    print(f"monitoring en ligne : http://{HOST}:{PORT}")
    while True:
        try:
            srv.serve_forever()
        except KeyboardInterrupt:
            break
        except Exception as e:
            # une erreur isolee ne doit pas tuer le service
            print(f"[monitor] incident reseau ignore : {e}", file=sys.stderr)
            time.sleep(0.2)


def main():
    # premier appel pour initialiser les compteurs psutil (sinon 0.0 au départ)
    psutil.cpu_percent(interval=None)
    threading.Thread(target=cpu_loop, daemon=True).start()
    threading.Thread(target=background, daemon=True).start()
    threading.Thread(target=ping_loop, daemon=True).start()
    threading.Thread(target=speedtest_loop, daemon=True).start()
    start_presentmon()
    try:
        serve()
    except KeyboardInterrupt:
        pass
    finally:
        if _pm_proc:
            _pm_proc.terminate()


if __name__ == "__main__":
    main()
