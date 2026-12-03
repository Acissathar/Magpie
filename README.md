# Magpie

A small Windows app for collecting textures, music and sound effects: browse them, filter by tag, search names and notes, play sounds, keep their license, and export smaller or converted copies.

![The texture browser](docs/screenshots/textures.png)

<table>
  <tr>
    <td><a href="docs/screenshots/viewer.png"><img src="docs/screenshots/viewer.png" width="280" alt="A texture open in the viewer, with its maps, tags and license"></a></td>
    <td><a href="docs/screenshots/audio.png"><img src="docs/screenshots/audio.png" width="280" alt="The sound browser"></a></td>
    <td><a href="docs/screenshots/sound-panel.png"><img src="docs/screenshots/sound-panel.png" width="280" alt="A music track's panel, with its takes, loop and volume"></a></td>
  </tr>
  <tr>
    <td align="center">Texture viewer</td>
    <td align="center">Sounds</td>
    <td align="center">Sound details</td>
  </tr>
</table>

## Run

```
dotnet run --project src/Magpie
```

Needs the .NET 11 desktop runtime.

To build a release copy, in PowerShell, then run `Magpie.exe` from that folder:

```powershell
dotnet publish src/Magpie -c Release -o src/Magpie/bin/Release/publish
```

## Where things live

- **Library:** `Documents\Magpie Library` by default (Change… in the sidebar). One folder per texture under `entries\`, holding the maps (moved in by default, or copied with "Move files into the library" unticked), `entry.json` (name, tags, notes, license) and `.thumbs\`. Sounds (WAV, OGG, MP3) live in the same layout as numbered takes such as `typing_1.wav`, with no thumbnails.
- **Settings:** `%APPDATA%\Magpie\settings.json` (library and export folders, plus the window, browser, player and export choices it remembers).
- `Magpie.exe --library <folder>` opens another library for that run without changing the saved one; `--settings <file>` reads and saves settings there instead (test runs).

## Layout

- `src/Magpie.Core`: the library on disk, file name parsing, image reading/shrinking (Windows Imaging Component, StbImageSharp for TGA and PSD), import planning and export. No UI.
- `src/Magpie`: the WinForms window. The grid, cards, sidebar, viewer and dialogs are drawn by the app; text boxes, lists and sliders are native controls in dark mode.

## Checks

The samples folder holds a .jpg, a .tif, a .psd and an `audio` subfolder of sample sounds.

- `dotnet run --file tools/check-core.cs -- <samples folder>`: headless checks of the core.
- `dotnet run --file tools/check-ui.cs -- <samples folder> <screenshot folder>`: opens the real window on a scratch library, drives it in-process and saves screenshots.
