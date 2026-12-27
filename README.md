<div align="center">

<img src="docs/icon.png" alt="Shazim logo" width="96">

# Shazim Song

**Identify any song playing on your PC, in one click.**

Free and open-source music recognition for Windows 10 and 11.<br>
No account, no ads, no API key.

[![Version](https://img.shields.io/github/v/release/painfullfeet/Shazim?style=for-the-badge&label=Version&color=ff4d6d)](https://github.com/painfullfeet/Shazim/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/painfullfeet/Shazim/total?style=for-the-badge&label=Downloads&color=2b2540)](https://github.com/painfullfeet/Shazim/releases)
[![This version](https://img.shields.io/github/downloads/painfullfeet/Shazim/latest/total?style=for-the-badge&label=This%20version&color=2b2540)](https://github.com/painfullfeet/Shazim/releases/latest)
[![Stars](https://img.shields.io/github/stars/painfullfeet/Shazim?style=for-the-badge&label=Stars&color=2b2540)](https://github.com/painfullfeet/Shazim/stargazers)<br>
[![Build](https://img.shields.io/github/actions/workflow/status/painfullfeet/Shazim/build.yml?branch=main&label=Build)](https://github.com/painfullfeet/Shazim/actions/workflows/build.yml)
[![Released](https://img.shields.io/github/release-date/painfullfeet/Shazim?label=Released&color=ff4d6d)](https://github.com/painfullfeet/Shazim/releases/latest)
![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
[![License GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-blue)](LICENSE)

[Download for Windows](https://github.com/painfullfeet/Shazim/releases/latest) · [All releases](https://github.com/painfullfeet/Shazim/releases)

**English** · [Français](README.fr.md) · [Español](README.es.md) · [Deutsch](README.de.md)

</div>

<br>

<p align="center">
  <img src="docs/demo.gif" alt="Shazim demo: a song is found, played in full, then suggestions in Search" width="760">
</p>

## What it does

On a phone you open Shazam. On a PC the music plays in your headphones and your phone cannot hear it.
Shazim listens to your computer's sound directly, with no microphone and no cable, and gives you the title in seconds.
It can also use your microphone for the music in the room, or both sources at once.

- **Recognition**: PC sound, microphone or both. A first answer after 4 seconds of listening.
- **Auto Shazim**: listens in the background, saves every new song and tells you which app was playing it.
- **Full songs**: play any song in full with its video, crossfade, gapless and a queue. Your own files (FLAC, MP3) play first.
- **Library**: search, favourites, playlists, listening stats, CSV or JSON export.
- **Synced lyrics**: karaoke-style lyrics that follow the song.
- **Radio**: more than 50,000 internet stations; with Auto Shazim, every song they play lands in your library.
- **Podcasts**: search, charts by genre, follow, resume where you stopped, speed, listen offline, OPML import and export.
- **Always there**: compact always-on-top widget, pop-up when a song is found, global shortcuts.
- **Your style**: 5 themes (ASCII included), 5 accent colours or your own, 4 languages (English, French, Spanish, German).
- **Built-in updates**: checked once a day, verified (signature and SHA-256) before they install.

## Screenshots

<p align="center">
  <img src="docs/screenshots/home-en.png" alt="Listen screen" width="49%">
  <img src="docs/screenshots/track.png" alt="Track page" width="49%">
</p>
<p align="center">
  <img src="docs/screenshots/library-en.png" alt="Library" width="49%">
  <img src="docs/screenshots/lyrics.png" alt="Synced lyrics" width="49%">
</p>

## Installation

1. Download `Shazim-Setup-x.y.z.exe` from the [latest release](https://github.com/painfullfeet/Shazim/releases/latest) (about 230 MB, .NET included).
2. Run it, pick your options and click **Install**. No admin rights needed.
3. Shazim installs for your Windows account only, in `%LOCALAPPDATA%\Programs\Shazim`.

If Windows shows "Windows protected your PC", click **More info** then **Run anyway**. This happens with free software that has no paid code-signing certificate. You can check the file against the SHA-256 checksum published with each release: `Get-FileHash .\Shazim-Setup-x.y.z.exe`.

**Update**: Shazim tells you when a new version is out and installs it in one click. Your library and settings are kept.<br>
**Uninstall**: Windows Settings, Apps, Installed apps, Shazim, Uninstall. You choose whether to keep your library.

**Android**: Shazim's phone app is called Kelzik (Android 8 or later, test version). Download `Kelzik-x.y.z.apk` from [its releases](https://github.com/painfullfeet/Shazim/releases?q=Kelzik), open it on the phone and allow the installation. A newer version installs over the old one and keeps your data.

## How to use

1. Play some music: a video, a game, a stream, Spotify.
2. Click the big button on the *Listen* screen, or press `Space`.
3. The song page opens a few seconds later and the song is saved to your library.

| Shortcut | Action |
|---|---|
| `Ctrl+Shift+S` | Identify a song, from anywhere in Windows |
| `Ctrl+Shift+A` | Turn Auto Shazim on or off, from anywhere in Windows |
| `Ctrl+1` to `Ctrl+8` | Search, Listen, Library, Playlists, Radio, Podcasts, Statistics, Settings |
| `Ctrl+B` | Collapse or expand the sidebar |
| `F11` | Full screen |

## Privacy

- Audio stays in memory for 12 seconds at most and is never written to disk.
- Without a connection, only the spectral fingerprint is kept on the PC (50 at most, for 30 days at most) to be sent when Internet is back.
- Only a spectral fingerprint computed on your PC is sent for recognition, never the sound itself.
- No account, no ads, no usage statistics, no geolocation.
- Your data stays on your PC, in `%LOCALAPPDATA%\Shazim`.
- Lyrics ([LRCLIB](https://lrclib.net)) only receive the artist, title, album and length; video lookup only the artist and title; Search only the words you type. Lyrics and the update check can be turned off in Settings.
- The radio map comes from [OpenFreeMap](https://openfreemap.org), which sees your IP address and the area you look at.
- Podcasts: Apple receives the words you search and the country of the charts; each podcast's host sees your IP address, as in any podcast app.
- yt-dlp is downloaded on first use and can be turned off (Settings, Playback). It is not allowed by YouTube's terms. When on, audio plays inside Shazim and upcoming songs are downloaded ahead into the data folder, with a size limit and a clear button.
- [Code signing policy](CODE_SIGNING_POLICY.md): who builds and signs Shazim, and every online service it contacts.
- Details in [SECURITY.md](SECURITY.md).

## FAQ

<details>
<summary>"No sound detected"</summary>

Make sure the music is playing and not muted. In **Settings**, pick the right audio output (your headset if you use one) and click **Test**.
</details>

<details>
<summary>"Song not found"</summary>

Try again during a more distinctive part, like the chorus. Very rare remixes, brand-new releases and spoken parts are sometimes unknown.
</details>

<details>
<summary>Does it work offline?</summary>

No, recognition needs the Internet. Your library stays available offline.
</details>

<details>
<summary>Where is my data? How do I erase everything?</summary>

In `%LOCALAPPDATA%\Shazim` (**Open the data folder** button in Settings). When uninstalling, tick the option to also delete your library and settings.
</details>

<details>
<summary>Is there a Mac or Linux version?</summary>

No, Shazim is for Windows 10 and 11 (64-bit). On Linux, [SongRec](https://github.com/marin-m/SongRec), which the recognition is based on, is a great alternative.
</details>

## Build from source

Requires Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/painfullfeet/Shazim.git
cd Shazim
./run.ps1          # build and run
./test.ps1         # unit tests
./release.ps1      # makes dist\Shazim-Setup-<version>.exe
```

The code architecture is described in [ARCHITECTURE.md](ARCHITECTURE.md) (French). Bug reports and contributions are welcome in the [Issues](https://github.com/painfullfeet/Shazim/issues).

<a id="licences"></a>

## Credits and licences

Made by **Painfullfeet**, with the help of [Claude](https://claude.ai), Anthropic's AI assistant.

| Part | Source | Licence |
|---|---|---|
| Audio signature algorithm | C# port of [SongRec](https://github.com/marin-m/SongRec) | GPL-3.0 |
| Audio capture and playback | [NAudio](https://github.com/naudio/NAudio) | MIT |
| Audio streams (optional) | [yt-dlp](https://github.com/yt-dlp/yt-dlp) | Unlicense |
| Music file tags | [TagLib#](https://github.com/mono/taglib-sharp) | LGPL-2.1 |
| Database | [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | MIT |
| Font | [Outfit](https://github.com/Outfitio/Outfit-Fonts) | [SIL OFL 1.1](assets/licenses/Outfit-OFL.txt) |
| Icons | [Phosphor Icons](https://phosphoricons.com) | [MIT](assets/licenses/Phosphor-MIT.txt) |
| Platform logos | [Simple Icons](https://simpleicons.org) | CC0 1.0 |
| Synced lyrics | [LRCLIB](https://lrclib.net) | |
| Official videos | [TheAudioDB](https://www.theaudiodb.com) | |
| Free music (phone) | [Audius](https://audius.co), [Internet Archive](https://archive.org/details/netlabels) | songs under their makers' terms |
| Podcast search and charts | Apple Podcasts, then each podcast's RSS feed | |
| Radio stations | [Radio Browser](https://www.radio-browser.info) | |
| Radio map | [OpenStreetMap](https://www.openstreetmap.org/copyright) data, tiles by [OpenFreeMap](https://openfreemap.org) / [OpenMapTiles](https://www.openmaptiles.org), drawn by [MapLibre GL JS](https://maplibre.org) | ODbL, [BSD-3](assets/licenses/MapLibre-BSD.txt) |
| Credits and suggestions | [MusicBrainz](https://musicbrainz.org), [ListenBrainz](https://listenbrainz.org), [Deezer API](https://developers.deezer.com) | |
| Full songs | [YouTube IFrame Player](https://developers.google.com/youtube/iframe_api_reference) in [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) | YouTube Terms of Service |
| Design inspiration | [ui-ux-pro-max-skill](https://github.com/nextlevelbuilder/ui-ux-pro-max-skill) | |
| Search | [iTunes Search API](https://performance-partners.apple.com/search-api) | |
| Metadata and previews | Shazam recognition service | |

Shazim is free software released under the [GNU GPL v3](LICENSE).

Shazim is an independent personal project. It is not affiliated with, endorsed by or supported by Shazam or Apple Inc. "Shazam" is a trademark of Apple Inc. Shazim uses an undocumented recognition service that may change or stop working at any time. Artwork, titles and previews belong to their respective owners.

<br>

<p align="center">
  <sub>Made by Painfullfeet. If Shazim helps you, you can <a href="https://buymeacoffee.com/painfullfeet">buy me a coffee</a>.</sub>
</p>
