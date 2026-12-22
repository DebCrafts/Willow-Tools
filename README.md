# Willow Tools

A Windows desktop customization suite built with .NET 9, WPF, and WinUI 3.
Inspired by Wallpaper Engine and Lively Wallpaper, with a calm forest-glass
dashboard and a local-first architecture.

## Features

### Live & Static Wallpapers
- **Image wallpapers** — JPEG, PNG, WebP via Windows `IDesktopWallpaper`
- **GIF wallpapers** — Full-screen animated GIFs rendered via WebView2
- **Video wallpapers** — MP4/WebM looping playback with hardware acceleration
- **Web wallpapers** — Interactive HTML/CSS/JS wallpapers (canvas, WebGL, shaders)
- **Solid colors** — Custom hex colors
- Per-monitor configuration with persistence across restarts

### Widgets
- **Built-in widgets**: Clock, System Monitor, Weather
- **Rainmeter skin import** — Import `.rmskin` packages, `.ini` files or skin folders and render them natively in WPF, frameless with `[Rainmeter]` background modes (transparent, image, solid/gradient, scaled or tiled)
- **Widget plugin SDK** — Third-party WPF widgets load from `Plugins` folders
- Click-through mode, opacity, layering, draggable positioning
- Layout persists across sessions
- Win+D / Show Desktop survival (behaves like native Rainmeter skins)

### Profiles & Scheduler
- Capture wallpapers, widget layout, taskbar styling, and dashboard theme in
  a named profile
- Apply a profile by hand or let the weekly scheduler switch it automatically
- Schedule by time and day; profiles are stored locally as JSON

### Gallery
- Curated, offline-ready catalogue of web wallpapers and widget skins
- Includes a **WebGL aurora shader** and a **microphone-reactive visualizer**
  with a graceful ambient fallback when audio is unavailable
- One-click install into the local wallpaper/widget library
- Remote catalogue support so new entries can ship without an app update

### Taskbar Customization
- **Visual modes**: None (default), Clear, Blur, Acrylic, Fluent, Color, Wallpaper
- **Opacity slider** (0–100%)
- **Tint color** (hex)
- **Match wallpaper** — samples the desktop and picks a deep matching tint
- **Visibility toggle** (show/hide)
- **Auto-hide** with Explorer restart resilience
- Applies to primary and secondary taskbars; settings persist and restore on exit

### Dashboard
- Seven sections: Home, Wallpapers, Gallery, Widgets, Taskbar, Profiles, Settings
- Dark forest-glass and daylight themes, with a system-follow option
- Mica backdrop, custom title bar, and a live Core status pill
- Thin client: all desktop changes happen in the Core process over gRPC

## Architecture

```
┌─────────────────────────────────────────────────────────────┐
│                    WillowTools.UI.WinUI                      │
│  WinUI 3 NavigationView shell, theme-aware palette,         │
│  7 pages (Home, Wallpapers, Gallery, Widgets, Taskbar,      │
│  Profiles, Settings)                                        │
└─────────────────────┬───────────────────────────────────────┘
                      │ gRPC over named pipes (GrpcDotNetNamedPipes)
                      ▼
┌─────────────────────────────────────────────────────────────┐
│                    WillowTools.Core                          │
│  WPF headless host, WinExe, single-instance mutex           │
│  ┌──────────────┐ ┌─────────────┐ ┌──────────────────────┐  │
│  │ WallpaperEng │ │WidgetHostSvc│ │    TaskbarManager    │  │
│  └──────────────┘ └─────────────┘ └──────────────────────┘  │
│  ┌──────────────┐ ┌─────────────┐ ┌──────────────────────┐  │
│  │ ProfileSvc   │ │ GallerySvc  │ │ Widget plugin loader │  │
│  └──────────────┘ └─────────────┘ └──────────────────────┘  │
│  ┌────────────────────────────────────────────────────────┐  │
│  │          NativeMethods / DesktopWorker                 │  │
│  └────────────────────────────────────────────────────────┘  │
└─────────────────────────────────────────────────────────────┘
```

