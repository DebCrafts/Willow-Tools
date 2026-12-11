# Willow Tools

A Windows desktop customization suite built with .NET 9, WPF, and WinUI 3. Inspired by Wallpaper Engine and Lively Wallpaper.

## Features

### Live & Static Wallpapers
- **Image wallpapers** — JPEG, PNG, WebP via Windows `IDesktopWallpaper`
- **GIF wallpapers** — Full-screen animated GIFs rendered via WebView2
- **Video wallpapers** — MP4/WebM looping playback with hardware acceleration
- **Web wallpapers** — Interactive HTML/CSS/JS wallpapers (canvas, WebGL, shaders)
- **Solid colors** — Custom hex colors
- Per-monitor configuration with persistence across restarts

### Desktop Widgets
- **Built-in widgets**: Clock, System Monitor, Weather
- **Rainmeter skin import** — Drop a `.ini` file and it renders natively in WPF
- Click-through mode, opacity, layering, draggable positioning
- Layout persists across sessions
- Win+D / Show Desktop survival (behaves like native Rainmeter skins)

### Taskbar Customization
- **Visual modes**: None (default), Clear, Blur, Acrylic, Fluent, Color, Wallpaper
- **Opacity slider** (0–100%)
- **Tint color** (hex)
- **Visibility toggle** (show/hide)
- **Auto-hide** with Explorer restart resilience
- Settings persist and restore on exit

## Architecture

```
┌─────────────────────────────────────────────────────────────┐
│                    WillowTools.UI.WinUI                      │
│  Dark Mica NavigationView shell, green accent, custom title │
│  bar, 5 pages (Home, Wallpapers, Widgets, Taskbar, Settings)│
└─────────────────────┬───────────────────────────────────────┘
                      │ gRPC over named pipes (GrpcDotNetNamedPipes)
                      ▼
┌─────────────────────────────────────────────────────────────┐
│                    WillowTools.Core                          │
│  WPF headless host, WinExe, single-instance mutex           │
│  ┌──────────────┐ ┌─────────────┐ ┌──────────────────────┐  │
│  │ WallpaperEng │ │WidgetHostSvc│ │    TaskbarManager    │  │
│  └──────────────┘ └─────────────┘ └──────────────────────┘  │
│  ┌────────────────────────────────────────────────────────┐  │
│  │          NativeMethods / DesktopWorker                 │  │
│  └────────────────────────────────────────────────────────┘  │
└─────────────────────────────────────────────────────────────┘
```

### Live Wallpaper Rendering (Windows 11 24H2+)
Windows 11 build 26300+ uses a "raised desktop" where `Progman` has `WS_EX_NOREDIRECTIONBITMAP` and `SHELLDLL_DefView` is a layered child. GDI/WPF child windows below `DefView` no longer composite.

**Solution**: All live wallpaper content (image, GIF, video, web) is hosted in **WebView2** child windows parented to `Progman` and inserted **below `SHELLDLL_DefView`** via `SetWindowPos(hwnd, DefView, ...)`. The system `WorkerW` is pushed below our hosts. WebView2 uses DirectComposition flip-model which composites correctly in this topology.

```
Progman (WS_EX_NOREDIRECTIONBITMAP)
├── SHELLDLL_DefView (layered, desktop icons)
├── Willow Live Host 0 (WebView2)  ← inserted here
├── Willow Live Host 1 (WebView2)
└── WorkerW (original wallpaper layer, pushed to bottom)
```

## Requirements

- Windows 10 19041+ / Windows 11
- .NET 9 Runtime
- WebView2 Runtime (Evergreen, installed with the app)
- x64 only

## Building

```powershell
cd E:\Ai-models\Willow-Tools
dotnet build WillowTools.sln -p:Platform=x64
```

## Running

### Dashboard (WinUI 3)
```powershell
src\WillowTools.UI.WinUI\bin\x64\Debug\net9.0-windows10.0.22621.0\WillowTools.UI.WinUI.exe
```

### CLI Smoke Tests
```powershell
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- status
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- wallpapers list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- wallpapers set <id> <monitor>
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets add clock 0
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets import "path\to\skin.ini"
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar mode Acrylic
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar opacity 70
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar color "#8F5F2E"
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar autohide true
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- taskbar reset
```

## Project Structure

