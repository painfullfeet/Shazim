<div align="center">

<img src="docs/icon.png" alt="Logo de Shazim" width="96">

# Shazim Song

**Trouve le titre de n'importe quelle musique jouée sur ton PC, en un clic.**

Reconnaissance musicale gratuite et open source pour Windows 10 et 11.<br>
Sans compte, sans pub, sans clé API.

[![Version](https://img.shields.io/github/v/release/painfullfeet/Shazim?style=for-the-badge&label=Version&color=ff4d6d)](https://github.com/painfullfeet/Shazim/releases/latest)
[![Téléchargements](https://img.shields.io/github/downloads/painfullfeet/Shazim/total?style=for-the-badge&label=T%C3%A9l%C3%A9chargements&color=2b2540)](https://github.com/painfullfeet/Shazim/releases)
[![Cette version](https://img.shields.io/github/downloads/painfullfeet/Shazim/latest/total?style=for-the-badge&label=Cette%20version&color=2b2540)](https://github.com/painfullfeet/Shazim/releases/latest)
[![Étoiles](https://img.shields.io/github/stars/painfullfeet/Shazim?style=for-the-badge&label=%C3%89toiles&color=2b2540)](https://github.com/painfullfeet/Shazim/stargazers)<br>
[![Build](https://img.shields.io/github/actions/workflow/status/painfullfeet/Shazim/build.yml?branch=main&label=Build)](https://github.com/painfullfeet/Shazim/actions/workflows/build.yml)
[![Sortie le](https://img.shields.io/github/release-date/painfullfeet/Shazim?label=Sortie%20le&color=ff4d6d)](https://github.com/painfullfeet/Shazim/releases/latest)
![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
[![Licence GPL-3.0](https://img.shields.io/badge/Licence-GPL--3.0-blue)](LICENSE)

[Télécharger pour Windows](https://github.com/painfullfeet/Shazim/releases/latest) · [Toutes les versions](https://github.com/painfullfeet/Shazim/releases)

[English](README.md) · **Français** · [Español](README.es.md) · [Deutsch](README.de.md)

</div>

<br>

<p align="center">
  <img src="docs/demo.gif" alt="Démo de Shazim : un morceau est trouvé, écouté en entier, puis des suggestions dans Rechercher" width="760">
</p>

## Ce que fait Shazim

Sur téléphone, on ouvre Shazam. Sur PC, la musique sort du casque et le téléphone ne l'entend pas.
Shazim écoute directement le son de ton ordinateur, sans micro ni câble, et te donne le titre en quelques secondes.
Il peut aussi utiliser ton micro pour la musique de la pièce, ou les deux sources en même temps.

- **Reconnaissance** : son du PC, micro ou les deux. Une première réponse après 4 secondes d'écoute.
- **Auto Shazim** : écoute en arrière-plan, enregistre chaque nouveau morceau et indique l'application qui le jouait.
- **Morceaux en entier** : écoute n'importe quel morceau en entier avec son clip, fondu enchaîné, lecture sans coupure et file d'attente. Tes propres fichiers (FLAC, MP3) passent en priorité.
- **Bibliothèque** : recherche, favoris, playlists, statistiques d'écoute, export CSV ou JSON.
- **Paroles synchronisées** : façon karaoké, elles suivent la chanson.
- **Radio** : plus de 50 000 radios en ligne ; avec Auto Shazim, chaque morceau diffusé arrive dans ta bibliothèque.
- **Podcasts** : recherche, classements par genre, abonnements, reprise là où tu t'es arrêté, vitesse, écoute hors ligne, import et export OPML.
- **Toujours là** : widget compact toujours visible, pop-up quand un morceau est trouvé, raccourcis globaux.
- **À ton goût** : 5 thèmes (dont ASCII), 5 couleurs d'accent ou la tienne, 4 langues (français, anglais, espagnol, allemand).
- **Mises à jour intégrées** : vérifiées une fois par jour, contrôlées (signature et SHA-256) avant l'installation.

## Captures d'écran

<p align="center">
  <img src="docs/screenshots/home.png" alt="Écran d'écoute" width="49%">
  <img src="docs/screenshots/track.png" alt="Fiche d'un morceau" width="49%">
</p>
<p align="center">
  <img src="docs/screenshots/library.png" alt="Bibliothèque" width="49%">
  <img src="docs/screenshots/lyrics.png" alt="Paroles synchronisées" width="49%">
</p>

## Installation

1. Télécharge `Shazim-Setup-x.y.z.exe` depuis la [dernière version](https://github.com/painfullfeet/Shazim/releases/latest) (environ 230 Mo, .NET inclus).
2. Lance-le, choisis tes options et clique sur **Installer**. Pas besoin de droits administrateur.
3. Shazim s'installe pour ton compte Windows uniquement, dans `%LOCALAPPDATA%\Programs\Shazim`.

Si Windows affiche « Windows a protégé votre ordinateur », clique sur **Informations complémentaires** puis **Exécuter quand même**. Ça arrive avec les logiciels gratuits sans certificat de signature payant. Tu peux vérifier le fichier avec la somme SHA-256 publiée avec chaque version : `Get-FileHash .\Shazim-Setup-x.y.z.exe`.

**Mettre à jour** : Shazim te prévient quand une nouvelle version sort et l'installe en un clic. Ta bibliothèque et tes réglages sont conservés.<br>
**Désinstaller** : Paramètres Windows, Applications, Applications installées, Shazim, Désinstaller. Tu choisis de garder ou non ta bibliothèque.

**Android** : l'application de Shazim pour téléphone s'appelle Kelzik (Android 8 ou plus récent, version de test). Télécharge `Kelzik-x.y.z.apk` depuis [ses versions](https://github.com/painfullfeet/Shazim/releases?q=Kelzik), ouvre-le sur le téléphone et autorise l'installation. Une nouvelle version s'installe par-dessus l'ancienne et garde tes données.

## Utilisation

1. Lance de la musique : une vidéo, un jeu, un stream, Spotify.
2. Clique sur le gros bouton de l'écran *Écouter*, ou appuie sur `Espace`.
3. La fiche du morceau s'ouvre quelques secondes plus tard et le morceau est enregistré dans ta bibliothèque.

| Raccourci | Action |
|---|---|
| `Ctrl+Maj+S` | Identifier un morceau, depuis n'importe où dans Windows |
| `Ctrl+Maj+A` | Activer ou couper Auto Shazim, depuis n'importe où dans Windows |
| `Ctrl+1` à `Ctrl+8` | Rechercher, Écouter, Bibliothèque, Playlists, Radio, Podcasts, Statistiques, Réglages |
| `Ctrl+B` | Réduire ou agrandir la barre latérale |
| `F11` | Plein écran |

## Confidentialité

- L'audio reste en mémoire 12 secondes au plus et n'est jamais enregistré sur le disque.
- Sans connexion, seule l'empreinte spectrale est gardée sur le PC (50 au plus, 30 jours au plus) pour être envoyée au retour d'Internet.
- Seule une empreinte spectrale calculée sur ton PC est envoyée pour la reconnaissance, jamais le son.
- Pas de compte, pas de pub, pas de statistiques d'utilisation, pas de géolocalisation.
- Tes données restent sur ton PC, dans `%LOCALAPPDATA%\Shazim`.
- Les paroles ([LRCLIB](https://lrclib.net)) ne reçoivent que l'artiste, le titre, l'album et la durée ; la recherche de clips, que l'artiste et le titre ; l'onglet Rechercher, que les mots que tu tapes. Les paroles et la recherche de mises à jour se désactivent dans les réglages.
- La carte des radios vient d'[OpenFreeMap](https://openfreemap.org), qui voit ton adresse IP et la zone que tu regardes.
- Podcasts : Apple reçoit les mots que tu cherches et le pays des classements ; l'hébergeur de chaque podcast voit ton adresse IP, comme dans toute application de podcasts.
- yt-dlp est téléchargé à la première utilisation et se désactive dans Réglages, Lecture. Il n'est pas autorisé par les conditions de YouTube. Activé, le son est lu dans Shazim et les prochains morceaux sont téléchargés à l'avance dans le dossier des données, avec une limite de taille et un bouton Vider.
- [Code signing policy](CODE_SIGNING_POLICY.md) (politique de signature du code) : qui compile et signe Shazim, et chaque service en ligne contacté.
- Détails dans [SECURITY.md](SECURITY.md).

## Questions fréquentes

<details>
<summary>« Aucun son détecté »</summary>

Vérifie que la musique joue et n'est pas en sourdine. Dans **Réglages**, choisis la bonne sortie audio (celle de ton casque si tu en utilises un) puis clique sur **Tester**.
</details>

<details>
<summary>« Morceau introuvable »</summary>

Réessaie pendant un passage plus reconnaissable, comme le refrain. Les remix très rares, les sorties toutes récentes et les passages parlés sont parfois inconnus.
</details>

<details>
<summary>Est-ce que ça marche hors ligne ?</summary>

Non, la reconnaissance a besoin d'Internet. Ta bibliothèque reste consultable hors ligne.
</details>

<details>
<summary>Où sont mes données ? Comment tout effacer ?</summary>

Dans `%LOCALAPPDATA%\Shazim` (bouton **Ouvrir le dossier des données** dans les réglages). À la désinstallation, coche l'option pour supprimer aussi ta bibliothèque et tes réglages.
</details>

<details>
<summary>Existe-t-il une version Mac ou Linux ?</summary>

Non, Shazim est pour Windows 10 et 11 (64 bits). Sous Linux, [SongRec](https://github.com/marin-m/SongRec), sur lequel repose la reconnaissance, est une très bonne alternative.
</details>

## Compiler depuis les sources

Prérequis : Windows 10/11 et le [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/painfullfeet/Shazim.git
cd Shazim
./run.ps1          # compile et lance
./test.ps1         # tests unitaires
./release.ps1      # produit dist\Shazim-Setup-<version>.exe
```

L'architecture du code est décrite dans [ARCHITECTURE.md](ARCHITECTURE.md). Les signalements de bugs et les contributions sont les bienvenus dans les [Issues](https://github.com/painfullfeet/Shazim/issues).

<a id="licences"></a>

## Crédits et licences

Créé par **Painfullfeet**, avec l'aide de [Claude](https://claude.ai), l'assistant IA d'Anthropic.

| Élément | Source | Licence |
|---|---|---|
| Algorithme de signature audio | Portage C# de [SongRec](https://github.com/marin-m/SongRec) | GPL-3.0 |
| Capture et lecture audio | [NAudio](https://github.com/naudio/NAudio) | MIT |
| Flux audio (facultatif) | [yt-dlp](https://github.com/yt-dlp/yt-dlp) | Unlicense |
| Tags des fichiers de musique | [TagLib#](https://github.com/mono/taglib-sharp) | LGPL-2.1 |
| Base de données | [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | MIT |
| Police | [Outfit](https://github.com/Outfitio/Outfit-Fonts) | [SIL OFL 1.1](assets/licenses/Outfit-OFL.txt) |
| Icônes | [Phosphor Icons](https://phosphoricons.com) | [MIT](assets/licenses/Phosphor-MIT.txt) |
| Logos des plateformes | [Simple Icons](https://simpleicons.org) | CC0 1.0 |
| Paroles synchronisées | [LRCLIB](https://lrclib.net) | |
| Clips officiels | [TheAudioDB](https://www.theaudiodb.com) | |
| Musique libre (téléphone) | [Audius](https://audius.co), [Internet Archive](https://archive.org/details/netlabels) | chaque morceau garde la licence de son auteur |
| Recherche et classements de podcasts | Apple Podcasts, puis le flux RSS de chaque podcast | |
| Radios | [Radio Browser](https://www.radio-browser.info) | |
| Carte des radios | Données [OpenStreetMap](https://www.openstreetmap.org/copyright), tuiles [OpenFreeMap](https://openfreemap.org) / [OpenMapTiles](https://www.openmaptiles.org), dessinées par [MapLibre GL JS](https://maplibre.org) | ODbL, [BSD-3](assets/licenses/MapLibre-BSD.txt) |
| Crédits et suggestions | [MusicBrainz](https://musicbrainz.org), [ListenBrainz](https://listenbrainz.org), [API Deezer](https://developers.deezer.com) | |
| Morceaux en entier | [Lecteur YouTube IFrame](https://developers.google.com/youtube/iframe_api_reference) dans [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) | Conditions d'utilisation de YouTube |
| Inspiration design | [ui-ux-pro-max-skill](https://github.com/nextlevelbuilder/ui-ux-pro-max-skill) | |
| Recherche | [iTunes Search API](https://performance-partners.apple.com/search-api) | |
| Métadonnées et extraits | Service de reconnaissance Shazam | |

Shazim est un logiciel libre distribué sous licence [GNU GPL v3](LICENSE).

Shazim est un projet personnel et indépendant. Il n'est pas affilié à Shazam ni à Apple Inc., qui ne l'approuvent ni ne le soutiennent. « Shazam » est une marque d'Apple Inc. Shazim utilise un service de reconnaissance non documenté qui peut changer ou cesser de fonctionner à tout moment. Les pochettes, titres et extraits appartiennent à leurs ayants droit.

<br>

<p align="center">
  <sub>Fait par Painfullfeet. Si Shazim t'est utile, tu peux <a href="https://buymeacoffee.com/painfullfeet">m'offrir un café</a>.</sub>
</p>