### Live Wallpaper Rendering (Windows 11 24H2+)
Windows 11 build 26300+ uses a "raised desktop" where `Progman` has
`WS_EX_NOREDIRECTIONBITMAP` and `SHELLDLL_DefView` is a layered child. GDI/WPF
child windows below `DefView` no longer composite.

**Solution**: All live wallpaper content (image, GIF, video, web) is hosted in
**WebView2** child windows parented to `Progman` and inserted **below
`SHELLDLL_DefView`** via `SetWindowPos(hwnd, DefView, ...)`. The system
`WorkerW` is pushed below our hosts. WebView2 uses DirectComposition flip-model
which composites correctly in this topology.

```
Progman (WS_EX_NOREDIRECTIONBITMAP)
├── SHELLDLL_DefView (layered, desktop icons)
├── Willow Live Host 0 (WebView2)  ← inserted here
├── Willow Live Host 1 (WebView2)
└── WorkerW (original wallpaper layer, pushed to bottom)
```

## Requirements

- Windows 10 19041+ / Windows 11 (Windows 11 recommended)
- .NET 9 Desktop Runtime
- WebView2 Runtime (Evergreen)
- Windows App Runtime 1.7 for the WinUI dashboard
- x64 only

## Building

```powershell
cd E:\Ai-models\Willow-Tools
dotnet build WillowTools.sln -p:Platform=x64
```

Warnings are errors. Stop running `WillowTools*` processes before rebuilding,
because the executables are locked while they run.

## Running

### Dashboard (WinUI 3)
```powershell
src\WillowTools.UI.WinUI\bin\x64\Debug\net9.0-windows10.0.22621.0\WillowTools.UI.WinUI.exe
```

Optional page arguments: `--page home|wallpapers|gallery|widgets|taskbar|profiles|settings`.

### Core
```powershell
src\WillowTools.Core\bin\x64\Debug\net9.0-windows\WillowTools.Core.exe --background
```

### CLI
```powershell
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- status
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- wallpapers list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- wallpapers set <id> <monitor>
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets add clock 0
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets import "path\to\skin.rmskin"
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar mode Acrylic
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar opacity 70
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar color "#8F5F2E"
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar match
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar reset
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- profiles save "Evening" "Warm and quiet"
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- profiles list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- profiles apply <id>
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- schedule add <profile-id> 19:30 daily
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- schedule list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- gallery list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- gallery install gallery-aurora
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- theme light
```

## Publishing and installation

```powershell
.\tools\publish.ps1 -Version "1.0.0-preview"
```