```
WillowTools.sln
├── src/
│   ├── WillowTools.Common/          # Shared DTOs, service interfaces
│   ├── WillowTools.Grpc.Common/     # Protobuf definitions
│   ├── WillowTools.Grpc.Client/     # Typed gRPC client (WillowClient)
│   ├── WillowTools.Core/            # Headless WPF host (wallpaper, widgets, taskbar)
│   │   ├── Native/                  # Win32 interop (NativeMethods, DesktopWorker)
│   │   ├── Services/                # WallpaperEngine, WidgetHostService, TaskbarManager
│   │   ├── Wallpaper/               # LiveWallpaperWindow (WebView2 host), WallpaperLibrary
│   │   └── Widgets/                 # Built-in + Rainmeter widgets
│   └── WillowTools.UI.WinUI/        # WinUI 3 dashboard
├── tools/
│   ├── WillowTools.Cli/             # CLI for manual testing
│   ├── capture-desktop.ps1          # Win+D desktop capture
│   └── capture-window.ps1           # Exact-bounds window capture
├── docs/
│   └── screenshots/                 # UI and feature screenshots
└── Directory.Packages.props         # Central package versions
```

## Key Implementation Details

### LiveWallpaperWindow (WebView2 Host)
- Creates an `HwndSource` child of `Progman` (raised desktop) or `WorkerW` (legacy)
- Spawns a shared `CoreWebView2Environment` with `--autoplay-policy=no-user-gesture-required`
- Uses `SetVirtualHostNameToFolderMapping` for local media files (`willow.media`, `willow.web`)
- Single `wallpaper.html` player page handles `type=image|video|color` via query params
- `Pause()` / `Resume()` via injected JS (`window.willowPause/resume`)
- Multi-monitor: one host per monitor, ordered below `DefView`

### Rainmeter Parser
- Parses `[Variables]`, `[Measure*]`, `[Meter*]` sections
- Supports `String` meters with `FontFace`, `FontSize`, `FontColor`, `SolidColor`, `StringAlign`, `Text`
- Dynamic measures: `Time`, `CPU`, `Memory` — refreshed every second
- `RecommendedWidth`/`RecommendedHeight` calculated from meter bounds with font-size fallback for missing `H`

### TaskbarManager
- `SetWindowCompositionAttribute` (WCA_ACCENT_POLICY) for Blur/Acrylic/Fluent
- `DWMWA_SYSTEMBACKDROP_TYPE` (Mica/Acrylic) on Windows 11
- `SetLayeredWindowAttributes` for Color mode + opacity
- `FindWindow("Shell_TrayWnd")` + `ShowWindow` for hide/show
- `ITaskbarList2::SetAutoHide` for auto-hide
- Polls Explorer restart and reapplies settings

## Screenshots

| Feature | Screenshot |
|---------|------------|
| Dashboard Home | ![Home](docs/screenshots/home.png) |
| Wallpapers Page | ![Wallpapers](docs/screenshots/wallpapers.png) |
| Widgets Page | ![Widgets](docs/screenshots/widgets.png) |
| Taskbar Page | ![Taskbar](docs/screenshots/taskbar.png) |
| Settings Page | ![Settings](docs/screenshots/settings.png) |
| Static Image Wallpaper | ![Image](docs/screenshots/wallpaper-image.png) |
| GIF Wallpaper | ![GIF](docs/screenshots/wallpaper-gif-fixed.png) |
| Video Wallpaper | ![Video](docs/screenshots/wallpaper-video-fixed.png) |
| Web Wallpaper | ![Web](docs/screenshots/wallpaper-web-fixed.png) |
| Widgets on Desktop | ![Widgets](docs/screenshots/widgets-live.png) |
| Rainmeter Widget | ![Rainmeter](docs/screenshots/widgets-rainmeter.png) |
| Taskbar Acrylic | ![Acrylic](docs/screenshots/taskbar-acrylic.png) |
| Taskbar Fluent | ![Fluent](docs/screenshots/taskbar-fluent.png) |
| Taskbar Opacity + Tint | ![Opacity](docs/screenshots/taskbar-opacity-tint.png) |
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
- [x] WinUI 3 dashboard with 5 pages
- [ ] Package as MSIX / Windows App SDK
- [ ] Web wallpaper gallery (online browse/install)
- [ ] Widget gallery (online browse/install)
- [ ] Per-monitor taskbar settings
- [ ] Audio visualizer wallpaper type
- [ ] Plugin SDK for custom widget types

## License

MIT License — see [LICENSE](LICENSE) for details.