<div align="center">

# Willow Tools

**A local-first Windows desktop customization suite for wallpapers, widgets, and taskbar styling.**

[![Latest release](https://img.shields.io/github/v/release/DebCrafts/Willow-Tools?style=flat-square&label=release&color=2ea44f)](https://github.com/DebCrafts/Willow-Tools/releases/latest)
[![Build](https://img.shields.io/github/actions/workflow/status/DebCrafts/Willow-Tools/build.yml?branch=master&style=flat-square&label=build)](https://github.com/DebCrafts/Willow-Tools/actions/workflows/build.yml)
[![License](https://img.shields.io/badge/license-MIT-blue?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-0078D4?style=flat-square&logo=windows11&logoColor=white)](#requirements)
[![.NET](https://img.shields.io/badge/.NET-9.0-512BD4?style=flat-square&logo=dotnet&logoColor=white)](#requirements)

[Download](https://github.com/DebCrafts/Willow-Tools/releases/latest) · [Widget plugin guide](docs/WIDGET_PLUGINS.md) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md)

<img src="docs/screenshots/home.png" alt="Willow Tools dashboard" width="820" />

</div>

## Overview

Willow Tools brings live and static wallpapers, desktop widgets, Rainmeter skins, taskbar customization, profiles, scheduling, and a curated gallery together in one calm, local-first desktop app.

The WinUI 3 dashboard is a thin client. Desktop changes are handled by a background WPF Core process over a local named pipe, with application data stored under `%LOCALAPPDATA%\WillowTools`.

## Highlights

| Feature | Capabilities |
| --- | --- |
| **Wallpapers** | JPEG, PNG, WebP, solid colors, GIF, MP4/WebM video, interactive HTML/CSS/JS, WebGL shaders, and audio-reactive scenes with per-monitor setup. |
| **Widgets** | Built-in Clock, System Monitor, and Weather widgets, plus a WPF plugin SDK and working sample plugin. |
| **Rainmeter skins** | Native WPF rendering for `.rmskin` packages, `.ini` files, and skin folders through a Rainmeter-compatible engine and transparent window host. |
| **Taskbar** | Clear, Blur, Acrylic, Fluent, Color, and Wallpaper modes; opacity, tint, match-wallpaper sampling, show/hide, and auto-hide. |
| **Profiles & gallery** | Save and apply desktop profiles, schedule switches by time and day, and install bundled or remote catalogue items. |
| **Dashboard & CLI** | Seven-page WinUI 3 dashboard with dark, light, and system themes, plus a CLI for scripting and testing. |

## Rainmeter skin support

The rebuilt skin engine and layered window host support:

- **Skin formats** — `.rmskin` packages with nested manifests, individual `.ini` files, skin folders, sequential `@include`, UTF-8/UTF-16/legacy encoding, `[Variables]`, and built-in variables.
- **Meters** — `String`, `Image`, and `Shape` (`Rectangle`, `Ellipse`, `Line`) with alignment, relative positioning, bundled fonts, and inline formatting.
- **Measures** — `Time`, `CPU`, `Memory`, `String`, `Calc`, plus `RecycleManager`, `NowPlaying`, `WebParser`, `SysInfo`, and `InputText` plugin measures.
- **Interaction** — mouse actions, bangs and groups, context menus, tooltips, input-box overlays, dynamic options and variables, and refresh/update behavior.
- **Window behavior** — alpha and fade transitions, `OnHover` modes, click-through, dragging, edge snapping, keep-on-screen, z-order, saved positions, and transparent, solid/gradient, image, nine-slice, or tiled backgrounds.
- **Desktop integration** — visibility follows the desktop and Show Desktop / Win+D, matching native Rainmeter behavior.
- **Safe imports** — archive extraction validates paths and keeps imported files inside the skin root.

## Requirements

- Windows 10 build 19041 or newer, or Windows 11 (x64)
- .NET 9 Desktop Runtime
- WebView2 Evergreen Runtime
- Windows App Runtime 1.7 for the dashboard

For building from source, install the .NET 9 SDK and Visual Studio 2022/2025 with the **.NET desktop development** and **Windows application development** workloads. Inno Setup 6 or newer is optional and only needed to build the installer.

## Installation

1. Download `WillowTools-1.0.0-Setup.exe` from the [latest release](https://github.com/DebCrafts/Willow-Tools/releases/latest).
2. Run the installer and follow the setup wizard.
3. Launch **Willow Tools**. The dashboard starts the Core process automatically when needed.

## Building from source

```powershell
dotnet build WillowTools.sln -p:Platform=x64
```

Warnings are treated as errors. Stop running `WillowTools*` processes before rebuilding, because the executables are locked while they run.

Run the dashboard:

```powershell
src\WillowTools.UI.WinUI\bin\x64\Debug\net9.0-windows10.0.22621.0\WillowTools.UI.WinUI.exe
```

Optional page argument: `--page home|wallpapers|gallery|widgets|taskbar|profiles|settings`.

### CLI examples

```powershell
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- status
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- wallpapers list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets import "path\to\skin.rmskin"
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar mode Acrylic
```

### Publishing

```powershell
.\tools\publish.ps1 -Version "1.0.0"
```

The script publishes Core, the WinUI dashboard, and the CLI into `artifacts\WillowTools-<version>\`, copies the sample plugin and documentation, creates a portable zip, and compiles `installer\WillowTools.iss` when Inno Setup is available. GitHub Actions builds the portable artifact on pushes and pull requests.

## Project structure

| Path | Purpose |
| --- | --- |
| `src/WillowTools.Core/` | WPF desktop host, wallpapers, widget host, Rainmeter skin engine, taskbar, profiles, scheduler, and gallery. |
| `src/WillowTools.UI.WinUI/` | WinUI 3 dashboard (thin gRPC client). |
| `src/WillowTools.WidgetSDK/` | Widget plugin contract. |
| `src/WillowTools.Grpc.Common/` | Protobuf service contracts. |
| `src/WillowTools.Grpc.Client/` | Typed named-pipe gRPC client. |
| `src/WillowTools.Common.Services/` | Service interfaces and DTOs. |
| `src/WillowTools.Common/` | Shared utilities and application paths. |
| `src/WillowTools.Models/` | Shared models. |
| `tools/WillowTools.Cli/` | Command-line interface. |
| `tools/publish.ps1` | Portable build and installer script. |
| `installer/WillowTools.iss` | Inno Setup installer definition. |
| `samples/` | Working sample widget plugin. |
| `gallery/` | Optional remote gallery catalogue. |
| `docs/` | Widget plugin guide and screenshots. |

## Screenshots

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/wallpapers.png" alt="Wallpapers page" width="100%"><br>
      <sub><b>Wallpapers</b></sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/widgets.png" alt="Widgets page" width="100%"><br>
      <sub><b>Widgets</b></sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/widgets-live.png" alt="Widgets on the desktop" width="100%"><br>
      <sub><b>Desktop widgets</b></sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/widgets-rainmeter.png" alt="Rainmeter skin rendering" width="100%"><br>
      <sub><b>Rainmeter skin rendering</b></sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/taskbar-acrylic.png" alt="Taskbar Acrylic mode" width="100%"><br>
      <sub><b>Taskbar styling</b></sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/gallery-page.png" alt="Gallery page" width="100%"><br>
      <sub><b>Gallery</b></sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/profiles-page.png" alt="Profiles and scheduler page" width="100%"><br>
      <sub><b>Profiles and scheduler</b></sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/settings.png" alt="Settings page" width="100%"><br>
      <sub><b>Settings</b></sub>
    </td>
  </tr>
</table>

## Documentation

- [Widget plugin guide](docs/WIDGET_PLUGINS.md)
- [Contributing guide](CONTRIBUTING.md)
- [Security policy](SECURITY.md)

## License

Released under the [MIT License](LICENSE).
