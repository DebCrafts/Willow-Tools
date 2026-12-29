# Willow Tools

Willow Tools is a local-first Windows desktop customization suite built with .NET 9, WPF, WinUI 3, and WebView2. It combines wallpapers, desktop widgets, Rainmeter skins, taskbar styling, profiles, scheduling, and a curated gallery in one dashboard.

[Download v1.0.0](https://github.com/DebCrafts/Willow-Tools/releases/latest) · [Widget plugin guide](docs/WIDGET_PLUGINS.md) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md)

## Features

### Wallpapers
- **Static images** — JPEG, PNG, and WebP via the Windows desktop wallpaper API
- **Animated wallpapers** — GIF, MP4/WebM video, interactive HTML/CSS/JS, WebGL shaders, and audio-reactive scenes
- Solid colors and per-monitor wallpaper configuration
- Wallpapers and settings persist across restarts

### Widgets and Rainmeter skins
- Built-in **Clock**, **System Monitor**, and **Weather** widgets
- Imported **Rainmeter skins** rendered natively in WPF, including `.rmskin` packages, `.ini` files, and skin folders
- **Rainmeter-compatible engine**
  - INI documents with `[Variables]`, nested variables, built-in variables, sequential `@include`, and UTF-8 / UTF-16 / legacy encoding support
  - `String`, `Image`, and `Shape` meters (`Rectangle`, `Ellipse`, `Line`), relative positioning, alignment, bundled fonts, and inline formatting
  - `Time`, `CPU`, `Memory`, `String`, and `Calc` measures, plus `RecycleManager`, `NowPlaying`, `WebParser`, `SysInfo`, and `InputText` plugin measures
  - Actions and bangs, groups, mouse actions, context menus, tooltips, input-box overlays, dynamic options/variables, and skin updates
  - Layered transparent window host with alpha and fade transitions, `OnHover` modes, click-through, dragging, edge snapping, keep-on-screen, z-order, and saved positions
  - Frameless skin backgrounds: transparent, solid/gradient, image, scaled nine-slice, and tiled
  - Desktop-aware visibility matching native desktop widgets and Rainmeter skin behavior, including Show Desktop / Win+D
  - `.rmskin` package extraction with nested manifest support and path-traversal protection
- **Widget plugin SDK** for third-party WPF widgets loaded from the app or user `Plugins` folders
- Per-widget opacity, layering, draggable layout, and persistent positions

### Taskbar customization
- Modes: None, Clear, Blur, Acrylic, Fluent, Color, and Wallpaper
- Opacity, tint color, and match-wallpaper color sampling
- Show/hide and auto-hide with Explorer restart recovery
- Applies across primary and secondary taskbars and restores on exit

### Profiles, scheduling, and gallery
- Capture wallpapers, widget layout, taskbar styling, and dashboard theme as reusable profiles
- Apply profiles manually or automatically with time and day scheduling
- Offline-ready gallery with optional remote catalog entries and one-click installs
- Includes shader and microphone-reactive wallpaper examples with graceful audio fallback

### Dashboard and CLI
- WinUI 3 dashboard with Home, Wallpapers, Gallery, Widgets, Taskbar, Profiles, and Settings pages
- Dark forest-glass, light, and system themes with a live Core status indicator
- Thin UI client over local named-pipe gRPC; all desktop changes happen in the Core process
- CLI for automation, smoke testing, and scripted changes

## Requirements

- Windows 10 build 19041 or newer, or Windows 11 (x64)
- .NET 9 Desktop Runtime
- WebView2 Evergreen Runtime
- Windows App Runtime 1.7 for the dashboard
- For building: .NET 9 SDK and Visual Studio 2022/2025 with the .NET desktop and Windows application development workloads
- Optional: Inno Setup 6 or newer for installer builds

## Installation

Download `WillowTools-1.0.0-Setup.exe` from the [latest release](https://github.com/DebCrafts/Willow-Tools/releases/latest) and run the installer. The dashboard starts the Core process automatically when needed.

Application data, imported skins, plugins, and logs live under `%LOCALAPPDATA%\WillowTools`.

## Building from source

```powershell
dotnet build WillowTools.sln -p:Platform=x64
```

Warnings are treated as errors. Stop running `WillowTools*` processes before rebuilding, because the executables are locked while running.

Run the dashboard:

```powershell
src\WillowTools.UI.WinUI\bin\x64\Debug\net9.0-windows10.0.22621.0\WillowTools.UI.WinUI.exe
```

Optional dashboard page argument: `--page home|wallpapers|gallery|widgets|taskbar|profiles|settings`.

CLI examples:

```powershell
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- status
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- wallpapers list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets import "path\to\skin.rmskin"
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar mode Acrylic
```

## Publishing

```powershell
.\tools\publish.ps1 -Version "1.0.0"
```

The script publishes Core, the WinUI dashboard, and the CLI into `artifacts\WillowTools-<version>\`, copies the sample plugin and documentation, creates a portable zip, and compiles `installer\WillowTools.iss` when Inno Setup is available.

GitHub Actions builds the portable artifact on pushes and pull requests (`.github/workflows/build.yml`).

## Project structure

```text
WillowTools.sln
├── src/
│   ├── WillowTools.Core/            # WPF desktop host and services
│   │   ├── Widgets/Engine/          # Rainmeter skin document, measures, meters, runtime, installer
│   │   ├── Widgets/SkinWindow.*     # Layered transparent skin host
│   │   ├── Wallpaper/               # Static and WebView2 live wallpapers
│   │   └── Native/                  # Win32 interop
│   ├── WillowTools.UI.WinUI/        # WinUI 3 dashboard
│   ├── WillowTools.WidgetSDK/       # Plugin contract
│   ├── WillowTools.Grpc.Common/     # Protobuf contracts
│   ├── WillowTools.Grpc.Client/     # Named-pipe gRPC client
│   ├── WillowTools.Common.Services/ # Service interfaces and DTOs
│   ├── WillowTools.Common/          # Shared utilities and paths
│   └── WillowTools.Models/          # Shared models
├── tools/WillowTools.Cli/           # CLI
├── tools/publish.ps1                # Portable build and installer script
├── installer/WillowTools.iss        # Inno Setup script
├── samples/WillowTools.SampleWidgetPlugin/
├── gallery/catalog.json
└── docs/WIDGET_PLUGINS.md
```

## Screenshots

| Dashboard | Wallpapers |
| --- | --- |
| ![Dashboard home](docs/screenshots/home.png) | ![Wallpapers page](docs/screenshots/wallpapers.png) |
| ![Widgets page](docs/screenshots/widgets.png) | ![Widgets on desktop](docs/screenshots/widgets-live.png) |
| ![Rainmeter skin](docs/screenshots/widgets-rainmeter.png) | ![Taskbar styling](docs/screenshots/taskbar-acrylic.png) |
| ![Gallery page](docs/screenshots/gallery-page.png) | ![Profiles and scheduler](docs/screenshots/profiles-page.png) |

## Documentation

- [Widget plugin guide](docs/WIDGET_PLUGINS.md)
- [Contributing](CONTRIBUTING.md)
- [Security policy](SECURITY.md)

## License

MIT License — see [LICENSE](LICENSE) for details.
