# Contributing to Willow Tools

Thanks for helping make Willow Tools better. This project is a Windows-only
.NET 9 suite: a headless WPF Core process, a WinUI 3 dashboard, and a small
CLI used for smoke tests and automation.

## Prerequisites

- Windows 10 19041 or newer (Windows 11 recommended)
- .NET 9 SDK
- Visual Studio 2022/2025 with the **.NET desktop development** and
  **Windows application development** workloads, or the matching CLI SDKs
- WebView2 Evergreen Runtime
- x64 build target

## Build and run

```powershell
dotnet build WillowTools.sln -p:Platform=x64

# Core (headless desktop engine)
src\WillowTools.Core\bin\x64\Debug\net9.0-windows\WillowTools.Core.exe --background

# Dashboard
src\WillowTools.UI.WinUI\bin\x64\Debug\net9.0-windows10.0.22621.0\WillowTools.UI.WinUI.exe
```

Stop running `WillowTools*` processes before rebuilding: the executables are
locked while they run.

## CLI smoke tests

```powershell
dotnet run --project tools\WillowTools.Cli -p:Platform=x64 -- status
dotnet run --project tools\WillowTools.Cli -p:Platform=x64 -- wallpapers list
dotnet run --project tools\WillowTools.Cli -p:Platform=x64 -- widgets list
dotnet run --project tools\WillowTools.Cli -p:Platform=x64 -- taskbar mode Acrylic
```

The CLI is the fastest way to exercise Core without driving the dashboard.

## Project layout

| Project | Purpose |
| --- | --- |
| `WillowTools.Core` | Headless WPF process: wallpapers, widgets, taskbar, profiles, scheduler, gallery |
| `WillowTools.UI.WinUI` | WinUI 3 dashboard; talks to Core over gRPC named pipes |
| `WillowTools.Grpc.Common` | Protobuf contracts |
| `WillowTools.Grpc.Client` | Typed client used by the dashboard and CLI |
| `WillowTools.Common.Services` | Service interfaces and DTOs (net8.0, no WPF types) |
| `WillowTools.WidgetSDK` | WPF plugin contract for third-party widgets |
| `samples/WillowTools.SampleWidgetPlugin` | Reference widget plugin |
| `tools/WillowTools.Cli` | Command-line test harness |

## Coding guidelines

- Follow the existing style: file-scoped namespaces, nullable enabled,
  implicit usings, XML documentation on public members.
- Warnings are errors except CS1591 (missing XML comment).
- Keep Core and the dashboard decoupled. The dashboard must not reference
  Core types or execute desktop changes directly.
- New user-visible services need: a service interface, a Core implementation,
  DI registration, a gRPC service, a `WillowClient` method, dashboard UI, and
  a CLI command where practical.
- Add `ThemeResource` (not `StaticResource`) for Willow palette brushes so
  light/dark themes keep working.
- Test against a clean desktop: close wallpapers/widgets and reset the
  taskbar when you are done.

## Pull requests

1. Keep changes focused; describe the user-visible effect and any Windows
   build sensitivity.
2. Include screenshots for UI changes.
3. Run `dotnet build WillowTools.sln -p:Platform=x64` before opening the PR.
4. Update `README.md` and the relevant `docs/` page when behavior changes.

## Widget plugins

See [docs/WIDGET_PLUGINS.md](WIDGET_PLUGINS.md) for the plugin contract and a
working sample.

## Reporting bugs

Use GitHub Issues and include:

- Windows build (`winver`)
- WebView2 runtime version
- Steps to reproduce
- Relevant log lines from `%LOCALAPPDATA%\WillowTools\Logs`
