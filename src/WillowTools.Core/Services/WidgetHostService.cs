using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using Microsoft.Extensions.Logging;
using WillowTools.Common.Services;
using WillowTools.Core.Native;
using WillowTools.Core.Storage;
using WillowTools.Core.Widgets;
using WillowTools.Core.Widgets.Engine;
using WillowTools.WidgetSDK;

namespace WillowTools.Core.Services;

public class WidgetHostService : IWidgetHostService, IDisposable
{
    private readonly ConcurrentDictionary<string, WidgetInfo> _widgets = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, WidgetWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SkinWindow> _skinWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IWidgetPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _closing = new(StringComparer.OrdinalIgnoreCase);
    private readonly ISettingsService _settingsService;
    private readonly ILogger<WidgetHostService> _logger;
    private readonly JsonStore<List<WidgetLayoutEntry>> _layoutStore;
    private readonly JsonStore<List<ImportedSkin>> _skinsStore;
    private readonly string _rainmeterRoot;
    private readonly string _pluginRoot;
    private readonly System.Threading.Timer _layoutPersistTimer;
    private readonly DesktopVisibilityManager _visibilityManager = new();
    private readonly SkinWindowCallbacks _skinCallbacks;
    private readonly object _layoutDirtyLock = new();
    private readonly object _layoutPersistLock = new();
    private bool _layoutDirty;
    private bool _initialized;
    private volatile bool _disposed;

    public event EventHandler<WidgetUpdateEventArgs>? WidgetUpdated;