The script publishes Core, the WinUI dashboard, and the CLI into
`artifacts\WillowTools-<version>\`, copies the sample widget plugin, creates a
portable zip, and builds the Inno Setup installer when Inno Setup 6 or newer
is installed. The installer template is `installer\WillowTools.iss`.

GitHub Actions builds the same portable artifact on every push and pull
request (`.github/workflows/build.yml`).

## Project Structure

```
WillowTools.sln
├── src/
│   ├── WillowTools.Common/          # Shared utilities, AppPaths
│   ├── WillowTools.Common.Services/ # Service interfaces and DTOs (net8.0)
│   ├── WillowTools.Grpc.Common/     # Protobuf definitions
│   ├── WillowTools.Grpc.Client/     # Typed gRPC client (WillowClient)
│   ├── WillowTools.WidgetSDK/       # WPF plugin contract
│   ├── WillowTools.Core/            # Headless WPF host
│   │   ├── Native/                  # Win32 interop (NativeMethods, DesktopWorker)
│   │   ├── Services/                # Wallpaper, widgets, taskbar, profiles, gallery
│   │   ├── Wallpaper/               # LiveWallpaperWindow (WebView2), library
│   │   └── Widgets/                 # Built-in + Rainmeter widgets
│   └── WillowTools.UI.WinUI/        # WinUI 3 dashboard
├── samples/
│   └── WillowTools.SampleWidgetPlugin/  # Working third-party widget example
├── tools/
│   ├── WillowTools.Cli/             # CLI for manual testing
│   ├── publish.ps1                  # Portable build + installer
│   ├── capture-desktop.ps1          # Win+D desktop capture
│   └── capture-window.ps1           # Exact-bounds window capture
├── installer/WillowTools.iss        # Inno Setup 6+ script
├── gallery/catalog.json             # Optional remote gallery catalogue
├── docs/
│   ├── WIDGET_PLUGINS.md            # Plugin development guide
│   └── screenshots/                 # UI and feature screenshots
└── Directory.Packages.props         # Central package versions
```

## Key Implementation Details

### LiveWallpaperWindow (WebView2 Host)
- Creates an `HwndSource` child of `Progman` (raised desktop) or `WorkerW` (legacy)
- Spawns a shared `CoreWebView2Environment` with `--autoplay-policy=no-user-gesture-required`
- Uses `SetVirtualHostNameToFolderMapping` for local media files (`willow.media`, `willow.web`)
- Grants microphone permission to local Willow surfaces for audio-reactive walls
- Single `wallpaper.html` player page handles `type=image|video|color` via query params
- `Pause()` / `Resume()` via injected JS (`window.willowPause/resume`)
- Multi-monitor: one host per monitor, ordered below `DefView`

### Rainmeter Parser
- Imports `.rmskin` packages (ZIP archives with an `RMSKIN.ini` manifest and
  `Skins/` tree), individual `.ini` files and skin folders; packages register
  one widget per skin and remove the package folder when the last widget is deleted
- Parses `[Variables]` with nested references, built-in `#@#` / `#CRLF#`
  variables and `@include` files, with UTF-8 and legacy ANSI fallback
- Supports `String`, `Image` and `Shape` meters (`Rectangle`, `Ellipse`, `Line`),
  bundled `@Resources/Fonts` fonts, `StringAlign`, `StringCase`, `Hidden`,
  formulas with Rainmeter expressions, and `r` / `R` relative positioning
- Measures: `Time`, `CPU`, `Memory`, `String`, `Calc` (formulas, `Trunc`,
  modulo, regex substitutes) and plugin fallbacks for `RecycleManager`,
  `NowPlaying`, `WebParser` and `SysInfo`
- Dynamic meters refresh every second; `RecommendedWidth`/`RecommendedHeight`
  are calculated from the normalized visible meter bounds
- Skins render in frameless windows with all `[Rainmeter]` background modes:
  `BackgroundMode` 0 image, 1 transparent, 2 solid/gradient
  (`SolidColor`, `SolidColor2`, `GradientAngle`), 3 scaled nine-slice
  (`BackgroundMargins`) and 4 tiled; transparent skins show only their meters
  directly on the desktop like Rainmeter

### Profiles
- `ProfileService` captures active wallpapers, widget ids/layout/config,
  taskbar mode/opacity/tint/visibility, and theme
- Applying a profile closes existing widgets, restores the saved layout,
  reapplies wallpapers and taskbar styling, and updates the dashboard theme
- A 20-second timer evaluates schedule entries by local time and day-of-week
- Profiles and schedules persist in `%LOCALAPPDATA%\WillowTools\profiles.json`

### Gallery
- Bundled catalogue works offline; optional remote entries merge from
  `gallery/catalog.json` on GitHub
- Web wallpapers install as `.html` + `.webs` metadata in the normal library
- Widget skins are written to a gallery cache and imported through the
  Rainmeter pipeline
- Shader and audio visualizer entries are self-contained HTML, no downloads

### Widget Plugins
- `WillowTools.WidgetSDK` targets WPF and defines `IWidgetPlugin`
- Core scans `%LOCALAPPDATA%\WillowTools\Plugins` and `<app>\Plugins`
- Each plugin view is hosted in the normal rounded widget frame and disposed
  when the widget closes
- See [docs/WIDGET_PLUGINS.md](docs/WIDGET_PLUGINS.md) and the sample project

