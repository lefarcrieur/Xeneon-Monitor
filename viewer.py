#!/usr/bin/env python3
"""
viewer.py — Xeneon Monitor : fenêtre d'affichage (pywebview / WebView2).

Choisit l'écran par sa résolution : 2560x720 (Xeneon Edge) en priorité,
sinon l'écran principal. Se place en plein écran, sans bordures, sans
barre d'adresse ni onglets.
"""
from __future__ import annotations

import os
import sys
import threading
import time
import urllib.request

URL = "http://127.0.0.1:8770/"
TARGET_W, TARGET_H = 2560, 720
TOLERANCE = 40          # marge acceptée autour de 2560x720


def wait_for_server(timeout=30):
    """Attend que le serveur réponde, sinon on affiche une page d'erreur."""
    deadline = time.time() + timeout
    while time.time() < deadline:
        try:
            with urllib.request.urlopen(URL + "stats", timeout=2) as r:
                if r.status == 200:
                    return True
        except Exception:
            time.sleep(0.5)
    return False


def pick_screen():
    """
    Retourne (index, x, y, largeur, hauteur) de l'écran à utiliser.
    Priorité : la résolution du Xeneon Edge ; sinon l'écran principal.
    """
    try:
        from screeninfo import get_monitors  # optionnel
    except ImportError:
        return None
    try:
        mons = get_monitors()
    except Exception:
        return None
    if not mons:
        return None
    # 1) un écran dont la résolution correspond au Edge
    for i, m in enumerate(mons):
        if abs(m.width - TARGET_W) <= TOLERANCE and abs(m.height - TARGET_H) <= TOLERANCE:
            print(f"[viewer] Xeneon Edge détecté : {m.width}x{m.height} en ({m.x},{m.y})")
            return (i, m.x, m.y, m.width, m.height)
    # 2) sinon l'écran principal
    for i, m in enumerate(mons):
        if getattr(m, "is_primary", False):
            print(f"[viewer] Xeneon absent — écran principal {m.width}x{m.height}")
            return (i, m.x, m.y, m.width, m.height)
    m = mons[0]
    print(f"[viewer] Xeneon absent — premier écran {m.width}x{m.height}")
    return (0, m.x, m.y, m.width, m.height)


def main():
    try:
        import webview
    except ImportError:
        print("pywebview manquant.  ->  pip install pywebview", file=sys.stderr)
        return 1

    live = wait_for_server()
    if not live:
        print("[viewer] Le serveur ne répond pas — la page s'affichera hors ligne.",
              file=sys.stderr)

    screen = pick_screen()

    # Le bouton de la page peut fermer la fenetre IMMEDIATEMENT, sans passer
    # par le serveur : c'est ce qui rend la fermeture instantanee, comme le
    # bouton de Windows. La page appelle window.pywebview.api.fermer().
    #
    # Cette classe doit etre definie AVANT create_window, puisqu'elle lui est
    # passee en parametre (js_api).
    fenetre = {}

    class Api:
        def fermer(self):
            w = fenetre.get("w")
            try:
                if w is not None:
                    w.destroy()
                else:
                    os._exit(0)
            except Exception:
                os._exit(0)
            return True

    api = Api()

    # La fenetre est creee SANS cadre et SANS plein ecran, a la taille exacte
    # du Xeneon. Un « fullscreen » en plus ferait lutter les deux mecanismes :
    # pywebview mettait alors plusieurs minutes a se stabiliser.
    #
    # La taille vient de la resolution forcee, pas de ce que Windows rapporte :
    # screeninfo annonce parfois une taille logique (mise a l'echelle 125 %),
    # d'ou une fenetre trop haute qui laissait un fond visible en bas.
    if screen:
        _, x, y, w, h = screen
        # on force la taille cible quand l'ecran correspond au Xeneon
        if abs(w - TARGET_W) <= TOLERANCE and abs(h - TARGET_H) <= TOLERANCE:
            w, h = TARGET_W, TARGET_H
        window = webview.create_window(
            "Xeneon Monitor", URL,
            x=x, y=y, width=w, height=h,
            fullscreen=False, frameless=True, easy_drag=False,
            resizable=False, on_top=False, background_color="#0c0c0d",
            js_api=api,
        )
    else:
        window = webview.create_window(
            "Xeneon Monitor", URL,
            fullscreen=True, background_color="#0c0c0d",
            js_api=api,
        )

    fenetre["w"] = window

    # Surveillance : quand le serveur s'ARRETE, la fenetre se ferme d'elle-meme.
    #
    # Attention : le serveur peut legitimement ne pas repondre pendant
    # plusieurs secondes (cycle de ping, lecture des capteurs). Un compteur
    # court fermait la fenetre alors que tout allait bien. On exige donc
    # vingt secondes d'absence ET la disparition du port, ce qui distingue
    # « occupe » de « arrete ».
    def port_ouvert():
        """Le serveur ecoute-t-il encore sur le port ?"""
        import socket
        s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        s.settimeout(1.0)
        try:
            return s.connect_ex(("127.0.0.1", 8770)) == 0
        except Exception:
            return False
        finally:
            s.close()

    def watch_server(win, w):
        absences = 0
        while True:
            time.sleep(2.0)
            vivant = False
            try:
                with urllib.request.urlopen(URL + "stats", timeout=6) as r:
                    vivant = (r.status == 200)
            except Exception:
                vivant = False
            if vivant:
                absences = 0
                continue
            # pas de reponse : le serveur est-il seulement occupe ?
            if port_ouvert():
                absences = 0
                continue
            absences += 1
            # dix cycles de 2 s sans port ni reponse : le serveur est parti
            if absences >= 10:
                try:
                    w.destroy()
                except Exception:
                    pass
                return

    threading.Thread(target=watch_server, args=(window, window), daemon=True).start()

    # Une fois la fenetre prete : zoom a 100 % et fond sombre. WebView2 garde
    # parfois un zoom d'une session precedente, ce qui decalait la mise en page
    # pendant plusieurs minutes.
    # pywebview appelle ce gestionnaire SANS argument : il ne faut donc pas
    # en declarer. On passe par la fenetre capturee dans la closure.
    def on_loaded(*_args, **_kwargs):
        # 1. replacer et redimensionner la fenetre, depuis le thread de l'UI
        if screen:
            _, x, y, w, h = screen
            if abs(w - TARGET_W) <= TOLERANCE and abs(h - TARGET_H) <= TOLERANCE:
                w, h = TARGET_W, TARGET_H
            for _ in range(6):
                try:
                    window.move(x, y)
                    window.resize(w, h)
                except Exception:
                    pass
                time.sleep(0.8)
        # 2. zoom a 100 % et rafraichissement de la mise en page
        for _ in range(4):
            try:
                window.evaluate_js("document.body.style.zoom='100%';"
                                   "document.documentElement.style.overflow='hidden';")
                window.evaluate_js("window.dispatchEvent(new Event('resize'));")
            except Exception:
                pass
            time.sleep(0.6)

    try:
        window.events.loaded += on_loaded
    except Exception:
        pass

    try:
        webview.start(gui="edgechromium", debug=False)
    except Exception:
        webview.start()
    return 0


if __name__ == "__main__":
    sys.exit(main())
