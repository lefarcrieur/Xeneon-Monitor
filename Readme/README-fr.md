# Xeneon Monitor — tableau de bord pour Corsair Xeneon Edge 14.5"

Une application Windows qui affiche en plein écran les mesures de votre machine
sur un Corsair Xeneon Edge (2560 × 720). Tout tient sur une seule bande, sans
défilement : processeur, carte graphique, mémoire vive, réseau, latence et
performances de jeu.

Application .NET 8 autonome : aucun script, aucun serveur, aucune console.
Vous double-cliquez, l'écran s'allume.

## Ce que ça affiche

**Machine** — configuration, temps de fonctionnement, adresse IP, puis un état
général qui résume les seuils franchis et la liste des processus les plus
gourmands en processeur.

**Performance de jeu** — les FPS en grand, avec les 1 % et 0,1 % low (les
micro-freezes), le temps par image et le rapport FPS par watt. La tuile
n'affiche rien tant qu'aucun jeu ne tourne.

**Processeur, Carte graphique, Mémoire vive** — pour chacun : un anneau de
charge avec ses zones de seuil, ses températures avec leurs barres, et ses
valeurs (fréquence, consommation, VRAM, swap).

**Réseau** — interface, adresse, passerelle, DNS, connexions, perte de paquets
et débit instantané.

**Latence** — ping vers quatre serveurs, avec une barre graduée.

Chaque mesure a ses propres seuils : vert en dessous, ambre à l'approche, rouge
au-delà. Les températures suivent les limites de chaque composant.

## Prérequis

**Windows 10 ou 11, 64 bits.** L'application est autonome : .NET n'a pas besoin
d'être installé.

**LibreHardwareMonitor**, à installer une fois, depuis sa page GitHub. C'est lui
qui fournit les températures et les puissances : aucune API Windows ne les
expose sans pilote.

Lancez-le **en administrateur**, puis dans son menu :

1. `Options` → `Remote Web Server` → `Interface / Port`
2. choisissez l'interface **`0.0.0.0`** et le port **8085**
3. validez, puis refaites `Options` → `Remote Web Server` → **`Run`**

Ce dernier point compte : le serveur web ne démarre pas tout seul au lancement
du programme. Vérification : `http://127.0.0.1:8085/data.json` doit afficher du
texte dans votre navigateur.

## Installation

Décompressez l'archive où vous voulez. Elle contient trois fichiers :

| Fichier | Rôle |
|---|---|
| `XeneonMonitor.exe` | L'application |
| `PresentMon-2.6.1-x64.exe` | La mesure des FPS (voir ci-dessous) |
| `LICENSE-PresentMon.txt` | La licence de PresentMon |

Puis **lancez `XeneonMonitor.exe` en administrateur** — clic droit → `Exécuter en
tant qu'administrateur`. Sans ces droits, Windows n'autorise pas l'accès aux
compteurs système, et plusieurs valeurs resteront vides.

Pour un lancement plus commode, créez un raccourci sur le bureau, puis dans ses
propriétés (`Raccourci` → `Avancé`) cochez **« Exécuter en tant
qu'administrateur »**.

## L'écran

L'application cherche un écran en **2560 × 720** et s'y installe en plein écran,
sans cadre ni barre de titre. Si elle ne le trouve pas, elle utilise l'écran
principal, également en plein écran.

## Changer la couleur

Le bouton palette, en haut à droite, ouvre sept teintes prêtes à l'emploi, plus
un champ pour un code hexadécimal libre. Le choix est conservé d'un lancement à
l'autre, dans `%APPDATA%\XeneonMonitor\reglages.txt`.

Les couleurs de seuil — vert, ambre, rouge — ne suivent pas ce réglage : elles
gardent leur sens d'alerte.

Le bouton à côté ferme l'application.

## PresentMon

L'application embarque **PresentMon**, développé par Intel Corporation, sous
licence MIT. C'est lui qui mesure les images par seconde : sur Windows, il n'y a
pas d'autre moyen fiable d'obtenir les FPS d'un jeu, et notamment les 1 % low.

PresentMon est distribué tel quel, sans modification. Sa licence et la liste de
ses composants tiers se trouvent dans `LICENSE-PresentMon.txt`.

Il est lancé automatiquement par l'application, en tâche de fond, sans fenêtre.

## Ce qui peut manquer

**Aucune température** → LibreHardwareMonitor n'est pas lancé, n'est pas en
administrateur, ou son serveur web n'est pas démarré. Voir la section
`Installation`.

**Les FPS restent vides en jeu** → l'application n'a pas les droits
d'administrateur, ou `PresentMon-2.6.1-x64.exe` n'est plus à côté d'elle.

**Le processeur indique une température mais pas de puissance** → certains
modèles n'exposent pas cette valeur, elle restera vide.

**La tension du connecteur 12VHPWR** n'est exposée par aucun outil accessible à
une application — ni LibreHardwareMonitor, ni `nvidia-smi`. GPU-Z la lit, mais ne
la partage pas.

## Configuration matérielle

Écrit et testé sur un Ryzen 7 9800X3D et une RTX 5090. La lecture des capteurs
reconnaît les noms employés par LibreHardwareMonitor pour AMD, Intel et NVIDIA :
sur d'autres configurations, les mesures disponibles s'affichent et les autres
sont simplement absentes.

## Licence

MIT — voir `LICENSE`. Copyright (c) 2026 Lefarcrieur.

Ce logiciel embarque PresentMon (Intel Corporation), sous licence MIT — voir
`LICENSE-PresentMon.txt`.
