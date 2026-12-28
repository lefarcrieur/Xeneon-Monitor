# Xeneon Monitor — tableau de bord pour Corsair Xeneon Edge 14.5"

Un tableau de bord qui s'affiche en plein écran sur le Corsair Xeneon Edge
(2560 × 720). Il lit les capteurs de votre machine et les présente en une seule
bande, sans défilement : processeur, carte graphique, mémoire vive, réseau,
latence et jeu.

Écrit pour Windows, avec une carte NVIDIA et un processeur AMD. L'application
s'adapte et affiche ce qu'elle trouve : sur un autre matériel, certaines lignes
restent simplement vides au lieu d'afficher des valeurs inventées.

## Ce que ça affiche

**Machine** — configuration, temps de fonctionnement, liste des processus les
plus gourmands, et un verdict d'état général qui résume les seuils franchis.

**Performance de jeu** — les FPS en grand, avec les 1 % et 0,1 % low (les
micro-freezes), le temps par image et le rapport FPS par watt.

**Processeur** — charge, fréquence, consommation et température du die.

**Carte graphique** — charge, puissance sur sa limite, VRAM, fréquence, et les
températures du cœur et de la mémoire GDDR.

**Mémoire vive** — usage, swap et température des barrettes.

**Réseau** — interface, adresse, passerelle, DNS, connexions, perte de paquets
et débit instantané.

**Latence** — ping vers quatre serveurs, avec une barre graduée.

Chaque mesure a ses propres seuils : vert en dessous, ambre à l'approche, rouge
au-delà. Les valeurs exactes sont dans `monitor.py`, faciles à modifier.

## Prérequis

Trois choses, à installer une fois.

**Python 3.10 ou plus récent**, depuis [python.org](https://www.python.org/downloads/).
Pendant l'installation, **cochez « Add python.exe to PATH »** : sans cela, rien
ne fonctionnera.

**Les bibliothèques Python**, dans une invite de commandes ouverte dans le
dossier du projet :

```bat
pip install -r requirements.txt
```

**LibreHardwareMonitor**, depuis sa page GitHub. C'est lui qui fournit les
températures et les puissances. Placez `LibreHardwareMonitor.exe` dans ce
dossier.

## Configuration de LibreHardwareMonitor

Cette étape est indispensable : sans elle, les températures resteront vides.

1. Lancez LibreHardwareMonitor **en administrateur** (clic droit → Exécuter en
   tant qu'administrateur).
2. Menu `Options` → `Remote Web Server` → `Interface / Port`.
3. Choisissez l'interface **`0.0.0.0`** et le port **8085**.
4. Validez, puis refaites `Options` → `Remote Web Server` → **`Run`**.

Ce dernier point compte : le serveur web ne démarre pas tout seul au lancement du
programme. `monitor.py` tente de le lancer pour vous, mais si les températures
restent vides, c'est ce `Run` qu'il faut refaire.

**Vérification** : `http://127.0.0.1:8085/data.json` doit afficher du texte dans
votre navigateur.

## Utilisation

Double-cliquez sur **`launch.vbs`**. Il démarre LibreHardwareMonitor, le serveur
de monitoring et la fenêtre d'affichage, sans qu'aucune console ne s'ouvre.

Pour un lancement plus commode, faites un clic droit sur `launch.vbs` →
`Envoyer vers` → `Bureau (créer un raccourci)`, puis renommez ce raccourci.

**Pour tout arrêter** : le bouton en haut à droite de l'écran, ou `stop.bat`.

## Changer la couleur de l'interface

Le bouton palette, en haut à droite, ouvre un choix de teintes : sept couleurs
prêtes à l'emploi, ou un code hexadécimal libre. Le choix est mémorisé par le
navigateur.

Les couleurs de seuil — vert, ambre, rouge — ne suivent pas ce réglage : elles
gardent leur sens d'alerte.

## Écran

L'application cherche un écran en **2560 × 720** et s'y installe en plein écran
sans cadre. Si elle ne le trouve pas, elle utilise l'écran principal en plein
écran.

## Fichiers

| Fichier | Rôle |
|---|---|
| `monitor.py` | Le serveur : lit les capteurs, expose `/stats` |
| `viewer.py` | La fenêtre d'affichage (pywebview / WebView2) |
| `index.html` | L'interface |
| `launch.vbs` | Le lanceur, sans console |
| `stop.bat` | Arrête tout |
| `requirements.txt` | Les dépendances Python |

## Réglages

En haut de `monitor.py` :

```python
PING_TARGETS   # les serveurs pingés
PING_INTERVAL  # secondes entre deux séries
SPEEDTEST_CMD  # test de débit réel, désactivé par défaut
PORT           # 8770 par défaut
```

## Ce qui peut manquer

**Les FPS** demandent [PresentMon](https://github.com/GameTechDev/PresentMon)
d'Intel. Téléchargez le fichier `PresentMon-x.x.x-x64.exe` et posez-le dans ce
dossier.

**La tension du connecteur 12VHPWR** n'est exposée par aucun outil accessible à
un script — ni LibreHardwareMonitor, ni `nvidia-smi`. GPU-Z la lit, mais ne la
partage pas.

**La puissance des barrettes mémoire** n'existe pas sur la plupart des kits, qui
n'exposent que leur température.

## En cas de problème

**Aucune température** → `http://127.0.0.1:8085/data.json` ne répond pas. Refaites
`Options` → `Remote Web Server` → `Run`.

**La page affiche des tirets** → le serveur est arrêté. Lancez `python monitor.py`
dans une invite pour voir l'erreur.

**Rien ne démarre** → ouvrez une invite dans ce dossier et lancez :

```bat
python monitor.py
```

Le message d'erreur exact s'affichera.

**La fenêtre ne s'ouvre pas** → lancez `python viewer.py` de la même façon.

## Crédits

Ce projet s'appuie sur le travail d'autres :

- [pywebview](https://pywebview.flowrl.com/) — fenêtre WebView2 (licence MIT)
- [psutil](https://github.com/giampaolo/psutil) — mesures système (licence BSD)
- [screeninfo](https://github.com/rr-/screeninfo) — détection des écrans (licence MIT)
- [Chart.js](https://www.chartjs.org/) — courbes (licence MIT)
- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) — capteurs (licence MPL 2.0)

## Licence

MIT — voir le fichier `LICENSE`.
