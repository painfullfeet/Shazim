<div align="center">

<img src="docs/banner.png" alt="Shazim — music recognition for Windows" width="100%">

# Shazim

**Recognise the music playing on your PC or around you, in one click.**<br>
A free, open-source Windows app to identify any song: YouTube video, Twitch stream, game, Discord, movie, radio… or the music in the room through your microphone.

[![Download](https://img.shields.io/github/v/release/painfullfeet/Shazim?label=Download&style=for-the-badge&color=ff4d6d&logo=windows)](https://github.com/painfullfeet/Shazim/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/painfullfeet/Shazim/total?style=for-the-badge&color=2b2540)](https://github.com/painfullfeet/Shazim/releases)

![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)
![.NET 10](https://img.shields.io/badge/.NET 10-512BD4?logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/UI-WPF-5c2d91)
[![License GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)
![Languages](https://img.shields.io/badge/languages-FR%20%7C%20EN%20%7C%20ES%20%7C%20DE-ff4d6d)

**English** · [Français](README.fr.md) · [Español](README.es.md) · [Deutsch](README.de.md)

</div>

---

<p align="center">
  <img src="docs/demo.gif" alt="Shazim demo: a song is found, played in full, then suggestions in Search" width="760">
</p>

<p align="center">
  <img src="docs/screenshots/home-en.png" alt="Shazim listen screen with the big button reacting to the music" width="49%">
  <img src="docs/screenshots/library-en.png" alt="Library of shazimed tracks" width="49%">
</p>

## Contents

- [Why Shazim?](#why-shazim)
- [Features](#features)
- [Installation](#installation)
- [User guide](#user-guide)
- [Keyboard shortcuts](#keyboard-shortcuts)
- [Privacy](#privacy)
- [FAQ](#faq)
- [Build from source](#build-from-source)
- [Credits and licences](#credits-and-licences)

## Why Shazim?

On a phone you just open Shazam. On a PC it is harder: the music plays in your headphones and your phone cannot hear it.
**Shazim listens to your computer's sound directly** (no microphone, no cable) and gives you the title in seconds.
It can also use your microphone to recognise the music in the room, or both at the same time.

- ✅ Free, no ads, no account, no API key
- ✅ One-click install, **no admin rights needed**
- ✅ Audio never leaves your PC: only a fingerprint is sent
- ✅ Dark animated interface, 5 colours, 4 languages

## Features

| | |
|---|---|
| 🎧 **PC sound, microphone or both** | Captures what you hear (WASAPI loopback), the microphone (headset included) or both in parallel: the first source that recognises the track wins. |
| ⚡ **Fast** | Searching starts after 4 s of listening and goes on (8 s, 12 s) until something is found. |
| 💿 **Full track page** | Artwork, album, year, genre, label, 30 s preview, where to listen (Spotify, Apple Music, Deezer, YouTube Music), how many times you shazimed it and history. |
| 📚 **Library** | All your tracks, search, favourites, sorting, previews right in the list, CSV or JSON export. |
| 🔁 **Auto Shazim** | Listens non-stop in the background and saves every new track (great for a playlist, a live set or a mix). |
| 🌊 **Living button** | The listen button reacts to the music, with 5 effects: Aura, Pulse, Waves, Particles and Neon. |
| 💻 **ASCII theme** | A terminal look: ASCII logo and a character background that beats with the music. |
| 🎤 **Synced lyrics** | Karaoke-style lyrics that follow the song, with smooth animations, on the track page and in the widget. |
| ▶️ **Full songs** *(new in 3.0)* | Play any track in full, with its video, through the official YouTube player. Nothing to set up: Shazim finds the video itself. Crossfade, gapless, autoplay (∞), speed control, mouse wheel on every slider. |
| 🔎 **Search** *(new in 3.0)* | Find any song (iTunes catalogue), play it in full and ❤ it to add it to your library. |
| 🎬 **Player bar** *(new in 3.0)* | At the bottom of every page: video, play/pause, next, shuffle, repeat, queue, volume, and a big view with the synced lyrics beside the video. |
| 🎧 **Audio engine** *(new in 3.0)* | Your own files (FLAC, MP3…) play first; otherwise the song's audio is streamed with [yt-dlp](https://github.com/yt-dlp/yt-dlp) (optional, downloaded once and checked), with listening modes, output device, levelled volume and a real crossfade. SoundCloud as a backup (tracks without DRM). |
| ⚡ **Instant playback** *(new in 3.0)* | Your recent Shazams are downloaded ahead, and the next song once half of the current one has played. Size limit and clear button in the settings. |
| ✨ **Found!** *(new in 3.0)* | When a song is found, the logo glides to the right and the song appears on the left: artwork, title, play in full, see more. |
| 📃 **Playlists** *(new in 3.0)* | Create your own playlists and add songs from Search, a song's page or the player. |
| 📊 **Listening stats** *(new in 3.0)* | Listening time, most played songs and artists, where the sound comes from. Search suggests songs from what you listened to lately. |
| 📻 **Radio** *(new in 3.1)* | 50,000+ internet radios ([Radio Browser](https://www.radio-browser.info)): popular in your country, styles, search, favourites. With Auto Shazim on, every song on the radio lands in your library. Song pages get credits and the original release from [MusicBrainz](https://musicbrainz.org); suggestions use [ListenBrainz](https://listenbrainz.org) listening data. |
| 💜 **Donate and Share** *(new in 3.1.2)* | Two buttons in the sidebar and in *About*: **Donate** opens [Buy Me a Coffee](https://buymeacoffee.com/painfullfeet) to support Shazim, **Share** copies a short message with the link to Shazim, ready to paste to a friend. |
| 🔎 **Where it came from** | Auto Shazim tells you which app was playing the song (Spotify, Chrome, Discord…). |
| 🥚 **A hidden surprise** | Click the logo in *About* a few times… |
| 🎨 **Themes and colours** | 4 themes (*Night*, *Midnight* pure black for OLED, *Light*, *Follow Windows*), 5 accent colours or your own (hue + hex code). |
| 🎤 **Synced lyrics** | Karaoke-style on the track page: the line being sung lights up and scrolls by itself, with a ± nudge if needed. Source: [LRCLIB](https://lrclib.net). |
| 🪟 **Compact widget** | Small always-on-top card: artwork, title, artist, Auto Shazim, Shazim button and the current lyrics line. Movable, adjustable transparency. |
| 📊 **Statistics** | Tracks and shazims, last 30 days chart, track of the month, most shazimed, very first track, top artists and genres, PC / mic / Auto. |
| 🔔 **Shazim pop-up** | When Auto Shazim finds a track, a small card shows above the taskbar (❤ and Open) without stealing the focus. Or a Windows notification, with or without sound. |
| ⬆️ **Built-in updates** | Shazim checks GitHub once a day, downloads the new version, verifies its SHA-256 and installs it by itself. |
| 🧭 **Always there** | Notification-area icon, global shortcuts, start with Windows, faster start-up. |
| 🌍 **4 languages** | Français, English, Español, Deutsch — switch instantly, no restart. |

<p align="center">
  <img src="docs/screenshots/track.png" alt="Track page: artwork, platforms, details and history" width="80%">
</p>

### New in version 2.1

<p align="center">
  <img src="docs/screenshots/lyrics.png" alt="Synced lyrics on a track page" width="49%">
  <img src="docs/screenshots/stats.png" alt="Statistics page" width="49%">
</p>
<p align="center">
  <img src="docs/screenshots/theme-light.png" alt="Light theme" width="49%">
  <img src="docs/screenshots/widget.png" alt="Compact widget with the lyrics line" width="24%">
  <img src="docs/screenshots/toast.png" alt="Shazim pop-up when a track is found" width="24%">
</p>

## Installation

### 1. Download

Open the **[Releases](https://github.com/painfullfeet/Shazim/releases/latest)** page and download `Shazim-Setup-x.y.z.exe` (about 230 MB, nothing else to install: .NET is included).

### 2. Run the installer

Double-click the downloaded file, pick your options and click **Install**.

<p align="center">
  <img src="docs/screenshots/installer.png" alt="Shazim installer" width="36%">
  &nbsp;&nbsp;
  <img src="docs/screenshots/installer-done.png" alt="Installation complete" width="36%">
</p>

> [!NOTE]
> **Windows says "Windows protected your PC"?** That is normal for free software without a paid code-signing certificate.
> Click **More info** then **Run anyway**. The source code is fully public here, and you can check the file against the SHA-256 checksum published with the release.

Shazim installs **for your Windows account only**, in `%LOCALAPPDATA%\Programs\Shazim`, with a Start menu shortcut (and a desktop one if you want).

### Update

Shazim tells you when a new version is out (**Settings → About → Check for updates**): one click on **Update** downloads it, verifies its SHA-256 and installs it. You can also download the new version and run it: it replaces the old one. **Your library and settings are kept.**

### Uninstall

**Windows Settings → Apps → Installed apps → Shazim → Uninstall.** You can keep or delete your library.

## User guide

### Identify a track

1. Play the music (video, game, stream, Spotify…).
2. In Shazim, tap the **big button** on the *Listen* screen (or press `Space`).
3. A few seconds later the track page opens. The track is added to your library automatically.

Even when Shazim is minimised, press **`Ctrl+Shift+S`** from any app.

### Choose what Shazim listens to

Under the button, or in **Settings → What Shazim listens to**:

- **PC sound**: everything coming out of your speakers or headphones. No microphone needed.
- **Microphone**: music in the room (speaker, party, shop…). A headset microphone works too.
- **Both**: both sources are analysed at the same time.

The **Test** button in the settings checks that the chosen source receives sound.

### The library

- Click a track to open its page: preview, platforms, details, listening history.
- ▶ plays the preview right in the list; the 🔊 icon sets its volume.
- ❤ adds to favourites; the **Favourites** filter shows only them.
- The export button saves your library as **CSV** (Excel) or **JSON**.

### Auto Shazim

Turn on the **Auto Shazim** switch in the sidebar: Shazim listens in a loop and saves every new track, even with the window closed. Duplicates are ignored for an adjustable time (15 min by default). Shortcut: **`Ctrl+Shift+A`**.

### Useful settings

- **Language**: Français, English, Español, Deutsch.
- **Button effect**: *Aura* (waves following the music), *Pulse* (the logo beats in time) or *None*.
- **Colour**: red, blue, purple, green or orange.
- **Startup**: start with Windows, stay in the notification area, close the window without quitting.
- Customisable **global shortcuts** and **notifications**.

## Keyboard shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+Shift+S` | Shazim (anywhere in Windows) |
| `Ctrl+Shift+A` | Turn Auto Shazim on / off (anywhere in Windows) |
| `Space` | Shazim / play the selected preview |
| `Ctrl+1` … `Ctrl+7` | Search · Listen · Library · Playlists · Radio · Statistics · Settings |
| `Ctrl+B` | Collapse / expand the sidebar |
| `F11` | Full screen |
| `Enter` | Open the selected track |
| `Esc` | Close the track page / go back |

## Privacy

- Audio is kept **in memory** while listening (12 s at most), then erased: **nothing is written to disk**.
- Only a **spectral fingerprint** computed on your PC is sent to the recognition service, never the sound itself.
- No account, no ads, no usage statistics.
- **No geolocation**: the recognition service requires a position; Shazim always sends the same fixed, generic one (centre of France), never yours.
- **Signed updates**: an update is installed only if its signature (key kept off GitHub) and SHA-256 are valid. See [SECURITY.md](SECURITY.md).
- **Filtered links**: only web and Spotify/Deezer links received from online services can be opened.
- Your data stays on your PC, in `%LOCALAPPDATA%\Shazim`: library (`shazim.db`), settings, cached artwork, log.
- Lyrics are requested from [LRCLIB](https://lrclib.net) with only the artist, title, album and length of the track, then cached. The update check asks GitHub without sending anything personal. Both can be turned off in the settings.
- Full songs: Shazim asks Shazam's public video service (or YouTube, with your own optional key) for the video, sending only the artist and title, and remembers the answer. With yt-dlp on (Settings › Playback, optional; not allowed by YouTube's terms), the audio is played in Shazim, and your recent Shazams and the next song are downloaded ahead into the data folder (size limit, clear button). Off: YouTube's official embedded player, nothing is downloaded. The Search page sends Apple's iTunes catalogue only the words you type.

## FAQ

<details>
<summary><b>"No sound detected": what now?</b></summary>

Make sure the music is really playing and not muted. In **Settings**, pick the right **audio output** (your headset if you use one) and click **Test**.
</details>

<details>
<summary><b>"Track not found"</b></summary>

Try again during a more distinctive part (chorus, melody). Very rare remixes, brand-new releases or spoken parts are sometimes unknown. The microphone works less well with a lot of background noise.
</details>

<details>
<summary><b>Do I need a Shazam account or an API key?</b></summary>

No. Shazim works without an account and without a key.
</details>

<details>
<summary><b>My antivirus or SmartScreen blocks the file</b></summary>

The file is not signed with a paid certificate, which sometimes triggers a warning. The code is public; you can check the SHA-256 checksum given in the release (`Get-FileHash .\Shazim-Setup-x.y.z.exe`) or build the app yourself.
</details>

<details>
<summary><b>Does it work offline?</b></summary>

No: recognition needs the Internet. Your library is still available offline.
</details>

<details>
<summary><b>Where is my data? How do I erase everything?</b></summary>

In `%LOCALAPPDATA%\Shazim` (**Open the data folder** button in the settings). When uninstalling, tick "Also delete my library and settings".
</details>

<details>
<summary><b>Is Shazim available on Mac or Linux?</b></summary>

No, Shazim is a Windows app (10 and 11, 64-bit). On Linux, [SongRec](https://github.com/marin-m/SongRec), which the recognition is based on, is an excellent alternative.
</details>

## Build from source

Requirements: Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/painfullfeet/Shazim.git
cd Shazim
./build.ps1        # build
./run.ps1          # build and run
./test.ps1         # unit tests
./release.ps1      # makes dist\Shazim-Setup-<version>.exe (a single file)
./install.ps1      # opens the installer it made
```

The code architecture is described in [ARCHITECTURE.md](ARCHITECTURE.md) (French). Contributions and bug reports are welcome in the [Issues](https://github.com/painfullfeet/Shazim/issues).

<a id="licences"></a>

## Credits and licences

Made by **Painfullfeet**, with the help of **[Claude](https://claude.ai)**, Anthropic's AI assistant.

| Part | Source | Licence |
|---|---|---|
| Audio signature algorithm | C# port of [SongRec](https://github.com/marin-m/SongRec) (marin-m) | GPL-3.0 |
| Audio capture and playback | [NAudio](https://github.com/naudio/NAudio) | MIT |
| Audio streams and downloads (optional, fetched on first use) | [yt-dlp](https://github.com/yt-dlp/yt-dlp) | Unlicense |
| Music file tags | [TagLib#](https://github.com/mono/taglib-sharp) | LGPL-2.1 |
| Database | [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | MIT |
| Font | [Outfit](https://github.com/Outfitio/Outfit-Fonts) | [SIL OFL 1.1](assets/licenses/Outfit-OFL.txt) |
| Icons | [Phosphor Icons](https://phosphoricons.com) | [MIT](assets/licenses/Phosphor-MIT.txt) |
| Platform logos | [Simple Icons](https://simpleicons.org) (trademarks of their owners) | CC0 1.0 |
| Release date, BPM, credits | [Deezer API](https://developers.deezer.com) | — |
| Design inspiration | [ui-ux-pro-max-skill](https://github.com/nextlevelbuilder/ui-ux-pro-max-skill) | — |
| Metadata and previews | Shazam recognition service | — |
| Synced lyrics | [LRCLIB](https://lrclib.net) (free and open database) | — |
| Full songs | [YouTube IFrame Player](https://developers.google.com/youtube/iframe_api_reference) and [YouTube Data API](https://developers.google.com/youtube/v3) (your own key), shown in [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) | YouTube Terms of Service |
| Search | [iTunes Search API](https://performance-partners.apple.com/search-api) (Apple, free, no key) | — |

Shazim is free software released under the **[GNU GPL v3](LICENSE)**.

> [!IMPORTANT]
> Shazim is an independent personal project. It is **not affiliated with, endorsed by or supported by Shazam or Apple Inc.**
> "Shazam" is a trademark of Apple Inc. Shazim uses an undocumented recognition service that may change or stop working at any time.
> Artwork, titles and previews belong to their respective owners.

---

<div align="center">
<sub>Keywords: music recognition for PC · identify a song on Windows · Shazam for PC · Shazam for Windows alternative · what song is this · audio fingerprinting · song identifier desktop app</sub>
<br><br>
<sub>Made with ❤ by Painfullfeet · If Shazim helps you, leave a ⭐ or <a href="https://buymeacoffee.com/painfullfeet">buy me a coffee</a>!</sub>
</div>
