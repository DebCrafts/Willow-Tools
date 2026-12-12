# Willow widget plugins

Willow can host third-party WPF widgets through a tiny plugin contract. A
plugin is a class library that references `WillowTools.WidgetSDK`, implements
`IWidgetPlugin`, and ships a DLL. Willow discovers it at startup and lists it
on the Widgets page alongside the built-in widgets and imported Rainmeter
skins.

The sample in [`samples/WillowTools.SampleWidgetPlugin`](../samples/WillowTools.SampleWidgetPlugin)
is a complete, buildable example.

## Quick start

### 1. Create the project

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <Platforms>x64</Platforms>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="path\to\WillowTools.WidgetSDK\WillowTools.WidgetSDK.csproj" />
  </ItemGroup>
</Project>
```

Publish against the same WPF/runtime generation as Willow (x64, .NET 9
Windows Desktop). Keep the SDK DLL next to Willow's executables or let Visual
Studio copy it from the project reference; the loader resolves it from the
application folder.

### 2. Implement the contract

```csharp
using System.Windows;
using System.Windows.Controls;
using WillowTools.WidgetSDK;

public sealed class HelloPlugin : IWidgetPlugin
{
    public string Id => "hello";
    public string Name => "Hello Willow";
    public string Description => "A friendly first plugin.";
    public string Author => "Your name";
    public double DefaultWidth => 280;
    public double DefaultHeight => 140;

    public FrameworkElement CreateView(WidgetPluginContext context)
    {
        var city = context.GetConfig("city", "the world");
        return new TextBlock
        {
            Text = $"Hello, {city}!",
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display"),
            FontSize = 24,
            Foreground = System.Windows.Media.Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        };
    }
}
```

`CreateView` runs on the WPF UI thread each time the widget opens. Return any
`FrameworkElement`. The host wraps it in the rounded, translucent Willow frame,
so keep the view background transparent or subtle.

### 3. Install the DLL

Copy the built plugin DLL (and any private dependency DLLs) to one of:

- `%LOCALAPPDATA%\WillowTools\Plugins` — per-user, survives reinstalls
- `<Willow install dir>\Plugins` — ships with an installation

Restart Willow Core or the whole app. The log records every loaded plugin:

```
Loaded widget plugin Willow Orbit (orbit) from ...\Plugins\WillowTools.SampleWidgetPlugin.dll
```

The widget then appears in `widgets list` as type `plugin` and can be added
from the Widgets page or CLI:

```powershell
dotnet run --project tools\WillowTools.Cli -p:Platform=x64 -- widgets add plugin-orbit 0
```

## Lifecycle and configuration

- `WidgetPluginContext.WidgetId` is stable for the widget instance
  (`plugin-<your-id>`).
- `Config` contains saved values, including definitions from an applied
  profile. Read it in `CreateView`.
- The view should implement `IDisposable` if it owns timers, media, or event
  subscriptions. Willow disposes the view when the widget closes.
- To persist a setting, call `context.UpdateConfig(newValues)`. Profiles
  capture the resulting dictionary and restore it later.
- Plugins execute inside the Core process with the same privileges as Willow.
  Load only trusted plugins.

## Designing the view

- The host applies a dark glass background, a 20px inner padding, rounded
  corners, and a drop shadow. Do not add a second large background unless
  that is intentional.
- Use `Segoe UI Variable Display` for large numerals and
  `Segoe UI Variable Text` for body copy. Accent: `#8FCBA1`; bright text:
  `#F0F6F1`; muted text: `#93A99A`.
- Widgets are per-monitor and draggable. Keep the layout responsive; avoid
  fixed pixel positions that assume the default size.
- The widget window is click-through-capable. Avoid swallowing mouse input
  unless it is part of the experience.
- Prefer composition-friendly WPF features (brushes, shapes, text). Avoid
  airspace-heavy interop such as WebView2 or Windows Forms controls.

## Packaging tips

- Build `Release`, `x64`, framework-dependent.
- Include a README with your plugin's config keys and screenshots.
- Test on a clean profile: stop Willow, delete the plugin from the Plugins
  folder, and confirm Willow still starts when the DLL is missing.
- A plugin that throws during load is skipped with a warning; a plugin that
  throws during `CreateView` shows a small error card instead of crashing.
