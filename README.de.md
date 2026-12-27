<div align="center">

<img src="docs/icon.png" alt="Shazim-Logo" width="96">

# Shazim Song

**Erkenne jeden Song, der auf deinem PC läuft, mit einem Klick.**

Kostenlose Open-Source-Musikerkennung für Windows 10 und 11.<br>
Ohne Konto, ohne Werbung, ohne API-Schlüssel.

[![Version](https://img.shields.io/github/v/release/painfullfeet/Shazim?style=for-the-badge&label=Version&color=ff4d6d)](https://github.com/painfullfeet/Shazim/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/painfullfeet/Shazim/total?style=for-the-badge&label=Downloads&color=2b2540)](https://github.com/painfullfeet/Shazim/releases)
[![Diese Version](https://img.shields.io/github/downloads/painfullfeet/Shazim/latest/total?style=for-the-badge&label=Diese%20Version&color=2b2540)](https://github.com/painfullfeet/Shazim/releases/latest)
[![Sterne](https://img.shields.io/github/stars/painfullfeet/Shazim?style=for-the-badge&label=Sterne&color=2b2540)](https://github.com/painfullfeet/Shazim/stargazers)<br>
[![Build](https://img.shields.io/github/actions/workflow/status/painfullfeet/Shazim/build.yml?branch=main&label=Build)](https://github.com/painfullfeet/Shazim/actions/workflows/build.yml)
[![Veröffentlicht](https://img.shields.io/github/release-date/painfullfeet/Shazim?label=Ver%C3%B6ffentlicht&color=ff4d6d)](https://github.com/painfullfeet/Shazim/releases/latest)
![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
[![Lizenz GPL-3.0](https://img.shields.io/badge/Lizenz-GPL--3.0-blue)](LICENSE)

[Für Windows herunterladen](https://github.com/painfullfeet/Shazim/releases/latest) · [Alle Versionen](https://github.com/painfullfeet/Shazim/releases)

[English](README.md) · [Français](README.fr.md) · [Español](README.es.md) · **Deutsch**

</div>

<br>

<p align="center">
  <img src="docs/demo.gif" alt="Shazim-Demo: ein Titel wird gefunden, ganz abgespielt, dann Vorschläge in der Suche" width="760">
</p>

## Was Shazim kann

Am Handy öffnet man Shazam. Am PC läuft die Musik im Kopfhörer, und das Handy hört sie nicht.
Shazim hört direkt den Ton deines Computers, ohne Mikrofon und ohne Kabel, und nennt dir den Titel in Sekunden.
Es kann auch dein Mikrofon für die Musik im Raum nutzen, oder beide Quellen gleichzeitig.

- **Erkennung**: PC-Ton, Mikrofon oder beides. Eine erste Antwort nach 4 Sekunden Zuhören.
- **Auto Shazim**: hört im Hintergrund zu, speichert jeden neuen Titel und zeigt, welche App ihn abgespielt hat.
- **Ganze Titel**: jeden Song vollständig hören, mit Video, Überblenden, lückenloser Wiedergabe und Warteschlange. Deine eigenen Dateien (FLAC, MP3) haben Vorrang.
- **Bibliothek**: Suche, Favoriten, Playlists, Hör-Statistik, Export als CSV oder JSON.
- **Synchronisierte Songtexte**: im Karaoke-Stil, sie folgen dem Song.
- **Radio**: über 50 000 Internetradios; mit Auto Shazim landet jeder gespielte Titel in deiner Bibliothek.
- **Podcasts**: Suche, Charts nach Genre, Folgen, Weiterhören an der letzten Stelle, Tempo, Offline-Hören, OPML-Import und -Export.
- **Immer zur Hand**: kompaktes Widget im Vordergrund, Hinweis bei jedem gefundenen Titel, globale Tastenkürzel.
- **Nach deinem Geschmack**: 5 Designs (inklusive ASCII), 5 Akzentfarben oder deine eigene, 4 Sprachen (Deutsch, Englisch, Französisch, Spanisch).
- **Eingebaute Updates**: einmal am Tag geprüft und vor der Installation verifiziert (Signatur und SHA-256).

## Screenshots

<p align="center">
  <img src="docs/screenshots/home-en.png" alt="Hör-Bildschirm" width="49%">
  <img src="docs/screenshots/track.png" alt="Titelseite" width="49%">
</p>
<p align="center">
  <img src="docs/screenshots/library-en.png" alt="Bibliothek" width="49%">
  <img src="docs/screenshots/lyrics.png" alt="Synchronisierte Songtexte" width="49%">
</p>

## Installation

1. Lade `Shazim-Setup-x.y.z.exe` aus der [neuesten Version](https://github.com/painfullfeet/Shazim/releases/latest) herunter (ca. 230 MB, .NET enthalten).
2. Starte die Datei, wähle deine Optionen und klicke auf **Installieren**. Keine Administratorrechte nötig.
3. Shazim wird nur für dein Windows-Konto installiert, in `%LOCALAPPDATA%\Programs\Shazim`.

Zeigt Windows „Der Computer wurde durch Windows geschützt“, klicke auf **Weitere Informationen** und dann **Trotzdem ausführen**. Das passiert bei kostenloser Software ohne kostenpflichtiges Signaturzertifikat. Du kannst die Datei mit der SHA-256-Prüfsumme prüfen, die mit jeder Version veröffentlicht wird: `Get-FileHash .\Shazim-Setup-x.y.z.exe`.

**Aktualisieren**: Shazim meldet neue Versionen und installiert sie mit einem Klick. Bibliothek und Einstellungen bleiben erhalten.<br>
**Deinstallieren**: Windows-Einstellungen, Apps, Installierte Apps, Shazim, Deinstallieren. Du entscheidest, ob deine Bibliothek bleibt.

**Android**: Die Handy-App von Shazim heißt Kelzik (ab Android 8, Testversion). Lade `Kelzik-x.y.z.apk` aus [ihren Versionen](https://github.com/painfullfeet/Shazim/releases?q=Kelzik) herunter, öffne die Datei auf dem Handy und erlaube die Installation. Eine neue Version wird über die alte installiert und behält deine Daten.

## Bedienung

1. Spiele Musik ab: ein Video, ein Spiel, einen Stream, Spotify.
2. Klicke auf den großen Button im Bildschirm *Hören* oder drücke die `Leertaste`.
3. Wenige Sekunden später öffnet sich die Titelseite, und der Titel ist in deiner Bibliothek gespeichert.

| Kürzel | Aktion |
|---|---|
| `Strg+Umschalt+S` | Einen Titel erkennen, überall in Windows |
| `Strg+Umschalt+A` | Auto Shazim ein- oder ausschalten, überall in Windows |
| `Strg+1` bis `Strg+8` | Suche, Hören, Bibliothek, Playlists, Radio, Podcasts, Statistik, Einstellungen |
| `Strg+B` | Seitenleiste ein- oder ausklappen |
| `F11` | Vollbild |

## Datenschutz

- Audio bleibt höchstens 12 Sekunden im Speicher und wird nie auf die Festplatte geschrieben.
- Ohne Verbindung wird nur der spektrale Fingerabdruck auf dem PC behalten (höchstens 50, höchstens 30 Tage), um ihn zu senden, sobald das Internet zurück ist.
- Gesendet wird nur ein auf deinem PC berechneter spektraler Fingerabdruck, nie der Ton.
- Kein Konto, keine Werbung, keine Nutzungsstatistik, keine Standortdaten.
- Deine Daten bleiben auf deinem PC, in `%LOCALAPPDATA%\Shazim`.
- Songtexte ([LRCLIB](https://lrclib.net)) erhalten nur Künstler, Titel, Album und Länge; die Videosuche nur Künstler und Titel; die Suche nur die eingegebenen Wörter. Songtexte und Update-Prüfung lassen sich in den Einstellungen abschalten.
- Die Radiokarte kommt von [OpenFreeMap](https://openfreemap.org); der Dienst sieht deine IP-Adresse und den angezeigten Kartenausschnitt.
- Podcasts: Apple erhält deine Suchwörter und das Land der Charts; der Anbieter jedes Podcasts sieht deine IP-Adresse, wie in jeder Podcast-App.
- yt-dlp wird bei der ersten Nutzung geladen und lässt sich abschalten (Einstellungen, Wiedergabe). Die YouTube-Nutzungsbedingungen erlauben es nicht. Eingeschaltet wird der Ton in Shazim abgespielt, und die nächsten Titel werden vorab in den Datenordner geladen, mit Größenlimit und Leeren-Knopf.
- [Code signing policy](CODE_SIGNING_POLICY.md) (Richtlinie zur Code-Signierung): wer Shazim baut und signiert, und jeder kontaktierte Onlinedienst.
- Details in [SECURITY.md](SECURITY.md).

## Häufige Fragen

<details>
<summary>„Kein Ton erkannt“</summary>

Prüfe, ob die Musik läuft und nicht stummgeschaltet ist. Wähle in den **Einstellungen** die richtige Audioausgabe (dein Headset, falls du eins nutzt) und klicke auf **Testen**.
</details>

<details>
<summary>„Titel nicht gefunden“</summary>

Versuche es bei einer markanteren Stelle, etwa dem Refrain. Sehr seltene Remixe, ganz neue Veröffentlichungen und gesprochene Passagen sind manchmal unbekannt.
</details>

<details>
<summary>Funktioniert es offline?</summary>

Nein, die Erkennung braucht Internet. Deine Bibliothek bleibt offline verfügbar.
</details>

<details>
<summary>Wo sind meine Daten? Wie lösche ich alles?</summary>

In `%LOCALAPPDATA%\Shazim` (Knopf **Datenordner öffnen** in den Einstellungen). Bei der Deinstallation kannst du auch Bibliothek und Einstellungen löschen lassen.
</details>

<details>
<summary>Gibt es eine Version für Mac oder Linux?</summary>

Nein, Shazim ist für Windows 10 und 11 (64 Bit). Unter Linux ist [SongRec](https://github.com/marin-m/SongRec), auf dem die Erkennung basiert, eine gute Alternative.
</details>

## Aus dem Quellcode bauen

Voraussetzungen: Windows 10/11 und das [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/painfullfeet/Shazim.git
cd Shazim
./run.ps1          # bauen und starten
./test.ps1         # Unit-Tests
./release.ps1      # erstellt dist\Shazim-Setup-<Version>.exe
```

Die Code-Architektur ist in [ARCHITECTURE.md](ARCHITECTURE.md) beschrieben (auf Französisch). Fehlerberichte und Beiträge sind in den [Issues](https://github.com/painfullfeet/Shazim/issues) willkommen.

<a id="licences"></a>

## Credits und Lizenzen

Erstellt von **Painfullfeet**, mit Hilfe von [Claude](https://claude.ai), dem KI-Assistenten von Anthropic.

| Teil | Quelle | Lizenz |
|---|---|---|
| Audio-Signatur-Algorithmus | C#-Portierung von [SongRec](https://github.com/marin-m/SongRec) | GPL-3.0 |
| Audioaufnahme und Wiedergabe | [NAudio](https://github.com/naudio/NAudio) | MIT |
| Audio-Streams (optional) | [yt-dlp](https://github.com/yt-dlp/yt-dlp) | Unlicense |
| Tags von Musikdateien | [TagLib#](https://github.com/mono/taglib-sharp) | LGPL-2.1 |
| Datenbank | [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | MIT |
| Schrift | [Outfit](https://github.com/Outfitio/Outfit-Fonts) | [SIL OFL 1.1](assets/licenses/Outfit-OFL.txt) |
| Icons | [Phosphor Icons](https://phosphoricons.com) | [MIT](assets/licenses/Phosphor-MIT.txt) |
| Plattform-Logos | [Simple Icons](https://simpleicons.org) | CC0 1.0 |
| Synchronisierte Songtexte | [LRCLIB](https://lrclib.net) | |
| Offizielle Videos | [TheAudioDB](https://www.theaudiodb.com) | |
| Freie Musik (Handy) | [Audius](https://audius.co), [Internet Archive](https://archive.org/details/netlabels) | jeder Titel behält die Lizenz seines Urhebers |
| Podcast-Suche und Charts | Apple Podcasts, danach der RSS-Feed jedes Podcasts | |
| Radiosender | [Radio Browser](https://www.radio-browser.info) | |
| Radiokarte | Daten von [OpenStreetMap](https://www.openstreetmap.org/copyright), Kacheln von [OpenFreeMap](https://openfreemap.org) / [OpenMapTiles](https://www.openmaptiles.org), gezeichnet von [MapLibre GL JS](https://maplibre.org) | ODbL, [BSD-3](assets/licenses/MapLibre-BSD.txt) |
| Credits und Vorschläge | [MusicBrainz](https://musicbrainz.org), [ListenBrainz](https://listenbrainz.org), [Deezer API](https://developers.deezer.com) | |
| Ganze Titel | [YouTube IFrame Player](https://developers.google.com/youtube/iframe_api_reference) in [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) | YouTube-Nutzungsbedingungen |
| Design-Inspiration | [ui-ux-pro-max-skill](https://github.com/nextlevelbuilder/ui-ux-pro-max-skill) | |
| Suche | [iTunes Search API](https://performance-partners.apple.com/search-api) | |
| Metadaten und Hörproben | Shazam-Erkennungsdienst | |

Shazim ist freie Software unter der [GNU GPL v3](LICENSE).

Shazim ist ein unabhängiges privates Projekt. Es ist weder mit Shazam noch mit Apple Inc. verbunden und wird von ihnen weder empfohlen noch unterstützt. „Shazam“ ist eine Marke von Apple Inc. Shazim nutzt einen nicht dokumentierten Erkennungsdienst, der jederzeit geändert oder eingestellt werden kann. Cover, Titel und Hörproben gehören ihren jeweiligen Eigentümern.

<br>

<p align="center">
  <sub>Erstellt von Painfullfeet. Wenn dir Shazim hilft, kannst du mir <a href="https://buymeacoffee.com/painfullfeet">einen Kaffee spendieren</a>.</sub>
</p>
