# Contributing to Willow Tools

Thanks for helping improve Willow Tools. The project is a Windows-only .NET 9 suite: a WPF Core process, a WinUI 3 dashboard, a CLI, and a widget plugin SDK.

## Prerequisites

- Windows 10 build 19041+ or Windows 11 (x64)
- .NET 9 SDK
- Visual Studio 2022/2025 with the **.NET desktop development** and **Windows application development** workloads, or the matching SDKs
- WebView2 Evergreen Runtime

## Build and run

```powershell
dotnet build WillowTools.sln -p:Platform=x64

# Dashboard (starts Core automatically)
src\WillowTools.UI.WinUI\bin\x64\Debug\net9.0-windows10.0.22621.0\WillowTools.UI.WinUI.exe

# Optional standalone Core
src\WillowTools.Core\bin\x64\Debug\net9.0-windows\WillowTools.Core.exe --background
```

Stop running `WillowTools*` processes before rebuilding: executables are locked while they run. Warnings are treated as errors.

## Checks and manual testing

```powershell
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- status
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- widgets list
dotnet run --project tools\WillowTools.Cli -c Debug -p:Platform=x64 -- wallpapers list
```

- Verify the dashboard starts, connects to Core, and all seven pages load.
- For widget or skin changes, test built-in widgets, imported Rainmeter skins, and the sample plugin.
- Back up `%LOCALAPPDATA%\WillowTools\widgets.json` and `rainmeter-skins.json` before tests that may rewrite layout or library data, and restore them afterward. Test destructive actions only on copies of skins; never modify a user's real skin library.
- Test with a clean desktop when finished: close wallpapers/widgets and restore the taskbar.

## Architecture rules

- Keep the dashboard a thin client. The UI must not reference Core types or perform desktop changes directly.
- New user-visible services need the full path: service interface, Core implementation, DI registration, gRPC service, `WillowClient` method, dashboard UI, and CLI command where practical.
- Rainmeter skin logic belongs in `Widgets/Engine/`. The transparent host lives in `SkinWindow`/`SkinSurface`; built-in and plugin widgets use `WidgetWindow`.
- Preserve security boundaries in package import and skin loading, including archive path validation and keeping generated/imported files inside their intended directories.
- Follow existing style: file-scoped namespaces, nullable enabled, implicit usings, and XML docs on public members.
- Use dynamic/theme resources for dashboard palette brushes so light and dark themes keep working.

## Pull requests

1. Keep changes focused and describe the user-visible effect.
2. Include screenshots or a short recording for UI changes.
3. Run `dotnet build WillowTools.sln -p:Platform=x64` and relevant manual checks.
4. Update `README.md`, `docs/WIDGET_PLUGINS.md`, or other relevant docs when behavior changes.
5. Do not commit build output or personal data from `%LOCALAPPDATA%\WillowTools`.

## Widget plugins

See [docs/WIDGET_PLUGINS.md](docs/WIDGET_PLUGINS.md) and the working sample under `samples/WillowTools.SampleWidgetPlugin`.

## Reporting bugs

Open a GitHub issue with:

- Windows version/build (`winver`)
- WebView2 Runtime version
- Steps to reproduce
- Relevant log lines from `%LOCALAPPDATA%\WillowTools\Logs`

Report security vulnerabilities privately as described in [SECURITY.md](SECURITY.md).
