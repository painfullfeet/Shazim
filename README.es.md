<div align="center">

<img src="docs/icon.png" alt="Logo de Shazim" width="96">

# Shazim Song

**Descubre qué canción suena en tu PC, con un clic.**

Reconocimiento de música gratuito y de código abierto para Windows 10 y 11.<br>
Sin cuenta, sin anuncios, sin clave API.

[![Versión](https://img.shields.io/github/v/release/painfullfeet/Shazim?style=for-the-badge&label=Versi%C3%B3n&color=ff4d6d)](https://github.com/painfullfeet/Shazim/releases/latest)
[![Descargas](https://img.shields.io/github/downloads/painfullfeet/Shazim/total?style=for-the-badge&label=Descargas&color=2b2540)](https://github.com/painfullfeet/Shazim/releases)
[![Esta versión](https://img.shields.io/github/downloads/painfullfeet/Shazim/latest/total?style=for-the-badge&label=Esta%20versi%C3%B3n&color=2b2540)](https://github.com/painfullfeet/Shazim/releases/latest)
[![Estrellas](https://img.shields.io/github/stars/painfullfeet/Shazim?style=for-the-badge&label=Estrellas&color=2b2540)](https://github.com/painfullfeet/Shazim/stargazers)<br>
[![Build](https://img.shields.io/github/actions/workflow/status/painfullfeet/Shazim/build.yml?branch=main&label=Build)](https://github.com/painfullfeet/Shazim/actions/workflows/build.yml)
[![Publicada](https://img.shields.io/github/release-date/painfullfeet/Shazim?label=Publicada&color=ff4d6d)](https://github.com/painfullfeet/Shazim/releases/latest)
![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
[![Licencia GPL-3.0](https://img.shields.io/badge/Licencia-GPL--3.0-blue)](LICENSE)

[Descargar para Windows](https://github.com/painfullfeet/Shazim/releases/latest) · [Todas las versiones](https://github.com/painfullfeet/Shazim/releases)

[English](README.md) · [Français](README.fr.md) · **Español** · [Deutsch](README.de.md)

</div>

<br>

<p align="center">
  <img src="docs/demo.gif" alt="Demo de Shazim: se encuentra una canción, se escucha entera y luego sugerencias en Buscar" width="760">
</p>

## Qué hace

En el móvil abres Shazam. En el PC la música suena en tus auriculares y el móvil no la oye.
Shazim escucha directamente el sonido de tu ordenador, sin micrófono ni cable, y te da el título en segundos.
También puede usar tu micrófono para la música de la habitación, o las dos fuentes a la vez.

- **Reconocimiento**: sonido del PC, micrófono o ambos. Una primera respuesta tras 4 segundos de escucha.
- **Auto Shazim**: escucha en segundo plano, guarda cada canción nueva e indica qué aplicación la reproducía.
- **Canciones enteras**: escucha cualquier canción entera con su vídeo, fundido, reproducción sin pausas y cola. Tus propios archivos (FLAC, MP3) van primero.
- **Biblioteca**: búsqueda, favoritos, listas, estadísticas de escucha, exportación CSV o JSON.
- **Letras sincronizadas**: estilo karaoke, siguen la canción.
- **Radio**: más de 50 000 emisoras en línea; con Auto Shazim, cada canción que suena llega a tu biblioteca.
- **Podcasts**: búsqueda, listas por género, seguimiento, continuar donde lo dejaste, velocidad, escucha sin conexión, importación y exportación OPML.
- **Siempre a mano**: widget compacto siempre visible, aviso cuando se encuentra una canción, atajos globales.
- **A tu gusto**: 5 temas (incluido ASCII), 5 colores de acento o el tuyo, 4 idiomas (español, inglés, francés, alemán).
- **Actualizaciones integradas**: se comprueban una vez al día y se verifican (firma y SHA-256) antes de instalarse.

## Capturas

<p align="center">
  <img src="docs/screenshots/home-en.png" alt="Pantalla de escucha" width="49%">
  <img src="docs/screenshots/track.png" alt="Ficha de una canción" width="49%">
</p>
<p align="center">
  <img src="docs/screenshots/library-en.png" alt="Biblioteca" width="49%">
  <img src="docs/screenshots/lyrics.png" alt="Letras sincronizadas" width="49%">
</p>

## Instalación

1. Descarga `Shazim-Setup-x.y.z.exe` de la [última versión](https://github.com/painfullfeet/Shazim/releases/latest) (unos 230 MB, .NET incluido).
2. Ejecútalo, elige tus opciones y pulsa **Instalar**. No hacen falta derechos de administrador.
3. Shazim se instala solo para tu cuenta de Windows, en `%LOCALAPPDATA%\Programs\Shazim`.

Si Windows muestra «Windows protegió su PC», pulsa **Más información** y luego **Ejecutar de todas formas**. Pasa con el software gratuito sin certificado de firma de pago. Puedes comprobar el archivo con la suma SHA-256 publicada en cada versión: `Get-FileHash .\Shazim-Setup-x.y.z.exe`.

**Actualizar**: Shazim te avisa cuando sale una nueva versión y la instala con un clic. Tu biblioteca y tus ajustes se conservan.<br>
**Desinstalar**: Configuración de Windows, Aplicaciones, Aplicaciones instaladas, Shazim, Desinstalar. Eliges si conservas tu biblioteca.

**Android**: la aplicación de Shazim para el teléfono se llama Kelzik (Android 8 o posterior, versión de prueba). Descarga `Kelzik-x.y.z.apk` de [sus versiones](https://github.com/painfullfeet/Shazim/releases?q=Kelzik), ábrelo en el teléfono y permite la instalación. Una versión nueva se instala encima de la anterior y conserva tus datos.

## Uso

1. Pon música: un vídeo, un juego, un stream, Spotify.
2. Pulsa el botón grande de la pantalla *Escuchar*, o la tecla `Espacio`.
3. Unos segundos después se abre la ficha de la canción y la canción se guarda en tu biblioteca.

| Atajo | Acción |
|---|---|
| `Ctrl+Mayús+S` | Identificar una canción, desde cualquier parte de Windows |
| `Ctrl+Mayús+A` | Activar o desactivar Auto Shazim, desde cualquier parte de Windows |
| `Ctrl+1` a `Ctrl+8` | Buscar, Escuchar, Biblioteca, Listas, Radio, Podcasts, Estadísticas, Ajustes |
| `Ctrl+B` | Contraer o expandir la barra lateral |
| `F11` | Pantalla completa |

## Privacidad

- El audio se queda en memoria 12 segundos como máximo y nunca se escribe en el disco.
- Sin conexión, solo se guarda en el PC la huella espectral (50 como máximo, 30 días como máximo) para enviarla cuando vuelva Internet.
- Solo se envía una huella espectral calculada en tu PC, nunca el sonido.
- Sin cuenta, sin anuncios, sin estadísticas de uso, sin geolocalización.
- Tus datos se quedan en tu PC, en `%LOCALAPPDATA%\Shazim`.
- Las letras ([LRCLIB](https://lrclib.net)) solo reciben el artista, el título, el álbum y la duración; la búsqueda de vídeos, solo el artista y el título; la pestaña Buscar, solo las palabras que escribes. Las letras y la búsqueda de actualizaciones se pueden desactivar en Ajustes.
- El mapa de radios viene de [OpenFreeMap](https://openfreemap.org), que ve tu dirección IP y la zona que miras.
- Podcasts: Apple recibe las palabras que buscas y el país de las listas; el servidor de cada podcast ve tu dirección IP, como en cualquier aplicación de podcasts.
- yt-dlp se descarga en el primer uso y se puede desactivar (Ajustes, Reproducción). No lo permiten las condiciones de YouTube. Activado, el audio se reproduce en Shazim y las próximas canciones se descargan por adelantado en la carpeta de datos, con un límite de tamaño y un botón para vaciarla.
- [Code signing policy](CODE_SIGNING_POLICY.md) (política de firma del código): quién compila y firma Shazim, y cada servicio en línea que contacta.
- Detalles en [SECURITY.md](SECURITY.md).

## Preguntas frecuentes

<details>
<summary>«No se detecta sonido»</summary>

Comprueba que la música suena y no está silenciada. En **Ajustes**, elige la salida de audio correcta (la de tus auriculares si los usas) y pulsa **Probar**.
</details>

<details>
<summary>«Canción no encontrada»</summary>

Vuelve a intentarlo en una parte más reconocible, como el estribillo. Los remixes muy raros, los estrenos muy recientes y las partes habladas a veces no se conocen.
</details>

<details>
<summary>¿Funciona sin conexión?</summary>

No, el reconocimiento necesita Internet. Tu biblioteca sigue disponible sin conexión.
</details>

<details>
<summary>¿Dónde están mis datos? ¿Cómo lo borro todo?</summary>

En `%LOCALAPPDATA%\Shazim` (botón **Abrir la carpeta de datos** en Ajustes). Al desinstalar, marca la opción para borrar también tu biblioteca y tus ajustes.
</details>

<details>
<summary>¿Hay versión para Mac o Linux?</summary>

No, Shazim es para Windows 10 y 11 (64 bits). En Linux, [SongRec](https://github.com/marin-m/SongRec), en el que se basa el reconocimiento, es una gran alternativa.
</details>

## Compilar desde el código fuente

Requisitos: Windows 10/11 y el [SDK de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/painfullfeet/Shazim.git
cd Shazim
./run.ps1          # compila y ejecuta
./test.ps1         # pruebas unitarias
./release.ps1      # crea dist\Shazim-Setup-<versión>.exe
```

La arquitectura del código se describe en [ARCHITECTURE.md](ARCHITECTURE.md) (en francés). Los informes de errores y las contribuciones son bienvenidos en [Issues](https://github.com/painfullfeet/Shazim/issues).

<a id="licences"></a>

## Créditos y licencias

Creado por **Painfullfeet**, con la ayuda de [Claude](https://claude.ai), el asistente de IA de Anthropic.

| Parte | Fuente | Licencia |
|---|---|---|
| Algoritmo de firma de audio | Port en C# de [SongRec](https://github.com/marin-m/SongRec) | GPL-3.0 |
| Captura y reproducción de audio | [NAudio](https://github.com/naudio/NAudio) | MIT |
| Flujos de audio (opcional) | [yt-dlp](https://github.com/yt-dlp/yt-dlp) | Unlicense |
| Etiquetas de archivos de música | [TagLib#](https://github.com/mono/taglib-sharp) | LGPL-2.1 |
| Base de datos | [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | MIT |
| Fuente | [Outfit](https://github.com/Outfitio/Outfit-Fonts) | [SIL OFL 1.1](assets/licenses/Outfit-OFL.txt) |
| Iconos | [Phosphor Icons](https://phosphoricons.com) | [MIT](assets/licenses/Phosphor-MIT.txt) |
| Logos de plataformas | [Simple Icons](https://simpleicons.org) | CC0 1.0 |
| Letras sincronizadas | [LRCLIB](https://lrclib.net) | |
| Vídeos oficiales | [TheAudioDB](https://www.theaudiodb.com) | |
| Música libre (teléfono) | [Audius](https://audius.co), [Internet Archive](https://archive.org/details/netlabels) | cada canción conserva la licencia de su autor |
| Búsqueda y listas de podcasts | Apple Podcasts y después el canal RSS de cada podcast | |
| Emisoras de radio | [Radio Browser](https://www.radio-browser.info) | |
| Mapa de radios | Datos de [OpenStreetMap](https://www.openstreetmap.org/copyright), teselas de [OpenFreeMap](https://openfreemap.org) / [OpenMapTiles](https://www.openmaptiles.org), dibujadas por [MapLibre GL JS](https://maplibre.org) | ODbL, [BSD-3](assets/licenses/MapLibre-BSD.txt) |
| Créditos y sugerencias | [MusicBrainz](https://musicbrainz.org), [ListenBrainz](https://listenbrainz.org), [API de Deezer](https://developers.deezer.com) | |
| Canciones enteras | [Reproductor YouTube IFrame](https://developers.google.com/youtube/iframe_api_reference) en [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) | Condiciones de servicio de YouTube |
| Inspiración de diseño | [ui-ux-pro-max-skill](https://github.com/nextlevelbuilder/ui-ux-pro-max-skill) | |
| Búsqueda | [iTunes Search API](https://performance-partners.apple.com/search-api) | |
| Metadatos y avances | Servicio de reconocimiento de Shazam | |

Shazim es software libre bajo la licencia [GNU GPL v3](LICENSE).

Shazim es un proyecto personal e independiente. No está afiliado a Shazam ni a Apple Inc., ni cuenta con su respaldo o apoyo. «Shazam» es una marca de Apple Inc. Shazim usa un servicio de reconocimiento no documentado que puede cambiar o dejar de funcionar en cualquier momento. Las portadas, títulos y avances pertenecen a sus propietarios.

<br>

<p align="center">
  <sub>Hecho por Painfullfeet. Si Shazim te resulta útil, puedes <a href="https://buymeacoffee.com/painfullfeet">invitarme a un café</a>.</sub>
</p>
