using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using Microsoft.Extensions.Logging;
using WillowTools.Common.Services;
using WillowTools.Core.Native;
using WillowTools.Core.Widgets;
using WillowTools.Core.Widgets.Rainmeter;
using WillowTools.WidgetSDK;

namespace WillowTools.Core.Services;

public class WidgetHostService : IWidgetHostService
{
    private readonly Dictionary<string, WidgetInfo> _widgets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WidgetWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IWidgetPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _closing = new(StringComparer.OrdinalIgnoreCase);
    private readonly ISettingsService _settingsService;
    private readonly ILogger<WidgetHostService> _logger;
    private readonly string _layoutPath;
    private readonly string _skinsPath;
    private readonly string _rainmeterRoot;
    private readonly string _pluginRoot;
    private bool _initialized;

    public event EventHandler<WidgetUpdateEventArgs>? WidgetUpdated;

    public WidgetHostService(ISettingsService settingsService, ILogger<WidgetHostService> logger)
    {
        _settingsService = settingsService;
        _logger = logger;

        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WillowTools");

        Directory.CreateDirectory(appData);
        _layoutPath = Path.Combine(appData, "widgets.json");
        _skinsPath = Path.Combine(appData, "rainmeter-skins.json");
        _rainmeterRoot = Path.Combine(appData, "Rainmeter");
        _pluginRoot = Path.Combine(appData, "Plugins");
        Directory.CreateDirectory(_rainmeterRoot);
        Directory.CreateDirectory(_pluginRoot);

        RegisterBuiltInWidgets();
        LoadPluginWidgets();
        LoadImportedSkins();
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        try
        {
            if (!File.Exists(_layoutPath))
            {
                return;
            }

            var json = await File.ReadAllTextAsync(_layoutPath);
            var entries = JsonSerializer.Deserialize<List<WidgetLayoutEntry>>(json);
            if (entries == null)
            {
                return;
            }

            foreach (var entry in entries)
            {
                if (!_widgets.TryGetValue(entry.Id, out var definition))
                {
                    continue;
                }

                var widget = definition with
                {
                    MonitorIndex = entry.MonitorIndex,
                    X = entry.X,
                    Y = entry.Y,
                    Width = entry.Width > 0 ? entry.Width : definition.Width,
                    Height = entry.Height > 0 ? entry.Height : definition.Height,
                    Opacity = entry.Opacity <= 0 ? 1 : entry.Opacity,
                    Layer = entry.Layer,
                    ClickThrough = entry.ClickThrough,
                    Locked = entry.Locked,
                    IsActive = true
                };

                _widgets[entry.Id] = widget;
                await OpenWindowAsync(widget, persist: false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not restore widgets from the previous session");
        }
    }

    public Task<IReadOnlyList<WidgetInfo>> GetWidgetsAsync()
    {
        return Task.FromResult<IReadOnlyList<WidgetInfo>>(_widgets.Values.ToList().AsReadOnly());
    }

    public async Task<OperationResult> LoadWidgetAsync(
        string widgetId,
        int monitorIndex,
        double x,
        double y,
        double width,
        double height,
        IReadOnlyDictionary<string, string>? config = null,
        bool autoPlace = true)
    {
        if (!_widgets.TryGetValue(widgetId, out var definition))
        {
            return OperationResult.Fail($"Widget not found: {widgetId}");
        }

        try
        {
            if (_windows.ContainsKey(widgetId))
            {
                await UnloadWidgetAsync(widgetId);
            }

            var mergedConfig = new Dictionary<string, string>(definition.Config, StringComparer.OrdinalIgnoreCase);
            if (config != null)
            {
                foreach (var (key, value) in config)
                {
                    mergedConfig[key] = value;
                }
            }

            var monitors = await GetMonitorBoundsAsync(monitorIndex);
            var size = GetDefaultSize(definition);
            var finalWidth = width > 0 ? width : size.Width;
            var finalHeight = height > 0 ? height : size.Height;

            var margin = 36.0;
            var top = monitors.Y + 72;
            var bottom = monitors.Y + monitors.Height - 24;
            var finalX = x;
            var finalY = y;

            if (autoPlace)
            {
                finalX = monitors.X + monitors.Width - finalWidth - margin;
                finalY = top;

                var activeOnMonitor = _widgets.Values
                    .Where(w => w.IsActive && w.MonitorIndex == Math.Max(0, monitorIndex))
                    .OrderBy(w => w.Y)
                    .ToList();

                // Stack new widgets top-down in the right column, wrapping to a
                // new column to the left when the stack would run past the
                // work area (for example when the third widget would sit under
                // the taskbar on a short display).
                var columnRight = monitors.X + monitors.Width - margin;
                while (true)
                {
                    var candidateX = columnRight - finalWidth;
                    var stackY = top;
                    foreach (var active in activeOnMonitor)
                    {
                        if (Math.Abs(active.X - candidateX) < 24 && active.Y < stackY + finalHeight)
                        {
                            stackY = Math.Max(stackY, active.Y + active.Height + 12);
                        }
                    }

                    if (stackY + finalHeight <= bottom || candidateX <= monitors.X)
                    {
                        finalX = candidateX;
                        finalY = stackY;
                        break;
                    }

                    columnRight -= finalWidth + 12;
                }
            }

            var widget = definition with
            {
                MonitorIndex = Math.Max(0, monitorIndex),
                X = finalX,
                Y = finalY,
                Width = finalWidth,
                Height = finalHeight,
                IsActive = true,
                Config = mergedConfig
            };

            _widgets[widgetId] = widget;
            await OpenWindowAsync(widget, persist: true);
            WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widgetId, WidgetUpdateType.Loaded, widget));
            return OperationResult.Ok($"{widget.Name} added to the desktop");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load widget {WidgetId}", widgetId);
            return OperationResult.Fail(ex.Message);
        }
    }

