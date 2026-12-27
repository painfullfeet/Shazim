# Code signing policy / Politique de signature du code

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

*Signature de code gratuite fournie par [SignPath.io](https://about.signpath.io), certificat de la [SignPath Foundation](https://signpath.org).*

## What is signed / Ce qui est signé

Only `Shazim.exe` (released as `Shazim-Setup-x.y.z.exe` and inside `Shazim-x.y.z-portable-x64.zip`), built from this
repository by the GitHub Actions workflow [`sign-release.yml`](.github/workflows/sign-release.yml). Every signing request
is approved by hand. No third-party binary is signed.

*Seul `Shazim.exe` est signé (publié sous le nom `Shazim-Setup-x.y.z.exe` et dans le .zip portable), compilé depuis ce
dépôt par le workflow GitHub Actions `sign-release.yml`. Chaque demande de signature est approuvée à la main. Aucun
binaire tiers n'est signé.*

## Team roles / Rôles

| Role / Rôle | Members / Membres |
|---|---|
| Committers and reviewers / Auteurs et relecteurs | [painfullfeet](https://github.com/painfullfeet) |
| Approvers / Approbateurs | [painfullfeet](https://github.com/painfullfeet) |

Changes from other contributors are reviewed by a committer before they are merged.
Every team member uses multi-factor authentication on GitHub and SignPath.

*Les contributions extérieures sont relues avant d'être fusionnées. Tous les membres utilisent l'authentification à
plusieurs facteurs sur GitHub et SignPath.*

## Privacy policy / Confidentialité

Apart from the daily update check described below (on by default, can be turned off in Settings), this program will not
transfer any information to other networked systems unless specifically requested by the user or the person installing
or operating it. The services it contacts, and why:

*En dehors de la recherche quotidienne de mises à jour (activée par défaut, désactivable dans les réglages), ce programme
ne transmet aucune information à d'autres systèmes en réseau sauf à la demande de l'utilisateur. Les services contactés,
et pourquoi :*

| Service | When / Quand | What is sent / Ce qui est envoyé |
|---|---|---|
| Shazam (`amp.shazam.com`) | You identify a song, or Auto Shazim is on / Identification ou Auto Shazim | A spectral fingerprint of up to 12 s (never the audio) and a fixed, generic location / Une empreinte spectrale (jamais le son) et une position fixe et générique |
| LRCLIB (`lrclib.net`), then NetEase Music and lyrics.ovh as fallbacks / puis NetEase Music et lyrics.ovh en secours | Lyrics (can be turned off) / Paroles (désactivable) | Artist, title, album, duration / Artiste, titre, album, durée |
| Google Translate (`translate.googleapis.com`) | Lyrics translation or romanization, off by default / Traduction ou romanisation des paroles, désactivée par défaut | The lyrics text / Le texte des paroles |
| NetEase Music and LRCLIB search / Recherche NetEase et LRCLIB | Search by lyrics / Recherche par paroles | The words you type / Les mots tapés |
| Discord app on this PC (local pipe) / Application Discord de ce PC (canal local) | "Show the song on Discord", off by default / « Afficher le morceau sur Discord », désactivé par défaut | Title, artist, album, artwork link / Titre, artiste, album, lien de la pochette |
| Apple iTunes Search | The Search page / Page Rechercher | The words you type / Les mots tapés |
| Apple chart feeds (`rss.marketingtools.apple.com`) | The Top tab of the Search page / Onglet Top de la page Rechercher | The country you pick / Le pays choisi |
| Deezer, MusicBrainz | Track details / Fiche du morceau | Artist and title / Artiste et titre |
| Deezer | Artist page / Page artiste | The artist name, then Deezer ids / Le nom de l'artiste, puis des identifiants Deezer |
| Deezer | New releases, once a day (can be turned off) / Nouveautés, une fois par jour (désactivable) | The names of your 25 most Shazamed artists / Les noms de vos 25 artistes les plus shazimés |
| YouTube, Shazam video service, yt-dlp | Playing a full song / Écoute en entier | Artist and title, or the video id / Artiste et titre, ou l'identifiant de la vidéo |
| YouTube Music search (`music.youtube.com`) | Finding the song without its video's extra scenes, or its video / Trouver la chanson sans les scènes du clip, ou son clip | Artist and title, or the words you type / Artiste et titre, ou les mots tapés |
| Deezer | Search, artists and albums, songs in the same style, popular playlists (phone) / Recherche, artistes et albums, morceaux du même style, playlists populaires (téléphone) | The words you type, artist names / Les mots tapés, des noms d'artistes |
| Audius, Internet Archive (phone only / téléphone seulement) | Free music / Musique libre | The words you type; they see your IP address when a song plays or downloads / Les mots tapés ; ils voient votre adresse IP quand un morceau joue ou se télécharge |
| Ticketmaster (`app.ticketmaster.com`), only with your own key / seulement avec votre clé | Concerts (Search tab, artist page) / Concerts (onglet de Rechercher, page artiste) | Your key, artist names and a country code; never your city / Votre clé, des noms d'artistes et un code pays ; jamais votre ville |
| Radio Browser | The Radio page / Page Radio | Your country code and searches / Code pays et recherches |
| Apple Podcasts, then each podcast's own host / puis l'hébergeur de chaque podcast | The Podcasts page / Page Podcasts | Your searches and country; hosts see your IP address / Recherches et pays ; les hébergeurs voient votre adresse IP |
| fyyd (`api.fyyd.de`), gpodder (`gpodder.net`) | A podcast Apple lists without its feed / Podcast dont Apple ne donne pas le flux | The podcast's title / Le titre du podcast |
| YouTube Data API (`googleapis.com`), only with your own key / seulement avec votre clé | A song not found otherwise / Chanson introuvable autrement | Your key, artist and title / Votre clé, artiste et titre |
| TheAudioDB | Official video of a song / Clip officiel d'un morceau | Artist, title / Artiste, titre |
| OpenFreeMap (`tiles.openfreemap.org`) | The map of the Radio page / Carte de la page Radio | The area of the map you look at / La zone de la carte affichée |
| GitHub (`api.github.com`) | Update check, once a day (can be turned off) / Mises à jour, une fois par jour (désactivable) | Nothing personal / Rien de personnel |

No account, no advertising, no usage statistics. Your library and settings stay on your PC
(`%LOCALAPPDATA%\Shazim`). The uninstaller (Windows Settings → Apps) removes the app and, if you choose, your data.
See also the Privacy section of the [README](README.md#privacy) and [SECURITY.md](SECURITY.md).

*Pas de compte, pas de publicité, pas de statistiques d'utilisation. La bibliothèque et les réglages restent sur le PC.
Le désinstalleur (Paramètres Windows → Applications) retire l'application et, si tu le choisis, tes données.*
