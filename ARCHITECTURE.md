# Architecture

```
src/Shazim/
  Core/    logique métier, sans interface (net10.0-windows, NAudio)
  Data/    stockage SQLite
  App/     application WPF (exécutable Shazim.exe)
  Tests/   tests xUnit
```

## Chemin d'une identification

```
Clic / raccourci / menu / Auto Shazim
  → IdentificationService.IdentifyAsync(sources)
      → IAudioCaptureService.StartSession     une session par source : son du PC (loopback) et/ou micro
      → toutes les 4 s jusqu'au maximum :
          Snapshot (12 dernières secondes) de chaque source → test de silence
          → ShazamRecognitionService           en parallèle sur les sources qui entendent quelque chose
              ShazamSignature (16 kHz mono, FFT 2048, pics spectraux)
              → POST amp.shazam.com/discovery/v5/.../tag
      → LibraryService.AddTrack + RecordDetection (source PC/micro ; sauf doublon en mode auto)
      → événement TrackIdentified (avec l'ancre de lecture pour les paroles)
  → NowPlayingService → LyricsService (LRCLIB, cache) → fiche et widget
```

## Core

| Élément | Rôle |
|---|---|
| `AppPaths` | Dossier de données `%LOCALAPPDATA%\Shazim` (ou `SHAZIM_DATA_DIR`), transfert depuis l'ancien nom |
| `CoreText` | Textes du cœur traduits par l'app (le français sert de repli) |
| `Audio/AudioClip`, `AudioDsp` | Échantillons, mixage mono, rééchantillonnage à noyau sinc tabulé, FFT, WAV |
| `Services/AudioCaptureService` | Sessions WASAPI (sortie ou micro, par défaut ou choisi), niveau RMS en direct |
| `Recognition/ShazamSignature` | Portage de l'algorithme SongRec (vérifié contre sa source), encodage binaire + CRC32 |
| `Recognition/ShazamRecognitionService` | Requête et lecture de la réponse : métadonnées, extrait, plateformes disponibles |
| `Recognition/IdentificationService` | Pipeline progressif multi-sources, silence, erreurs réseau, annulation |
| `Services/LibraryService` | Bibliothèque, recherche sans accents, tris, favoris, historique par morceau, export |
| `Services/DeduplicationService` | Fenêtre anti-doublon pour Auto Shazim |
| `Services/FileLogger` | Journal fichier avec gabarits `{Nom}` et rotation à 2 Mo |
| `Services/LibraryStats` | Statistiques calculées depuis l'historique : 30 derniers jours, top artistes et genres, morceau du mois, sources (`SourceKinds`) |
| `Audio/BeatDetector` | Détection des temps (kicks) sur le niveau des basses, comparé à la moyenne et à l'écart récents |
| `Lyrics/LrcParser`, `TrackLyrics` | Lecture des paroles LRC (plusieurs horodatages par ligne, `[offset:]`), ligne en cours par recherche dichotomique |
| `Lyrics/LyricsService` | Paroles LRCLIB (`/api/get` puis `/api/search`), meilleur candidat, cache disque `lyrics\` (absences gardées 7 jours) |
| `Lyrics/PlaybackAnchor` | Position dans le morceau : `matches[0].offset` de Shazam + temps écoulé depuis le début de l'extrait |
| `Updates/UpdateParser` | Réponse GitHub « latest release », comparaison des versions, lecture de `SHA256SUMS.txt`, résumé des notes |

## Data

`SqliteTrackRepository` : schéma créé une seule fois, clés étrangères actives (suppression en cascade), mode WAL,
migration des anciennes bases, requêtes jointes (compteur d'écoutes, première et dernière écoute, favoris).

## App

| Élément | Rôle |
|---|---|
| `App.xaml.cs` | Instance unique, hôte d'injection de dépendances, zone de notification, raccourcis, erreurs globales |
| `SettingsService` | `settings.json` (v4) : source audio, couleur, Auto Shazim… ; écriture atomique, migrations, purge des anciennes clés |
| `Services/IdentifyController` | État partagé des identifications manuelles (bouton, mini lecteur, menu, raccourci) |
| `Services/AutoShazamService` | Boucle d'arrière-plan avec attente interrompable et repli progressif en cas d'erreur |
| `Services/PreviewPlayer` | Lecture des extraits (Media Foundation + WASAPI), un seul lecteur pour toute l'app |
| `Services/ThemeService` | Thèmes (Nuit, Minuit, Clair, Suivre Windows) et couleurs d'accent (5 + personnalisée), appliqués à chaud via `DynamicResource` |
| `Services/UpdateService` | Mises à jour : GitHub (sans jeton, une fois par jour), téléchargement, contrôle SHA-256, installateur `--setup --quiet` |
| `Services/NowPlayingService` | Morceau en cours, position (ancre Shazam + décalage ±) et paroles, partagés par la fiche et le widget |
| `Services/TrayService`, `SilentBalloon` | Icône et notifications Windows ; sans son via `Shell_NotifyIcon` + `NIIF_NOSOUND` |
| `Services/HotkeyService`, `StartupService` | `RegisterHotKey`, clé `Run` de Windows |
| `Views/HomeView` | Bouton d'écoute avec aura ou pulsation au rythme (`MusicVisualizer` + `BeatDetector`), résultat en plein écran |
| `Views/LibraryView` | Liste des morceaux avec extraits ; ouvre `TrackDetailView` en pop-up |
| `Views/TrackDetailView` | Fiche réutilisable : extrait, plateformes, paroles (karaoké quand le morceau passe), informations, historique |
| `Views/StatsView` | Page Statistiques (chiffres, graphique des 30 jours, moments forts, classements, sources) |
| `Views/SettingsView`, `UpdateDialog` | Réglages enregistrés automatiquement ; carte « Mise à jour disponible » |
| `MiniWindow` | Widget compact toujours visible : pochette, titre, Auto Shazim, identifier, ligne des paroles ; position mémorisée |
| `ToastWindow` | Pop-up « morceau trouvé » façon Shazim (sans focus, sans bouton dans la barre des tâches, masqué après 6 s) |
| `Themes/Theme.xaml`, `Icons.xaml` | Palette (valeurs du thème Nuit), police Outfit intégrée, icônes Phosphor vectorielles, styles de tous les contrôles |
| `Infrastructure/Loc` | Langues (fr, en, es, de) : fichiers `Strings/*.json` intégrés, `{infra:T clé}` en XAML, changement à chaud |
| `Setup/Installer`, `SetupWindow` | Le même `Shazim.exe` sert d'installateur (`Shazim-Setup*.exe` ou `--setup`) et de désinstalleur (`--uninstall`), par utilisateur, sans droits administrateur ; avec `--silent`, aucune fenêtre et un code de sortie (pour winget, voir `winget.ps1`) |
| `Infrastructure/DevSnapshot` | Outil de développement (inactif sans `SHAZIM_SNAPSHOT_DIR`) : captures d'écran hors écran pour le README |

## Choix

- **Un seul service de reconnaissance** : Shazam, sans clé. Les anciens fournisseurs (AcoustID, AudD) et leurs clés ont été retirés ; la migration efface toute clé encore présente sur le disque.
- **Pas de capture permanente** : les sessions WASAPI sont ouvertes le temps d'une identification puis fermées.
- **Une seule `HttpClient`** pour toute l'app, avec délai d'expiration par requête.
- **Démarrage léger** : l'icône de notification (WinForms), les raccourcis, la clé de démarrage, la capture du bouton réactif et la fiche résultat sont créés une fois la fenêtre affichée ; la recherche de mise à jour attend 8 s.
- **Mises à jour sûres** : seul un fichier dont la somme SHA-256 correspond à `SHA256SUMS.txt` de la même release est lancé.

## Publication

`release.ps1` publie un exécutable unique autonome (`PublishSingleFile`, .NET inclus, ReadyToRun, **non compressé** :
mesuré, la fenêtre apparaît en ~1,5 s au lieu de ~2,5 s compressé, pour un fichier de ~230 Mo au lieu de ~90 Mo) dans
`dist\Shazim-Setup-<version>.exe` avec sa somme SHA-256. Le logo, l'icône, la police, les textes et les licences
sont des ressources intégrées : aucun fichier n'est nécessaire à côté de l'exécutable.

## Ajouter une langue

1. Copier `src/Shazim/App/Strings/en.json` en `<code>.json` et traduire les valeurs (garder `{0}`, `{1}`).
2. Ajouter `("<code>", "Nom")` à `Loc.Languages` et la culture correspondante dans `Loc.SetLanguage`.

## Version 2.3.0

| Élément | Rôle |
|---|---|
| `Infrastructure/FxCanvas` | Effets Ondes, Particules et Néon dessinés autour du bouton à chaque image |
| `Services/ThemeService` | Thème ASCII (vert phosphore) et mode multicolore (easter egg : 7 clics sur le logo d'*À propos*) |
| `Infrastructure/LyricFx` | Animations des paroles : entrée floutée, remplissage karaoké, défilement fluide |
| `Infrastructure/BrandIcons` | Logos des plateformes (Simple Icons, CC0) ; Deezer en icône neutre |
| `Core/Services/TrackExtrasService` | Date de sortie exacte, BPM, durée, crédits depuis l'API publique Deezer, en cache disque |
| `IAudioCaptureService.FindPlayingApp` | Application qui joue le son (sessions audio Windows), affichée par Auto Shazim |
| `IdentifyRequest.IgnoreTrack` | Auto Shazim ignore les extraits joués par Shazim lui-même |
## Version 3.0.0

| Élément | Rôle |
|---|---|
| `Core/Player/PlayQueue` | File de lecture : ordre, aléatoire (le morceau cliqué reste premier), répétition (non / liste / morceau) |
| `Core/Catalog/CatalogSearchService` | Recherche de morceaux dans le catalogue public iTunes (sans clé) ; résultats en `Track` de source `search` |
| `Core/Video/YouTubeVideoService` | Trouve la vidéo officielle d'un morceau avec la YouTube Data API (clé de l'utilisateur), classe les candidats, cache disque `videos\` (une recherche par morceau) et choix « Pas la bonne vidéo ? » |
| `LibraryService.LikeAsync` | « J'aime » depuis n'importe où : ajoute le morceau à la bibliothèque s'il n'y est pas (ou réutilise la copie Shazimée, même artiste et titre) |
| `Services/PlayerService` | Lecteur unique : file, état, position, volume partagé avec les extraits ; morceau entier via YouTube, sinon extrait de 30 s avec la raison |
| `Views/YouTubeHost` | Lecteur YouTube officiel (IFrame API) dans une WebView2, page servie par un hôte virtuel `player.shazim.localhost` ; aucun téléchargement de l'audio |
| `Views/PlayerBar`, `ExpandedPlayerView` | Barre du lecteur en bas de chaque page ; grande vue avec la vidéo et les paroles synchronisées sur la vraie position |
| `Views/SearchView` | Page Rechercher : résultats, écoute en entier, file d'attente, ❤ |
| `MainWindow.PlaceVideo` | La vidéo est une fenêtre native : posée au-dessus de son emplacement (barre ou grande vue) et masquée quand une fiche ou une carte s'affiche par-dessus |

Auto Shazim se met en pause tant que le lecteur joue, pour ne pas reconnaître la musique lue par Shazim lui-même.

## Version 3.1

| Élément | Rôle |
|---|---|
| `Core/Radio/RadioService` | Radios Internet de [Radio Browser](https://www.radio-browser.info) : populaires du pays ou du monde, recherche par nom ou par style, favoris (`radios.json` dans le dossier de données) ; seuls les flux MP3/AAC simples sont gardés (lus directement par Windows), un « clic » est signalé à chaque écoute comme le service le demande |
| `Views/RadioView` | Page Radio : pays, styles, recherche, favoris ; la station passe dans la barre du lecteur comme un « morceau » `radio:` sans durée |
| `PlayerService` (radio) | Flux en direct dans le moteur audio ; reprendre relance le flux. Contrairement aux morceaux, une radio **ne met pas Auto Shazim en pause** : elle est faite pour être identifiée |
| `Core/Services/MusicBrainzService` | MusicBrainz (sans clé) : enregistrement trouvé par ISRC ou par artiste et titre, première sortie et album d'origine, crédits (producteurs, voix, auteurs, compositeurs). Une requête par seconde au plus (une seule porte d'entrée, User-Agent nommé), cache disque `musicbrainz\` (absences retentées après 14 jours) |
| `SuggestionService.RelatedAsync` | Artistes similaires de ListenBrainz (données d'écoute ouvertes) pour les suggestions, puis les artistes liés de Deezer quand ListenBrainz n'a rien |
| `Core/Security/AppLinks` | Convertit un lien web en lien d'application quand elle est installée : Spotify (`spotify:`), Deezer (`deezer://`), Apple Music (`music://`) |
| `Shell.OpenPlatform`, `Shell.OpenInCider` | Quand le réglage « Ouvrir les plateformes dans leurs applications » est actif, les liens Apple Music s'ouvrent dans l'app d'Apple (paquet du Store), jamais dans un autre programme qui réclame `music://`. Cider (détecté dans Program Files) a son propre bouton : Shazim le lance et copie « Artiste Titre » pour sa recherche |
| `Services/MusicDownloadService` | Morceaux enregistrés en fichiers étiquetés (pochette, artiste, album) dans `Documents\Shazim` ; option pour enregistrer chaque nouveau Shazam |
| `AppPaths.IsPortable` | Mode portable (3.1.1) : un fichier `portable.txt` à côté de `Shazim.exe` garde tout dans ce dossier (`Data\` pour réglages, bibliothèque et cache, `Music\` pour les morceaux enregistrés). `SHAZIM_DATA_DIR` reste prioritaire |
| `UpdateService` (portable) | Pas d'installateur : une fois Shazim fermé, le nouvel exe vérifié (SHA-256) remplace l'ancien dans son dossier et redémarre ; les données à côté ne sont pas touchées |
| `release.ps1` (portable) | Construit aussi `Shazim-<version>-portable-x64.zip` (avec `portable.txt`) et l'ajoute à `SHA256SUMS.txt` |
| `Shell.DonateUrl`, `Shell.ShareApp` | Boutons Soutenir et Partager (3.1.2), dans la barre latérale et dans *À propos* : Soutenir ouvre Buy Me a Coffee ; Partager copie un court message avec le lien du dépôt (le bouton affiche « Copié ! » 2 s), ou ouvre la page si le presse-papiers est occupé. Masqués quand la fenêtre est trop basse |

## Version 3.3 (en préparation)

| Élément | Rôle |
|---|---|
| `Core/Lyrics/LyricsOffsets` | Décalage « − / + » des paroles mémorisé par chanson (artiste principal + titre nettoyé), `lyrics-offsets.json` ; utilisé par la fiche, le grand lecteur, le widget et les paroles sur le bureau |
| `LyricsSettings.Size/Align`, `WidgetSettings.LyricLines`, `Infrastructure/LyricsLook` | Taille et alignement des paroles partout, 1 à 3 lignes dans le mini-lecteur |
| `LyricsService.TryAnotherSourceAsync` | « Mauvaises paroles ? » : LRCLIB, NetEase puis lyrics.ovh à tour de rôle ; le choix est gardé par morceau (entrée de cache `choice|<id>`, lue avant l'ordre habituel) |
| `Core/Lyrics/LyricsTranslator` | Traduction (langue de l'appli) et romanisation sous chaque ligne via le point d'accès web gratuit de Google Traduction ; désactivé par défaut car il reçoit le texte des paroles ; cache `lyrics\translations\` |
| `Core/Player/SleepTimer`, `Services/SleepTimerService` | Minuteur de sommeil (bouton lune de la barre) : fondu sur les 10 dernières secondes puis pause, ou arrêt à la fin du morceau (`PlayerService.StopAfterCurrent` coupe aussi le fondu enchaîné) |
| `Core/Player/PlayerSession` | Reprise au redémarrage : morceau, position et file d'attente dans `player-session.json` (enregistré à chaque morceau et à la fermeture, 30 jours max, jamais pour une radio) ; Lecture reprend à la bonne seconde |
| `Core/Audio/GraphicEq` | Égaliseur « Personnalisé » à dix bandes (32 Hz–16 kHz, ±12 dB) appliqué par le moteur audio (fichiers et morceaux lus via yt-dlp, pas les vidéos) |
| `Core/Library/ShazamMix` | Playlists « Depuis mes Shazams » : ce soir (depuis 18 h), aujourd'hui, 7 ou 30 jours, dans l'ordre de découverte |
| `DesktopLyricsWindow`, `Services/DesktopLyricsService` | Paroles sur le bureau : fenêtre transparente toujours au premier plan, traversée par les clics, ligne en cours + suivante, depuis le lecteur ou le dernier Shazam |
| `Detection.SourceApp`, `SourceApps` | Appli qui jouait le son enregistrée avec chaque Shazam (colonne SQLite `SourceApp`, anciens libellés « Appli · Sortie » relus) ; filtre par appli dans la Bibliothèque, classement dans les Statistiques. `FindPlayingApp` gère enfin la sortie « par défaut » |
| `Core/Lyrics/LyricsFinder` | Recherche « par les paroles » dans Rechercher : NetEase (recherche de paroles) et LRCLIB (`q`), fusionnés et dédoublonnés ; lancée à Entrée seulement |
| `Core/Services/YearRecap`, `Views/YearRecapWindow` | Récap annuel depuis les Statistiques : Shazams, heures, top morceaux, artistes, applis, mois et jour les plus actifs |
| `Services/LyricsClock`, `KaraokeWindow` | Horloge des paroles partagée (lecteur ou dernier Shazam) ; karaoké plein écran depuis le grand lecteur (Échap, Espace, ← →) |
| `Core/Social/DiscordPresence`, `Services/DiscordStatusService` | Statut Discord « Écoute … » via le pipe local `discord-ipc-N` ; option désactivée par défaut ; l'Application ID est public, aucun secret |
| `Core/Video/YouTubePlaylistLink` | « Ouvrir sur YouTube » dans Playlists : vidéo de chaque morceau (même recherche que le lecteur, cache), puis lien `watch_videos` sans compte, 50 vidéos par lien |
| `Core/Catalog/DeezerCatalogService` | Catalogue public de Deezer (sans clé ni compte) : artiste par nom (accents et casse ignorés), titres populaires, albums et singles (un par titre, du plus récent au plus ancien), morceaux d'un album, artistes proches. Seuls des noms d'artistes et des identifiants Deezer sont envoyés ; réponses gardées une heure en mémoire |
| `Views/ArtistView` | Page artiste : photo, titres populaires, discographie (un clic lit l'album), artistes proches (ouverts dans la même page, Retour revient en arrière), nombre de Shazams de l'artiste. Ouverte depuis le nom de l'artiste sur la fiche d'un morceau et dans la barre du lecteur |
| `Core/Catalog/NewReleasesService` | Nouveautés des artistes : une fois par jour, les dernières sorties (45 jours) des 25 artistes les plus shazimés ou aimés, via `DeezerCatalogService`. Réponse et sorties déjà annoncées gardées dans `releases.json` : chaque sortie n'est annoncée qu'une fois |
| `SearchView` (onglets) | Recherche vide : onglets « Pour vous » et « Nouveautés » (pastille = sorties de la semaine) ; un clic sur une sortie la lit, sur l'artiste ouvre sa page |
| `App.WatchNewReleasesAsync` | 90 s après le démarrage puis toutes les 6 h : notification Windows pour les sorties de la semaine jamais annoncées (réglage *Nouveautés de vos artistes*) ; un clic ouvre l'onglet |
| `Core/Catalog/ChartsService` | Classements : les 100 morceaux les plus écoutés d'un pays, flux publics d'Apple (`rss.marketingtools.apple.com`, sans clé ; seul le code pays est envoyé), gardés 3 h en mémoire. Identifiants `itunes:` comme la recherche, pour qu'un « J'aime » retrouve le même morceau |
| `SearchView` (onglet Top) | Onglet « Top » entre « Pour vous » et « Nouveautés », avec le choix du pays (mémorisé dans `Player.ChartCountry`) |
| `Core/Catalog/ConcertService` | Concerts à venir via l'API Discovery de Ticketmaster, avec la clé gratuite de l'utilisateur (`Concerts.TicketmasterKey`, comme la clé YouTube). Seuls des noms d'artistes et un code pays sont envoyés ; la ville est comparée sur le PC (accents, casse, « Saint »/« St » ignorés). Les hommages et festivals qui citent seulement le nom sont écartés ; réponses gardées 6 h en mémoire, une requête toutes les 250 ms au plus |
| `SearchView` (onglet Concerts), `ArtistView` (Concerts) | Onglet « Concerts » : concerts des 15 artistes les plus shazimés dans la ville ou le pays choisis ; page artiste : ses 8 prochains concerts, ceux proches de l'utilisateur signalés. Sans clé, un lien mène à la section *Concerts* des réglages (ville, pays, clé et mode d'emploi) |
| `Core/Recognition/PendingShazamService`, `ISignatureRecognizer` | Shazams hors ligne : quand le service est injoignable, `IdentificationService` garde l'empreinte du plus long extrait entendu (jamais le son) dans `pending.json` (50 au plus, 30 jours, une par minute pour Auto Shazim). `App.RetryOfflineShazamsAsync` les renvoie au retour du réseau (événement Windows, puis toutes les 2 min) ; les morceaux trouvés entrent dans la bibliothèque à l'heure où ils ont été entendus, avec une notification |
| `Core/Library/PinService`, `Playlist.Pinned` | Épingles : bouton punaise sur chaque ligne de la Bibliothèque (`pins.json`, 30 au plus, dernière épinglée en haut, quel que soit le tri ou le filtre) et sur chaque playlist (en tête de la liste, avant l'ordre « dernière modifiée ») |
| `Core/Social/ShareCardText`, `Infrastructure/ShareCard` | « Partager en image » sur la fiche : image 1080×1350 dessinée sur le PC (pochette floutée, titre, artiste, ligne chantée ou la plus répétée), copiée et enregistrée dans Images\Shazim ; rien n'est envoyé |
| `SuggestionService.Plan/IsBlocked`, `Player.Discovery/BlockedArtists` | « Pour vous » : curseur Familier ↔ Découverte (titres par artiste connu, par artiste proche, nombre d'artistes proches) et artistes masqués par clic droit « Ne plus suggérer » |
| `ShazamMix.ForMoment` | Playlist « Pour ce moment de la journée » : morceaux les plus shazimés à ±2 h de l'heure actuelle, même type de jour (semaine/week-end), 6 derniers mois |
| `Services/TaskbarService`, `Core/Services/LaunchCommand` | Barre des tâches : Précédent / Lecture / Suivant dans la miniature, liste de raccourcis (Shazimer maintenant, Auto Shazim, pages). Un second lancement transmet sa commande par `launch-command.txt` (validée, 30 s max) |
| `Core/Player/DjTransition`, `Player.DjTransitions` | Transitions DJ : si les deux tempos (Deezer, cherchés au préchargement) sont proches ou doubles, le fondu dure un nombre entier de mesures du morceau sortant (1 à 12 s) |

## Prochaine version

| Élément | Rôle |
|---|---|
| `Services/WebAudioStream` | Morceau du web lu par morceaux de 256 Ko, gardé en mémoire : le saut en avant demande d'abord la partie voulue. Un refus (403) arrête tout de suite : le lecteur vidéo officiel garde le morceau |
| `Services/PreciseReader` | Décodeur Windows qui atterrit exactement à la seconde demandée (les fichiers de YouTube n'ont un repère que toutes les 5 à 10 s) |
| `LocalAudioEngine.Voice` | Décodage dans son propre fil avec 8 s d'avance : ni l'interface ni la sortie audio n'attendent le réseau |
| `PlayerService` (pont) | Clic : la vidéo part tout de suite, puis le moteur audio prend la suite au même endroit quand il a le morceau complet |
| `YtDlpService.StandBy` | Un yt-dlp déjà démarré attend l'adresse (2 s de gagnées) ; `WarmOnHover` prépare le morceau survolé |
| `Views/MapView` + `Map/` | Carte du monde des radios : MapLibre GL JS dans une WebView2, tuiles OpenFreeMap (OpenStreetMap). La page est dans l'exécutable ; seules les tuiles viennent du réseau. Fenêtre native : masquée quand quelque chose passe par-dessus (`RadioView.CoverMap`) |
| `Core/Podcasts` | Annuaire et classements d'Apple (sans clé) ; quand Apple ne donne pas le flux (Radio France), les annuaires ouverts fyyd puis gpodder ; flux RSS lus épisode par épisode, OPML. Abonnements, places et téléchargements dans `podcasts.json` et `podcasts\` |
| `Services/PodcastPlayer` | Lecteur de Windows (`MediaPlayer`) : des heures d'audio sans tout garder en mémoire, vitesse sans changer la voix |
| `Views/ExpandedPlayerView.Episode` | Grand lecteur d'un épisode : image entière, résumé sans les lignes de liens (`EpisodeText`), titre |
| `Phone/` (Kelzik, Android) | Hors de `Shazim.slnx` (il faut le module Android de .NET). Compile `Core` et `Data` tels quels ; `Api.cs` répond à la page `www/` ; `Android/` ajoute micro, lecture écran éteint et fichiers. `Dev/` sert la même page sur le PC (http://localhost:8787) ; `phone.ps1` construit l'APK signé |
| `Phone/Playback`, `Phone/Downloads` | File d'attente native (musique libre, téléchargements, fichiers du téléphone) qui continue écran éteint, minuterie avec fondu, MP3 gardés dans `Android/media/io.github.painfullfeet.kelzik` |
| `Phone/Android/Widgets` | Quatre widgets : lecteur, trouver la musique, reprendre un podcast, mes radios. Les boutons parlent à `PlaybackService` sans ouvrir l'application |
| `Core/Video/YouTubeMusicSearch` | Version audio d'un morceau et clip, séparés, avec leur durée. Service non officiel qui peut refuser : une recherche par morceau, clips à la demande, une pause de 2, 10 puis 60 minutes après un refus, puis les autres sources |
| `Core/Catalog/MusicSearch`, `SimilarSongs` | Recherche artistes et morceaux (Apple et Deezer, YouTube Music si presque rien) ; suite « dans le même style » avec des artistes proches, dont les moins connus |
| `Core/Catalog/FreeMusicService` | Musique que ses auteurs laissent écouter en entier : Audius et les netlabels d'Internet Archive ; téléchargement seulement quand c'est permis |
| `Core/Player/Commute` | Mode Trajet : les morceaux dont le total approche le plus de la durée, sans la dépasser |