    public async Task<OperationResult> UnloadWidgetAsync(string widgetId)
    {
        if (!_widgets.TryGetValue(widgetId, out var widget))
        {
            return OperationResult.Fail($"Widget not found: {widgetId}");
        }

        try
        {
            if (_windows.Remove(widgetId, out var window))
            {
                _closing.Add(widgetId);
                await InvokeOnUiAsync(() => window.Close());
            }

            var unloaded = widget with { IsActive = false };
            _widgets[widgetId] = unloaded;
            PersistLayout();
            WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widgetId, WidgetUpdateType.Unloaded, unloaded));
            return OperationResult.Ok($"{widget.Name} removed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to unload widget {WidgetId}", widgetId);
            return OperationResult.Fail(ex.Message);
        }
    }

    public Task<OperationResult> UpdateWidgetConfigAsync(string widgetId, IReadOnlyDictionary<string, string> config)
    {
        if (!_widgets.TryGetValue(widgetId, out var widget))
        {
            return Task.FromResult(OperationResult.Fail($"Widget not found: {widgetId}"));
        }

        var merged = new Dictionary<string, string>(widget.Config, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in config)
        {
            merged[key] = value;
        }

        var updated = widget with { Config = merged };
        _widgets[widgetId] = updated;
        WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widgetId, WidgetUpdateType.ConfigChanged, updated));
        return Task.FromResult(OperationResult.Ok($"{widget.Name} config updated"));
    }

    public async Task<OperationResult> SetWidgetLockedAsync(string widgetId, bool locked)
    {
        if (!_widgets.TryGetValue(widgetId, out var widget))
        {
            return OperationResult.Fail($"Widget not found: {widgetId}");
        }

        var updated = widget with { Locked = locked };
        _widgets[widgetId] = updated;

        if (_windows.TryGetValue(widgetId, out var window))
        {
            await InvokeOnUiAsync(() => window.SetLocked(locked, notify: false));
        }

        PersistLayout();
        WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widgetId, WidgetUpdateType.LockChanged, updated));
        return OperationResult.Ok(locked
            ? $"{widget.Name} position locked"
            : $"{widget.Name} position unlocked");
    }

    public Task<OperationResult> ImportRainmeterSkinAsync(string skinPath, string destinationFolder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(skinPath))
            {
                return Task.FromResult(OperationResult.Fail("Choose a Rainmeter .ini file or skin folder."));
            }

            string sourceFolder;
            string? preferredIni = null;
            if (File.Exists(skinPath))
            {
                if (!skinPath.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(OperationResult.Fail("The selected file is not a Rainmeter .ini file."));
                }

                sourceFolder = Path.GetDirectoryName(skinPath)!;
                preferredIni = skinPath;
            }
            else if (Directory.Exists(skinPath))
            {
                sourceFolder = skinPath;
            }
            else
            {
                return Task.FromResult(OperationResult.Fail("The skin path does not exist."));
            }

            var folderName = new DirectoryInfo(sourceFolder).Name;
            var targetRoot = string.IsNullOrWhiteSpace(destinationFolder) ? _rainmeterRoot : destinationFolder;
            var targetFolder = Path.Combine(targetRoot, folderName);
            if (!Directory.Exists(targetFolder))
            {
                CopyDirectory(sourceFolder, targetFolder);
            }

            var iniPath = preferredIni != null
                ? Path.Combine(targetFolder, Path.GetFileName(preferredIni))
                : Directory.EnumerateFiles(targetFolder, "*.ini", SearchOption.AllDirectories).FirstOrDefault();

            if (iniPath == null || !File.Exists(iniPath))
            {
                return Task.FromResult(OperationResult.Fail("No .ini file was found in that skin folder."));
            }

            var skin = RainmeterSkin.Load(iniPath);
            var id = "rainmeter-" + Slugify(skin.Name);
            if (_widgets.ContainsKey(id))
            {
                id += "-" + Convert.ToHexString(Guid.NewGuid().ToByteArray())[..4].ToLowerInvariant();
            }

            var widget = new WidgetInfo
            {
                Id = id,
                Name = skin.Name,
                Type = "rainmeter",
                Path = iniPath,
                Width = Math.Clamp(skin.RecommendedWidth + 40, 160, 1200),
                Height = Math.Clamp(skin.RecommendedHeight + 36, 80, 900),
                Config = new Dictionary<string, string>
                {
                    ["description"] = string.IsNullOrWhiteSpace(skin.Author)
                        ? "Imported Rainmeter skin"
                        : $"Rainmeter skin by {skin.Author}",
                    ["skin"] = iniPath
                }
            };

            _widgets[id] = widget;
            PersistImportedSkins();
            return Task.FromResult(OperationResult.Ok($"Imported {skin.Name}. You can add it to the desktop now."));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import Rainmeter skin {Path}", skinPath);
            return Task.FromResult(OperationResult.Fail(ex.Message));
        }
    }

    private async Task OpenWindowAsync(WidgetInfo widget, bool persist)
    {
        await InvokeOnUiAsync(() =>
        {
            var content = CreateContent(widget);
            if (content == null)
            {
                throw new InvalidOperationException($"No renderer is available for widget {widget.Id}.");
            }

            var window = new WidgetWindow(widget, content, OnWidgetMoved, OnWidgetLockChanged, OnWidgetClosed);
            _windows[widget.Id] = window;
            window.Show();
        });

        if (persist)
        {
            PersistLayout();
        }
    }

    private FrameworkElement? CreateContent(WidgetInfo widget)
    {
        if (_plugins.TryGetValue(widget.Id, out var plugin))
        {
            try
            {
                return plugin.CreateView(new WidgetPluginContext
                {
                    WidgetId = widget.Id,
                    Config = widget.Config
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Widget plugin {Plugin} failed to create its view", plugin.Id);
                return new TextBlock
                {
                    Text = $"{plugin.Name} could not start.",
                    Foreground = System.Windows.Media.Brushes.White,
                    TextWrapping = TextWrapping.Wrap
                };
            }
        }

        switch (widget.Id.ToLowerInvariant())
        {
            case "clock":
                return new ClockWidgetView();
            case "system-monitor":
                return new SystemMonitorWidgetView();
            case "weather":
                return new WeatherWidgetView(widget.Config);
        }

        if (widget.Type.Equals("rainmeter", StringComparison.OrdinalIgnoreCase) && File.Exists(widget.Path))
        {
            try
            {
                return new RainmeterWidgetView(widget.Path);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not render Rainmeter skin {Path}", widget.Path);
                return new TextBlock
                {
                    Text = "This Rainmeter skin could not be rendered.",
                    Foreground = System.Windows.Media.Brushes.White,
                    TextWrapping = TextWrapping.Wrap
                };
            }
        }

        return null;
    }

    private void OnWidgetMoved(WidgetInfo widget, double x, double y)
    {
        if (!_widgets.TryGetValue(widget.Id, out var current) || current.Locked)
        {
            return;
        }

        var updated = current with { X = x, Y = y };
        _widgets[widget.Id] = updated;
        PersistLayout();
        WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widget.Id, WidgetUpdateType.PositionChanged, updated));
    }

    private void OnWidgetLockChanged(WidgetInfo widget, bool locked)
    {
        if (!_widgets.TryGetValue(widget.Id, out var current))
        {
            return;
        }

        var updated = current with { Locked = locked };
        _widgets[widget.Id] = updated;
        PersistLayout();
        WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widget.Id, WidgetUpdateType.LockChanged, updated));
    }

    private void OnWidgetClosed(WidgetInfo widget)
    {
        if (_closing.Remove(widget.Id))
        {
            return;
        }

        _windows.Remove(widget.Id);
        if (_widgets.TryGetValue(widget.Id, out var current))
        {
            var unloaded = current with { IsActive = false };
            _widgets[widget.Id] = unloaded;
            PersistLayout();
            WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widget.Id, WidgetUpdateType.Unloaded, unloaded));
        }
    }

    private (double Width, double Height) GetDefaultSize(WidgetInfo widget)
    {
        return widget.Id.ToLowerInvariant() switch
        {
            "clock" => (300, 168),
            "system-monitor" => (300, 262),
            "weather" => (300, 238),
            _ => (widget.Width > 0 ? widget.Width : 320, widget.Height > 0 ? widget.Height : 200)
        };
    }

    private async Task<(double X, double Y, double Width, double Height)> GetMonitorBoundsAsync(int monitorIndex)
    {
        var monitors = await _settingsService.GetSettingsAsync();
        _ = monitors; // settings are read for future per-monitor widget rules

        var screens = Screen.AllScreens;
        if (screens.Length == 0)
        {
            return (0, 0, 1920, 1080);
        }

        var screen = screens[Math.Clamp(monitorIndex, 0, screens.Length - 1)];
        var dpi = 96.0;
        try
        {
            var point = new NativeMethods.POINT
            {
                X = screen.Bounds.X + screen.Bounds.Width / 2,
                Y = screen.Bounds.Y + screen.Bounds.Height / 2
            };
            var monitor = NativeMethods.MonitorFromPoint(point, 2);
            if (NativeMethods.GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0)
            {
                dpi = dpiX;
            }
        }
        catch
        {
            // ignored
        }

        var scale = dpi / 96.0;
        var work = screen.WorkingArea;
        return (work.X / scale, work.Y / scale, work.Width / scale, work.Height / scale);
    }

    /// <summary>
    /// Discovers widget plugins in <c>%LOCALAPPDATA%\WillowTools\Plugins</c>
    /// and in the application's own Plugins folder. Each DLL is loaded into
    /// the default load context and every concrete <see cref="IWidgetPlugin"/>
    /// becomes a widget in the normal library.
    /// </summary>
    private void LoadPluginWidgets()
    {
        var roots = new[]
        {
            _pluginRoot,
            Path.Combine(AppContext.BaseDirectory, "Plugins")
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var dll in Directory.EnumerateFiles(root, "*.dll", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(dll);
                if (!seen.Add(fileName))
                {
                    continue;
                }

                try
                {
                    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(dll));
                    foreach (var type in assembly.GetTypes())
                    {
                        if (!typeof(IWidgetPlugin).IsAssignableFrom(type) ||
                            type.IsAbstract ||
                            type.IsInterface ||
                            type.GetConstructor(Type.EmptyTypes) == null)
                        {
                            continue;
                        }

                        if (Activator.CreateInstance(type) is not IWidgetPlugin plugin)
                        {
                            continue;
                        }

                        var slug = Slugify(string.IsNullOrWhiteSpace(plugin.Id) ? plugin.Name : plugin.Id);
                        if (slug.Length == 0)
                        {
                            continue;
                        }

                        var widgetId = "plugin-" + slug;
                        if (_widgets.ContainsKey(widgetId))
                        {
                            widgetId += "-" + Convert.ToHexString(Guid.NewGuid().ToByteArray())[..4].ToLowerInvariant();
                        }

                        _plugins[widgetId] = plugin;
                        _widgets[widgetId] = new WidgetInfo
                        {
                            Id = widgetId,
                            Name = plugin.Name,
                            Type = "plugin",
                            Path = dll,
                            Width = plugin.DefaultWidth > 0 ? plugin.DefaultWidth : 320,
                            Height = plugin.DefaultHeight > 0 ? plugin.DefaultHeight : 200,
                            Config = new Dictionary<string, string>
                            {
                                ["description"] = string.IsNullOrWhiteSpace(plugin.Author)
                                    ? plugin.Description
                                    : $"{plugin.Description} · by {plugin.Author}",
                                ["plugin"] = dll,
                                ["pluginId"] = plugin.Id
                            }
                        };

                        _logger.LogInformation("Loaded widget plugin {Name} ({Id}) from {Path}", plugin.Name, plugin.Id, dll);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not load widget plugin assembly {Path}", dll);
                }
            }
        }
    }

    private void RegisterBuiltInWidgets()
    {
        _widgets["clock"] = new WidgetInfo
        {
            Id = "clock",
            Name = "Clock",
            Type = "native",
            Path = "builtin:clock",
            Width = 300,
            Height = 168,
            Config = new Dictionary<string, string> { ["description"] = "A calm time and date display." }
        };

        _widgets["system-monitor"] = new WidgetInfo
        {
            Id = "system-monitor",
            Name = "System Monitor",
            Type = "native",
            Path = "builtin:system-monitor",
            Width = 300,
            Height = 262,
            Config = new Dictionary<string, string> { ["description"] = "CPU, memory and storage at a glance." }
        };

        _widgets["weather"] = new WidgetInfo
        {
            Id = "weather",
            Name = "Weather",
            Type = "native",
            Path = "builtin:weather",
            Width = 300,
            Height = 238,
            Config = new Dictionary<string, string>
            {
                ["description"] = "Live conditions from wttr.in.",
                ["city"] = "London"
            }
        };
    }

    private void LoadImportedSkins()
    {
        try
        {
            if (!File.Exists(_skinsPath))
            {
                return;
            }

            var json = File.ReadAllText(_skinsPath);
            var skins = JsonSerializer.Deserialize<List<ImportedSkin>>(json);
            if (skins == null)
            {
                return;
            }

            foreach (var skin in skins)
            {
                if (!File.Exists(skin.Path))
                {
                    continue;
                }

                _widgets[skin.Id] = new WidgetInfo
                {
                    Id = skin.Id,
                    Name = skin.Name,
                    Type = "rainmeter",
                    Path = skin.Path,
                    Width = skin.Width,
                    Height = skin.Height,
                    Config = new Dictionary<string, string>
                    {
                        ["description"] = skin.Description,
                        ["skin"] = skin.Path
                    }
                };
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load imported Rainmeter skins");
        }
    }

    private void PersistImportedSkins()
    {
        try
        {
            var skins = _widgets.Values
                .Where(w => w.Type.Equals("rainmeter", StringComparison.OrdinalIgnoreCase))
                .Select(w => new ImportedSkin
                {
                    Id = w.Id,
                    Name = w.Name,
                    Path = w.Path,
                    Width = w.Width,
                    Height = w.Height,
                    Description = w.Config.TryGetValue("description", out var description) ? description : string.Empty
                })
                .ToList();

            File.WriteAllText(_skinsPath, JsonSerializer.Serialize(skins, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist imported Rainmeter skins");
        }
    }

    private void PersistLayout()
    {
        try
        {
            var entries = _widgets.Values
                .Where(w => w.IsActive)
                .Select(w => new WidgetLayoutEntry
                {
                    Id = w.Id,
                    MonitorIndex = w.MonitorIndex,
                    X = w.X,
                    Y = w.Y,
                    Width = w.Width,
                    Height = w.Height,
                    Opacity = w.Opacity,
                    Layer = w.Layer,
                    ClickThrough = w.ClickThrough,
                    Locked = w.Locked
                })
                .ToList();

            File.WriteAllText(_layoutPath, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist widget layout");
        }
    }

    private Task InvokeOnUiAsync(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.CheckAccess()
            ? RunDirect(action)
            : dispatcher.InvokeAsync(action).Task;
    }

    private static Task RunDirect(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var destination = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: false);
        }
    }

    private static string Slugify(string name)
    {
        var cleaned = new string(name.ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray());
        while (cleaned.Contains("--", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("--", "-", StringComparison.Ordinal);
        }

        return cleaned.Trim('-');
    }

    private sealed class WidgetLayoutEntry
    {
        public string Id { get; set; } = string.Empty;
        public int MonitorIndex { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double Opacity { get; set; } = 1;
        public int Layer { get; set; } = 1;
        public bool ClickThrough { get; set; }
        public bool Locked { get; set; }
    }

    private sealed class ImportedSkin
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public double Width { get; set; }
        public double Height { get; set; }
        public string Description { get; set; } = string.Empty;
    }
}