    public WidgetHostService(ISettingsService settingsService, ILogger<WidgetHostService> logger)
    {
        _settingsService = settingsService;
        _logger = logger;

        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WillowTools");

        Directory.CreateDirectory(appData);
        _layoutStore = new JsonStore<List<WidgetLayoutEntry>>(
            Path.Combine(appData, "widgets.json"),
            onLoadError: ex => _logger.LogWarning(ex, "Could not restore widgets from the previous session"),
            onSaveError: ex => _logger.LogWarning(ex, "Could not persist widget layout"));
        _skinsStore = new JsonStore<List<ImportedSkin>>(
            Path.Combine(appData, "rainmeter-skins.json"),
            onLoadError: ex => _logger.LogWarning(ex, "Could not load imported Rainmeter skins"),
            onSaveError: ex => _logger.LogWarning(ex, "Could not persist imported Rainmeter skins"));
        _rainmeterRoot = Path.Combine(appData, "Rainmeter");
        _pluginRoot = Path.Combine(appData, "Plugins");
        Directory.CreateDirectory(_rainmeterRoot);
        Directory.CreateDirectory(_pluginRoot);

        _skinCallbacks = new SkinWindowCallbacks
        {
            Moved = OnWidgetMoved,
            LockChanged = OnWidgetLockChanged,
            Closed = OnWidgetClosed,
            Refresh = OnSkinRefreshRequested,
            RefreshAll = OnRefreshAllSkinsRequested,
            ActivateConfig = OnActivateConfigRequested,
            DeactivateConfig = OnDeactivateConfigRequested,
            ToggleConfig = OnToggleConfigRequested,
            OpenWidgetsManager = OnOpenWidgetsManagerRequested
        };

        RegisterBuiltInWidgets();

        // Persist layout every 2 seconds when dirty (batched, not per-drag)
        _layoutPersistTimer = new System.Threading.Timer(_ => TryPersistLayout(), null, Timeout.InfiniteTimeSpan, TimeSpan.FromSeconds(2));
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        // Load plugins and skins in parallel on background threads
        await Task.WhenAll(
            Task.Run(LoadPluginWidgets),
            Task.Run(LoadImportedSkins)).ConfigureAwait(false);

        // Restore layout after plugins/skins are loaded
        List<WidgetLayoutEntry> entries;
        try
        {
            entries = _layoutStore.Load(new List<WidgetLayoutEntry>());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not restore widgets from the previous session");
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
                Width = IsRainmeterWidget(definition) && definition.Width > 0
                    ? definition.Width
                    : entry.Width > 0 ? entry.Width : definition.Width,
                Height = IsRainmeterWidget(definition) && definition.Height > 0
                    ? definition.Height
                    : entry.Height > 0 ? entry.Height : definition.Height,
                Opacity = entry.Opacity <= 0 ? 1 : entry.Opacity,
                Layer = entry.Layer,
                ClickThrough = entry.ClickThrough,
                Locked = entry.Locked,
                IsActive = true
            };

            _widgets[entry.Id] = widget;
            try
            {
                await OpenWindowAsync(widget, persist: false).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not restore widget {WidgetId}", entry.Id);
                var unloaded = widget with { IsActive = false };
                _widgets[entry.Id] = unloaded;
            }
        }
    }

    public Task<IReadOnlyList<WidgetInfo>> GetWidgetsAsync()
    {
        // Return a snapshot without allocating a new list each time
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
            if (_windows.ContainsKey(widgetId) || _skinWindows.ContainsKey(widgetId))
            {
                await UnloadWidgetAsync(widgetId).ConfigureAwait(false);
            }

            var mergedConfig = new Dictionary<string, string>(definition.Config, StringComparer.OrdinalIgnoreCase);
            if (config != null)
            {
                foreach (var (key, value) in config)
                {
                    mergedConfig[key] = value;
                }
            }

            var monitors = await GetMonitorBoundsAsync(monitorIndex).ConfigureAwait(false);
            var size = GetDefaultSize(definition);
            var finalWidth = width > 0 ? width : size.Width;
            var finalHeight = height > 0 ? height : size.Height;

            if (IsRainmeterWidget(definition))
            {
                finalWidth = definition.Width > 0 ? definition.Width : finalWidth;
                finalHeight = definition.Height > 0 ? definition.Height : finalHeight;
            }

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
            await OpenWindowAsync(widget, persist: true).ConfigureAwait(false);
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
            if (_skinWindows.TryRemove(widgetId, out var skinWindow))
            {
                _closing[widgetId] = 0;
                try
                {
                    await InvokeOnUiAsync(() =>
                    {
                        if (!skinWindow.IsClosed)
                        {
                            skinWindow.Close();
                        }
                    }).ConfigureAwait(false);
                }
                finally
                {
                    _closing.TryRemove(widgetId, out _);
                }
            }

            if (_windows.TryRemove(widgetId, out var window))
            {
                _closing[widgetId] = 0;
                try
                {
                    await InvokeOnUiAsync(() =>
                    {
                        if (!window.IsClosed)
                        {
                            window.Close();
                        }
                    }).ConfigureAwait(false);
                }
                finally
                {
                    _closing.TryRemove(widgetId, out _);
                }
            }

            var unloaded = widget with { IsActive = false };
            _widgets[widgetId] = unloaded;
            MarkLayoutDirty();
            WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widgetId, WidgetUpdateType.Unloaded, unloaded));
            return OperationResult.Ok($"{widget.Name} removed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to unload widget {WidgetId}", widgetId);
            return OperationResult.Fail(ex.Message);
        }
    }

    public async Task<OperationResult> DeleteWidgetAsync(string widgetId)
    {
        if (!_widgets.TryGetValue(widgetId, out var widget))
        {
            return OperationResult.Fail("That widget is no longer available.");
        }

        if (!widget.Type.Equals("rainmeter", StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Fail("Only imported Rainmeter skins can be deleted.");
        }

        try
        {
            if (widget.IsActive)
            {
                await UnloadWidgetAsync(widgetId).ConfigureAwait(false);
            }

            _widgets.TryRemove(widgetId, out _);
            PersistImportedSkins(); // skins are fewer, persist immediately
            MarkLayoutDirty();

            var folder = widget.Config.TryGetValue("skinRoot", out var skinRoot) &&
                         !string.IsNullOrWhiteSpace(skinRoot)
                ? skinRoot
                : Path.GetDirectoryName(widget.Path);
            if (!string.IsNullOrWhiteSpace(folder))
            {
                var root = Path.GetFullPath(_rainmeterRoot)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                    Path.DirectorySeparatorChar;
                var fullFolder = Path.GetFullPath(folder);
                var folderPrefix = fullFolder
                                       .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                                   Path.DirectorySeparatorChar;
                var shared = _widgets.Values.Any(other =>
                    !string.IsNullOrWhiteSpace(other.Path) &&
                    (Path.GetFullPath(other.Path).StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase) ||
                     (other.Config.TryGetValue("skinRoot", out var otherRoot) &&
                      !string.IsNullOrWhiteSpace(otherRoot) &&
                      string.Equals(
                          Path.GetFullPath(otherRoot),
                          fullFolder,
                          StringComparison.OrdinalIgnoreCase))));
                if (!shared &&
                    fullFolder.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(fullFolder))
                {
                    try
                    {
                        Directory.Delete(fullFolder, true);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Could not remove the skin folder {Folder}", fullFolder);
                    }
                }
            }

            WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(
                widgetId,
                WidgetUpdateType.Unloaded,
                widget with { IsActive = false }));

            return OperationResult.Ok($"{widget.Name} deleted");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete widget {WidgetId}", widgetId);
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

        // Persist config changes (for rainmeter skins, this updates the description etc.)
        if (widget.Type.Equals("rainmeter", StringComparison.OrdinalIgnoreCase))
        {
            PersistImportedSkins();
        }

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

        if (_skinWindows.TryGetValue(widgetId, out var skinWindow))
        {
            await InvokeOnUiAsync(() => skinWindow.SetLocked(locked, notify: false)).ConfigureAwait(false);
        }
        else if (_windows.TryGetValue(widgetId, out var window))
        {
            await InvokeOnUiAsync(() => window.SetLocked(locked, notify: false)).ConfigureAwait(false);
        }

        MarkLayoutDirty();
        WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widgetId, WidgetUpdateType.LockChanged, updated));
        return OperationResult.Ok(locked
            ? $"{widget.Name} position locked"
            : $"{widget.Name} position unlocked");
    }

    public Task<OperationResult> ImportRainmeterSkinAsync(string skinPath, string destinationFolder)
    {
        // Offload to background thread
        return Task.Run(() => ImportRainmeterSkinCore(skinPath, destinationFolder));
    }

    private OperationResult ImportRainmeterSkinCore(string skinPath, string destinationFolder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(skinPath))
            {
                return OperationResult.Fail("Choose a Rainmeter .rmskin package, .ini file or skin folder.");
            }

            skinPath = skinPath.Trim().Trim('"');
            var targetRoot = string.IsNullOrWhiteSpace(destinationFolder) ? _rainmeterRoot : destinationFolder;

            if (File.Exists(skinPath) && SkinInstaller.IsPackage(skinPath))
            {
                return ImportRainmeterPackage(skinPath, targetRoot);
            }

            string sourceFolder;
            string? preferredIni = null;
            if (File.Exists(skinPath))
            {
                if (!skinPath.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                {
                    return OperationResult.Fail("The selected file is not a Rainmeter .ini file or .rmskin package.");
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
                return OperationResult.Fail("The skin path does not exist.");
            }

            var folderName = EnsureSafeFolderName(new DirectoryInfo(sourceFolder).Name, "Rainmeter skin");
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
                return OperationResult.Fail("No .ini file was found in that skin folder.");
            }

            // Parse Rainmeter skin on background thread
            var document = SkinDocument.Load(iniPath);
            var widget = RegisterRainmeterWidget(document, iniPath, targetFolder, document.Name, string.Empty);
            PersistImportedSkins();
            return OperationResult.Ok($"Imported {widget.Name}. You can add it to the desktop now.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import Rainmeter skin {Path}", skinPath);
            return OperationResult.Fail(ex.Message);
        }
    }

    private OperationResult ImportRainmeterPackage(string packagePath, string targetRoot)
    {
        var fallbackName = Path.GetFileNameWithoutExtension(packagePath);
        var packageFolderName = EnsureSafeFolderName(fallbackName, "Rainmeter package");
        Directory.CreateDirectory(targetRoot);

        var targetFolder = Path.Combine(targetRoot, packageFolderName);
        var suffix = 2;
        while (Directory.Exists(targetFolder) &&
               !File.Exists(Path.Combine(targetFolder, "RMSKIN.ini")))
        {
            targetFolder = Path.Combine(targetRoot, $"{packageFolderName}-{suffix++}");
        }

        var staging = Path.Combine(
            targetRoot,
            "." + packageFolderName + "-" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            Directory.CreateDirectory(staging);
            try
            {
                SkinInstaller.Extract(packagePath, staging);
            }
            catch (InvalidDataException ex)
            {
                return OperationResult.Fail("That file is not a valid Rainmeter .rmskin package: " + ex.Message);
            }

            if (Directory.Exists(targetFolder))
            {
                Directory.Delete(targetFolder, recursive: true);
            }

            Directory.Move(staging, targetFolder);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                try
                {
                    Directory.Delete(staging, recursive: true);
                }
                catch
                {
                    // Best-effort cleanup of the temporary extraction folder.
                }
            }
        }

        var info = SkinInstaller.ReadPackageInfo(targetFolder, fallbackName);
        if (info.SkinFiles.Count == 0)
        {
            try
            {
                Directory.Delete(targetFolder, recursive: true);
            }
            catch
            {
                // Best-effort cleanup.
            }

            return OperationResult.Fail("No Rainmeter skin .ini files were found in that package.");
        }

        var imported = new List<string>();
        var failures = 0;
        foreach (var iniPath in info.SkinFiles)
        {
            try
            {
                var document = SkinDocument.Load(iniPath);
                var skinName = string.IsNullOrWhiteSpace(document.Name)
                    ? Path.GetFileNameWithoutExtension(iniPath)
                    : document.Name;
                var displayName = info.SkinFiles.Count > 1 &&
                                  !skinName.StartsWith(info.Name, StringComparison.OrdinalIgnoreCase)
                    ? $"{info.Name} - {skinName}"
                    : skinName;
                var widget = RegisterRainmeterWidget(document, iniPath, targetFolder, displayName, info.Author);
                imported.Add(widget.Name);
            }
            catch (Exception ex)
            {
                failures++;
                _logger.LogWarning(
                    ex,
                    "Could not import skin {Ini} from package {Package}",
                    iniPath,
                    packagePath);
            }
        }

        if (imported.Count == 0)
        {
            try
            {
                Directory.Delete(targetFolder, recursive: true);
            }
            catch
            {
                // Best-effort cleanup.
            }

            return OperationResult.Fail("None of the Rainmeter skins in that package could be loaded.");
        }

        PersistImportedSkins();
        var message = imported.Count == 1
            ? $"Imported {imported[0]}. You can add it to the desktop now."
            : $"Imported {info.Name}: {imported.Count} widgets added to your library.";
        if (failures > 0)
        {
            message += $" ({failures} could not be loaded.)";
        }

        return OperationResult.Ok(message);
    }

    private WidgetInfo RegisterRainmeterWidget(
        SkinDocument document,
        string iniPath,
        string skinRoot,
        string displayName,
        string fallbackAuthor)
    {
        var name = string.IsNullOrWhiteSpace(displayName) ? document.Name : displayName;
        var author = string.IsNullOrWhiteSpace(document.Author) ? fallbackAuthor : document.Author;
        var description = string.IsNullOrWhiteSpace(author)
            ? "Imported Rainmeter skin"
            : $"Rainmeter skin by {author}";

        // Rainmeter windows render frameless, so the stored size is the
        // skin canvas itself rather than the padded Willow widget card.
        var width = 320.0;
        var height = 200.0;
        try
        {
            var size = SkinRuntime.MeasureSkinSize(document);
            if (size.Width > 0 && size.Height > 0)
            {
                width = Math.Clamp(size.Width, 32, 1600);
                height = Math.Clamp(size.Height, 32, 1200);
            }
        }
        catch
        {
            // Fall back to a sensible default canvas size; the live runtime
            // still reports its real size when the widget is opened.
        }

        var slug = Slugify(name);
        if (string.IsNullOrWhiteSpace(slug))
        {
            slug = "skin";
        }

        var id = "rainmeter-" + slug;
        if (_widgets.TryGetValue(id, out var existing))
        {
            var sameIni = existing.Type.Equals("rainmeter", StringComparison.OrdinalIgnoreCase) &&
                          !string.IsNullOrWhiteSpace(existing.Path) &&
                          string.Equals(
                              Path.GetFullPath(existing.Path),
                              Path.GetFullPath(iniPath),
                              StringComparison.OrdinalIgnoreCase);
            if (sameIni)
            {
                var config = new Dictionary<string, string>(existing.Config, StringComparer.OrdinalIgnoreCase)
                {
                    ["description"] = description,
                    ["skin"] = iniPath,
                    ["skinRoot"] = skinRoot
                };
                var refreshed = existing with
                {
                    Name = name,
                    Path = iniPath,
                    Width = width,
                    Height = height,
                    Config = config
                };
                _widgets[id] = refreshed;
                return refreshed;
            }

            id += "-" + Convert.ToHexString(Guid.NewGuid().ToByteArray())[..4].ToLowerInvariant();
        }

        var widget = new WidgetInfo
        {
            Id = id,
            Name = name,
            Type = "rainmeter",
            Path = iniPath,
            Width = width,
            Height = height,
            Config = new Dictionary<string, string>
            {
                ["description"] = description,
                ["skin"] = iniPath,
                ["skinRoot"] = skinRoot
            }
        };

        _widgets[id] = widget;
        return widget;
    }

    private static string EnsureSafeFolderName(string value, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value
            .Select(ch => invalid.Contains(ch) || ch == '.' ? '_' : ch)
            .ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }

    private async Task OpenWindowAsync(WidgetInfo widget, bool persist)
    {
        await InvokeOnUiAsync(() =>
        {
            if (IsRainmeterWidget(widget))
            {
                OpenSkinWindow(widget);
            }
            else
            {
                var content = CreateContent(widget);
                if (content == null)
                {
                    throw new InvalidOperationException($"No renderer is available for widget {widget.Id}.");
                }

                var window = new WidgetWindow(
                    widget,
                    content,
                    OnWidgetMoved,
                    OnWidgetLockChanged,
                    OnWidgetClosed,
                    _visibilityManager);
                _windows[widget.Id] = window;
                window.Show();
            }
        }).ConfigureAwait(false);

        if (persist)
        {
            MarkLayoutDirty();
        }
    }

    private void OpenSkinWindow(WidgetInfo widget)
    {
        if (!File.Exists(widget.Path))
        {
            throw new FileNotFoundException("Rainmeter skin file was not found.", widget.Path);
        }

        SkinWindow? window = null;
        SkinRuntime? runtime = null;
        try
        {
            var document = SkinDocument.Load(widget.Path);
            window = new SkinWindow(widget, _skinCallbacks, _visibilityManager);
            runtime = new SkinRuntime(document, window);
            window.AttachSkin(runtime);
            _skinWindows[widget.Id] = window;
            window.Show();
        }
        catch (Exception ex)
        {
            _skinWindows.TryRemove(widget.Id, out _);
            _logger.LogWarning(ex, "Could not render Rainmeter skin {Path}", widget.Path);
            try
            {
                runtime?.Dispose();
            }
            catch
            {
                // Best-effort cleanup of the failed runtime.
            }

            if (window != null)
            {
                _closing[widget.Id] = 0;
                try
                {
                    window.Close();
                }
                catch
                {
                    // The window never completed initialization.
                }
                finally
                {
                    _closing.TryRemove(widget.Id, out _);
                }
            }

            var content = new TextBlock
            {
                Text = "This Rainmeter skin could not be rendered.",
                Foreground = System.Windows.Media.Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12)
            };
            var fallback = new WidgetWindow(
                widget,
                content,
                OnWidgetMoved,
                OnWidgetLockChanged,
                OnWidgetClosed,
                _visibilityManager,
                frameless: true);
            _windows[widget.Id] = fallback;
            fallback.Show();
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

        return widget.Id.ToLowerInvariant() switch
        {
            "clock" => new ClockWidgetView(),
            "system-monitor" => new SystemMonitorWidgetView(),
            "weather" => new WeatherWidgetView(widget.Config),
            _ => null
        };
    }

    // ---- Rainmeter skin window callbacks ----

    private void OnSkinRefreshRequested(WidgetInfo widget)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            RefreshSkinWindow(widget.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not refresh Rainmeter skin {WidgetId}", widget.Id);
        }
    }

    private void OnRefreshAllSkinsRequested()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var pair in _skinWindows.ToArray())
        {
            if (_disposed)
            {
                break;
            }

            try
            {
                RefreshSkinWindow(pair.Key);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not refresh Rainmeter skin {WidgetId}", pair.Key);
            }
        }
    }

    private void RefreshSkinWindow(string widgetId)
    {
        if (_disposed ||
            !_skinWindows.TryGetValue(widgetId, out var window) ||
            window.IsClosed ||
            !_widgets.TryGetValue(widgetId, out var widget) ||
            !File.Exists(widget.Path))
        {
            return;
        }

        try
        {
            var document = SkinDocument.Load(widget.Path);
            var runtime = new SkinRuntime(document, window);
            window.AttachSkin(runtime);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not reload Rainmeter skin {Path}", widget.Path);
        }
    }

    private void OnActivateConfigRequested(string config, string file)
    {
        _ = RunConfigActionAsync(() => ActivateConfigAsync(config, file), "activate", config, file);
    }

    private void OnDeactivateConfigRequested(string config, string file)
    {
        _ = RunConfigActionAsync(() => DeactivateConfigAsync(config, file), "deactivate", config, file);
    }

    private void OnToggleConfigRequested(string config, string file)
    {
        _ = RunConfigActionAsync(() => ToggleConfigAsync(config, file), "toggle", config, file);
    }

    private async Task RunConfigActionAsync(
        Func<Task> action,
        string verb,
        string config,
        string file)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not {Verb} Rainmeter config {Config} {File}", verb, config, file);
        }
    }

    private async Task ActivateConfigAsync(string config, string file)
    {
        if (_disposed)
        {
            return;
        }

        var match = FindConfigWidget(config, file);
        if (match == null)
        {
            _logger.LogDebug("Rainmeter config {Config} {File} is not in the skin library", config, file);
            return;
        }

        if (!match.IsActive)
        {
            await LoadWidgetAsync(match.Id, 0, 0, 0, 0, 0, null, autoPlace: true).ConfigureAwait(false);
        }
    }

    private async Task DeactivateConfigAsync(string config, string file)
    {
        if (_disposed)
        {
            return;
        }

        var match = FindConfigWidget(config, file);
        if (match != null && match.IsActive)
        {
            await UnloadWidgetAsync(match.Id).ConfigureAwait(false);
        }
    }

    private async Task ToggleConfigAsync(string config, string file)
    {
        if (_disposed)
        {
            return;
        }

        var match = FindConfigWidget(config, file);
        if (match == null)
        {
            _logger.LogDebug("Rainmeter config {Config} {File} is not in the skin library", config, file);
            return;
        }

        if (match.IsActive)
        {
            await UnloadWidgetAsync(match.Id).ConfigureAwait(false);
        }
        else
        {
            await LoadWidgetAsync(match.Id, 0, 0, 0, 0, 0, null, autoPlace: true).ConfigureAwait(false);
        }
    }

    private WidgetInfo? FindConfigWidget(string config, string file)
    {
        var normalizedConfig = NormalizeConfigPart(config);
        var normalizedFile = NormalizeConfigPart(file);
        if (normalizedConfig.Length == 0 && normalizedFile.Length == 0)
        {
            return null;
        }

        WidgetInfo? directoryMatch = null;
        foreach (var widget in _widgets.Values)
        {
            if (!IsRainmeterWidget(widget) || string.IsNullOrWhiteSpace(widget.Path))
            {
                continue;
            }

            var path = widget.Path.Replace('/', '\\');
            if (normalizedConfig.Length > 0 && normalizedFile.Length > 0)
            {
                var suffix = "\\" + normalizedConfig + "\\" + normalizedFile;
                if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
                    path.Equals(normalizedConfig + "\\" + normalizedFile, StringComparison.OrdinalIgnoreCase))
                {
                    return widget;
                }
            }
            else if (normalizedConfig.Length > 0)
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory) &&
                    (directory.EndsWith("\\" + normalizedConfig, StringComparison.OrdinalIgnoreCase) ||
                     directory.Equals(normalizedConfig, StringComparison.OrdinalIgnoreCase)))
                {
                    directoryMatch ??= widget;
                }
            }
            else
            {
                var name = Path.GetFileName(path);
                if (name.Equals(normalizedFile, StringComparison.OrdinalIgnoreCase))
                {
                    return widget;
                }
            }
        }

        return directoryMatch;
    }

    private static string NormalizeConfigPart(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return SkinDocument.StripQuotes(value)
            .Trim()
            .Replace('/', '\\')
            .Trim('\\')
            .Trim();
    }

    private void OnOpenWidgetsManagerRequested()
    {
        _logger.LogInformation("A Rainmeter skin requested the widgets manager");
    }

    // ---- Shared window callbacks ----

    private void OnWidgetMoved(WidgetInfo widget, double x, double y)
    {
        if (_disposed || !_widgets.TryGetValue(widget.Id, out var current))
        {
            return;
        }

        var updated = current with { X = x, Y = y };
        _widgets[widget.Id] = updated;

        // Only mark dirty; actual persistence happens on timer
        MarkLayoutDirty();
        WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widget.Id, WidgetUpdateType.PositionChanged, updated));
    }

    private void OnWidgetLockChanged(WidgetInfo widget, bool locked)
    {
        if (_disposed || !_widgets.TryGetValue(widget.Id, out var current))
        {
            return;
        }

        var updated = current with { Locked = locked };
        _widgets[widget.Id] = updated;
        MarkLayoutDirty();
        WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widget.Id, WidgetUpdateType.LockChanged, updated));
    }

    private void OnWidgetClosed(WidgetInfo widget)
    {
        if (_disposed)
        {
            return;
        }

        _windows.TryRemove(widget.Id, out _);
        _skinWindows.TryRemove(widget.Id, out _);

        if (_closing.TryRemove(widget.Id, out _))
        {
            return;
        }

        if (_widgets.TryGetValue(widget.Id, out var current))
        {
            var unloaded = current with { IsActive = false };
            _widgets[widget.Id] = unloaded;
            MarkLayoutDirty();
            WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widget.Id, WidgetUpdateType.Unloaded, unloaded));
        }
    }

    private void MarkLayoutDirty()
    {
        lock (_layoutDirtyLock)
        {
            if (_disposed)
            {
                return;
            }

            _layoutDirty = true;
            _layoutPersistTimer.Change(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        }
    }

    private void TryPersistLayout(bool force = false)
    {
        lock (_layoutPersistLock)
        {
            bool dirty;
            lock (_layoutDirtyLock)
            {
                if (_disposed && !force)
                {
                    return;
                }

                dirty = _layoutDirty;
                _layoutDirty = false;
            }

            if (!dirty && !force)
            {
                return;
            }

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

                _layoutStore.Save(entries);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not persist widget layout");
            }
        }
    }

    private static bool IsRainmeterWidget(WidgetInfo widget) =>
        widget.Type.Equals("rainmeter", StringComparison.OrdinalIgnoreCase);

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

    private Task<(double X, double Y, double Width, double Height)> GetMonitorBoundsAsync(int monitorIndex)
    {
        // Use current settings snapshot without awaiting
        _ = _settingsService.CurrentSettings;

        var screens = Screen.AllScreens;
        if (screens.Length == 0)
        {
            return Task.FromResult<(double, double, double, double)>((0, 0, 1920, 1080));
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
        return Task.FromResult<(double, double, double, double)>((work.X / scale, work.Y / scale, work.Width / scale, work.Height / scale));
    }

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
            var skins = _skinsStore.Load(new List<ImportedSkin>());
            foreach (var skin in skins)
            {
                if (!File.Exists(skin.Path))
                {
                    continue;
                }

                var config = new Dictionary<string, string>
                {
                    ["description"] = skin.Description,
                    ["skin"] = skin.Path
                };
                if (!string.IsNullOrWhiteSpace(skin.SkinRoot))
                {
                    config["skinRoot"] = skin.SkinRoot;
                }

                // Recalculate Rainmeter dimensions from the current engine so
                // frameless windows always open at their exact skin size.
                var width = skin.Width;
                var height = skin.Height;
                try
                {
                    var parsed = SkinDocument.Load(skin.Path);
                    var size = SkinRuntime.MeasureSkinSize(parsed);
                    if (size.Width > 0 && size.Height > 0)
                    {
                        width = Math.Clamp(size.Width, 32, 1600);
                        height = Math.Clamp(size.Height, 32, 1200);
                    }
                }
                catch
                {
                    // Keep the persisted dimensions when the skin cannot be parsed.
                }

                _widgets[skin.Id] = new WidgetInfo
                {
                    Id = skin.Id,
                    Name = skin.Name,
                    Type = "rainmeter",
                    Path = skin.Path,
                    Width = width,
                    Height = height,
                    Config = config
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
                    Description = w.Config.TryGetValue("description", out var description) ? description : string.Empty,
                    SkinRoot = w.Config.TryGetValue("skinRoot", out var skinRoot)
                        ? skinRoot
                        : Path.GetDirectoryName(w.Path) ?? string.Empty
                })
                .ToList();

            _skinsStore.Save(skins);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist imported Rainmeter skins");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_layoutDirtyLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _layoutPersistTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        _layoutPersistTimer.Dispose();

        // Persist the active widgets before closing windows; closing a window
        // during shutdown must not turn the saved layout into an empty list.
        TryPersistLayout(force: true);

        // Close all widget windows
        foreach (var window in _windows.Values)
        {
            CloseWindowSafely(window);
        }
        _windows.Clear();

        foreach (var window in _skinWindows.Values)
        {
            CloseWindowSafely(window);
        }
        _skinWindows.Clear();
        _closing.Clear();

        _visibilityManager.Dispose();
        _layoutStore.Dispose();
        _skinsStore.Dispose();
    }

    private static void CloseWindowSafely(Window window)
    {
        try
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(() => window.Close());
            }
            else
            {
                window.Close();
            }
        }
        catch
        {
            // Shutdown is best-effort.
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
        public string SkinRoot { get; set; } = string.Empty;
    }
}