### TaskbarManager
- `SetWindowCompositionAttribute` (WCA_ACCENT_POLICY) for Blur/Acrylic/Fluent
- `DWMWA_SYSTEMBACKDROP_TYPE` (Mica/Acrylic) on Windows 11
- `SetLayeredWindowAttributes` for Color mode + opacity
- `FindWindow("Shell_TrayWnd")` + secondary taskbar enumeration for appearance
- `ShowWindow` for hide/show; `SHAppBarMessage` for auto-hide
- Walks the desktop pixels above the taskbar to derive a matching tint
- Polls Explorer restart and reapplies settings

## Screenshots

| Feature | Screenshot |
|---------|------------|
| Dashboard Home | ![Home](docs/screenshots/home.png) |
| Wallpapers Page | ![Wallpapers](docs/screenshots/wallpapers.png) |
| Gallery Page | ![Gallery](docs/screenshots/gallery-page.png) |
| Profiles & Scheduler | ![Profiles](docs/screenshots/profiles-page.png) |
| Widgets Page | ![Widgets](docs/screenshots/widgets.png) |
| Taskbar Page | ![Taskbar](docs/screenshots/taskbar.png) |
| Settings Page | ![Settings](docs/screenshots/settings.png) |
| Light Theme | ![Light](docs/screenshots/settings-light.png) |
| Static Image Wallpaper | ![Image](docs/screenshots/wallpaper-image.png) |
| GIF Wallpaper | ![GIF](docs/screenshots/wallpaper-gif-fixed.png) |
| Video Wallpaper | ![Video](docs/screenshots/wallpaper-video-fixed.png) |
| Web Wallpaper | ![Web](docs/screenshots/wallpaper-web-fixed.png) |
| Aurora Shader Wallpaper | ![Aurora](docs/screenshots/aurora-wallpaper.png) |
| Audio Visualizer Wallpaper | ![Pulse](docs/screenshots/pulse-wallpaper.png) |
| Widgets on Desktop | ![Widgets](docs/screenshots/widgets-live.png) |
| Rainmeter Widget | ![Rainmeter](docs/screenshots/widgets-rainmeter.png) |
| Plugin Widget | ![Orbit](docs/screenshots/orbit-widget.png) |
| Taskbar Acrylic | ![Acrylic](docs/screenshots/taskbar-acrylic.png) |
| Taskbar Fluent | ![Fluent](docs/screenshots/taskbar-fluent.png) |
| Taskbar Opacity + Tint | ![Opacity](docs/screenshots/taskbar-opacity-tint.png) |
| Taskbar Matches Wallpaper | ![Match](docs/screenshots/taskbar-match.png) |
| Taskbar Hidden | ![Hidden](docs/screenshots/taskbar-hidden.png) |
| Taskbar Auto-hide | ![Autohide](docs/screenshots/taskbar-autohide.png) |

## Roadmap

- [x] Core solution scaffold & gRPC plumbing
- [x] Static image wallpapers (IDesktopWallpaper)
- [x] Live wallpapers: WebView2 host on raised desktop
- [x] GIF / Video / Web / Color live wallpapers
- [x] Built-in widgets: Clock, System Monitor, Weather
- [x] Rainmeter skin import & rendering
- [x] Widget persistence & Win+D survival
- [x] Taskbar: Blur/Acrylic/Fluent/Color, opacity, tint
- [x] Taskbar hide/show & auto-hide
- [x] WinUI 3 dashboard with seven pages
- [x] Profiles with one-click apply
- [x] Weekly profile scheduler
- [x] Offline gallery with remote catalogue support
- [x] Shader and microphone-reactive sample wallpapers
- [x] Widget plugin SDK and reference plugin
- [x] Light/dark/system dashboard themes
- [x] Taskbar tint matched to the wallpaper
- [x] Portable publish script, Inno Setup installer, GitHub Actions
- [ ] MSIX packaging and Store distribution
- [ ] Per-monitor taskbar style controls in the UI
- [ ] Signed release binaries

## Docs

- [Widget plugin guide](docs/WIDGET_PLUGINS.md)
- [Contributing](CONTRIBUTING.md)
- [Security policy](SECURITY.md)

## License

MIT License — see [LICENSE](LICENSE) for details.
