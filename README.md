# DwgShadow — building shadows for AutoCAD

[Русская версия](README.ru.md)

An AutoCAD .NET plug-in that draws building shadows from footprint contours, for site plans and urban design drawings. It replaces an old Python/COM script (kept in `old/` for reference).

![Main dialog](docs/shadow-en.png)

## Why 2D

You don't always need a 3D model to show shadows. For a presentation sheet, a quick check or a client meeting, shadows on the 2D site plan are often enough: clear, good-looking and fast. DwgShadow works from what is already on the drawing — **plain closed 2D polylines** of building footprints and their floor counts. No 3D, no BIM model, no extra setup.

## Features

- **Sun direction and altitude.** Set them manually, or calculate them from latitude, longitude, date and time (NOAA solar position algorithm, works offline).
- **Compact dialog with a live preview.** A sample building is shown in plan and section. Less frequent options sit in collapsible sections.
- **Building source.** Use every closed contour on a layer, or pick contours in the drawing.
- **Building height.** One height for all buildings, or the floor count or height taken from a TEXT/MTEXT label inside each contour ("9", "9 fl", "H=27.5").
- **Courtyards and building parts.** A contour nested in a building is a courtyard. If the nested contour has its own label, it is a separate part instead, such as a tower on a podium.
- **Arcs.** Polylines with arc segments and circles are supported.
- **Safe re-building.** Every shadow object remembers which buildings it came from.
  - Whole layer: all objects on the shadow layer are replaced.
  - Picked buildings: only their shadows are replaced. Shadows merged with them, or overlapping their new shadows, are rebuilt together, so nothing is lost or duplicated.
- **Low-sun safety limit.** No shadow is built when the sun is lower than the limit, so you never get absurdly long shadows.
- **Shadow series for a day.** A separate dialog builds one layer per time, with time labels and a combined shadow zone.
- **Russian and English UI.** The language is detected automatically or chosen in the dialog.
- **Remembered settings.** All settings, including which sections are expanded, are kept between sessions.
- **Single undo and no crashes.** One undo (`Ctrl+Z`) reverts a whole build. Errors are reported on the command line and logged to `%APPDATA%\DwgShadow\log.txt`, so they never take AutoCAD down.

![All sections expanded](docs/shadow-expanded-en.png)

![Shadow series](docs/series-en.png)

## Fast shadow (FSHD)

For good-looking plans when no exact date or time is needed:

1. Type `FSHD` and pick any start point.
2. Move the cursor: the shadows of all buildings follow it live. The vector sets the shadow direction and the shadow length of the **tallest** building; every other building scales by its own height, so floor proportions are kept.
3. Click to place the shadows. They are merged, cut out of the buildings and tagged exactly as with `SHD`, so later rebuilds work the same way.

Heights come from labels inside the contours where there are any. Buildings without a label get the default floors. If only some buildings have labels, the unlabelled ones are highlighted in red during the preview and the command line says how many there are. The **Floors** option changes their floors on the fly. **Select** picks buildings instead of using the whole layer.

## Updating shadows (USHD)

Changed a height label or a building contour? Type `USHD`. All DwgShadow shadows on the shadow layer are rebuilt: each building keeps the sun it was built with, takes its height from its label (or keeps its previous height when it has none), and shadows of deleted buildings disappear. Shadow series are not updated — rebuild them with `SSHD`.

## Commands

| Command | Action |
|---|---|
| `SHD` | Shadow dialog |
| `FSHD` | Fast shadow: pick two points, see the shadows follow the cursor |
| `USHD` | Update shadows after heights (labels) or building contours changed |
| `SSHD` | Shadow series dialog |
| `-SHD`, `-SSHD` | Same without a dialog, using the last saved settings (scripts, quick rebuilds) |

The names used up to 1.3 (`SHDSERIES`, `-SHDSERIES`, `SHDUPDATE`) still work. A short command reference is in the **Commands** section of the `SHD` dialog.

## Installation

Requirements: AutoCAD 2021–2024 (including verticals such as AutoCAD Architecture).

### From a release

1. Download `DwgShadow-vX.Y.Z.zip` from [Releases](https://github.com/misht-world/dwg-shadow/releases/latest).
2. Close AutoCAD, unzip the archive and double-click `install.cmd`.
3. Start AutoCAD and type `SHD`.

The installer copies `DwgShadow.bundle` to `%APPDATA%\Autodesk\ApplicationPlugins` and unblocks the downloaded files. `uninstall.cmd` removes it.

### From source

Building from source needs the .NET SDK 8 or later.

```bash
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

The script builds the plug-in and copies `DwgShadow.bundle` to `%APPDATA%\Autodesk\ApplicationPlugins`. AutoCAD then loads the plug-in automatically on every start. If AutoCAD was running during installation, restart it.

To uninstall:

```bash
powershell -ExecutionPolicy Bypass -File scripts\uninstall.ps1
```

## How it works

The shadow of a prism with footprint *P* and height *H* is *P* swept along the shadow vector of length `L = H / tan(sun altitude)` (a Minkowski sum). Boolean operations (merging shadows, cutting out buildings, courtyards) use [Clipper2](https://github.com/AngusJohnson/Clipper2), which is robust to touching edges and degenerate contours.

North is the drawing Y axis by default. If the plan is rotated, enable **North angle** and enter the rotation of the north arrow in degrees counter-clockwise. Time is local standard time; Moscow, for example, is UTC+3.

Each drawn object has an extension-dictionary record (`DWGSHADOW`) with soft pointers to its source contours. The pointers survive copy/paste and WBLOCK.

The shadow series is an illustration for drawings, not a regulatory insolation analysis.

## Other AutoCAD versions

- **2021–2024 (R24.x):** this build works as is; all of them run on .NET Framework 4.8.
- **2025 and later:** these run on .NET 8. Add a second target (`net8.0-windows` with the `AutoCAD.NET` 25.x package) and another `ComponentEntry` in `bundle/PackageContents.xml`. Little or no code change is expected.

## Project layout

```
src/DwgShadow/
  Core/      sun position, shadow geometry, building grouping, settings, localization (no AutoCAD dependency)
  Cad/       reading contours and labels, writing and tagging results, build scenario
  UI/        WPF dialogs and preview
  Plugin.cs  commands
bundle/      autoload package manifest
scripts/     build, install, uninstall
tests/DwgShadow.CoreTests   checks of the calculation core (dotnet run)
tests/UiSnapshot            renders the dialogs to PNG without AutoCAD
tools/DemoVideo             renders a promo video (frames for ffmpeg) using the plug-in core
demo/        demo drawing (demo-site.dwg) and a screen-recording guide
old/         the original Python script
```

Run the core checks:

```bash
dotnet run --project tests/DwgShadow.CoreTests
```

## Versions and releases

The version lives in one place: `<Version>` in `src/DwgShadow/DwgShadow.csproj` ([Semantic Versioning](https://semver.org/)). `scripts/build-bundle.ps1` stamps it into the bundle manifest and names the release archive `dist/DwgShadow-vX.Y.Z.zip`. The plug-in shows it in the dialog titles and in the load message. Changes are listed in [CHANGELOG.md](CHANGELOG.md).

To release: bump `<Version>`, add a CHANGELOG entry, run `scripts/build-bundle.ps1`, tag `vX.Y.Z` and attach the archive to a GitHub release.

## License

[MIT](LICENSE). Uses [Clipper2](https://github.com/AngusJohnson/Clipper2) (Boost Software License 1.0).
