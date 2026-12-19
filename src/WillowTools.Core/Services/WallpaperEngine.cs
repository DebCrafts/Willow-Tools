using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WillowTools.Common.Services;
using WillowTools.Core.Native;
using WillowTools.Core.Storage;
using WillowTools.Core.Wallpaper;

namespace WillowTools.Core.Services;

public class WallpaperEngine : IWallpaperEngine, IDisposable
{
    private readonly WallpaperLibrary _library;
    private readonly IDisplayManager _displayManager;
    private readonly IPlaybackService _playbackService;
    private readonly ISettingsService _settingsService;
    private readonly WallpaperPreviewService _previewService;
    private readonly DesktopWallpaperController _desktopWallpaper;
    private readonly ILogger<WallpaperEngine> _logger;
    private readonly Dictionary<int, WallpaperInfo> _active = new();
    private readonly Dictionary<int, LiveWallpaperWindow> _liveWindows = new();
    private readonly Dictionary<string, Dictionary<string, string>> _adjustments =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly JsonStore<WallpaperStateFile> _stateStore;
    private readonly JsonStore<Dictionary<string, Dictionary<string, string>>> _adjustmentsStore;
    private readonly object _sync = new();
    private int _maxFps = 60;
    private bool _hardwareAcceleration = true;
    private bool _restored;
    private bool _desktopChanged;

    public event EventHandler<WallpaperChangedEventArgs>? WallpaperChanged;
#pragma warning disable CS0067
    public event EventHandler<WallpaperErrorEventArgs>? WallpaperError;
#pragma warning restore CS0067

    public WallpaperEngine(
        IDisplayManager displayManager,
        IPlaybackService playbackService,
        ISettingsService settingsService,
        WallpaperPreviewService previewService,
        DesktopWallpaperController desktopWallpaper,
        WallpaperLibrary library,
        ILogger<WallpaperEngine> logger)
    {
        _displayManager = displayManager;
        _playbackService = playbackService;
        _settingsService = settingsService;
        _previewService = previewService;
        _desktopWallpaper = desktopWallpaper;
        _library = library;
        _logger = logger;

        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WillowTools");

        _stateStore = new JsonStore<WallpaperStateFile>(
            Path.Combine(appData, "active-wallpapers.json"),
            onLoadError: ex => _logger.LogWarning(ex, "Could not restore the previous wallpaper state"),
            onSaveError: ex => _logger.LogDebug(ex, "Could not persist wallpaper state"));
        _adjustmentsStore = new JsonStore<Dictionary<string, Dictionary<string, string>>>(
            Path.Combine(appData, "wallpaper-settings.json"),
            onLoadError: ex => _logger.LogWarning(ex, "Could not load wallpaper adjustments"),
            onSaveError: ex => _logger.LogDebug(ex, "Could not persist wallpaper adjustments"));
        LoadAdjustments();

        var settings = _settingsService.CurrentSettings;
        _maxFps = settings.MaxFps;
        _hardwareAcceleration = settings.HardwareAcceleration;

        _playbackService.PlaybackStateChanged += OnPlaybackStateChanged;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public async Task<IReadOnlyList<WallpaperInfo>> GetWallpapersAsync()
    {
        var catalog = await _library.ScanAsync().ConfigureAwait(false);
        List<WallpaperInfo> wallpapers;
        lock (_sync)
        {
            var activeById = new Dictionary<string, WallpaperInfo>(StringComparer.Ordinal);
            foreach (var active in _active.Values)
            {
                activeById.TryAdd(active.Id, active);
            }

            wallpapers = new List<WallpaperInfo>(catalog.Count);
            foreach (var w in catalog)
            {
                var decorated = activeById.TryGetValue(w.Id, out var active)
                    ? w with { IsActive = true, MonitorIndex = active.MonitorIndex }
                    : w;

                if (_adjustments.TryGetValue(w.Id, out var adjustment))
                {
                    decorated = decorated with { Properties = WallpaperAdjustments.Merge(decorated.Properties, adjustment) };
                }

                wallpapers.Add(decorated);
            }
        }

        // Web previews are captured in the background. The first library
        // refresh gets the glyph fallback; subsequent refreshes pick up the
        // cached snapshot without blocking the dashboard.
        _previewService.QueueMissing(wallpapers);

        return wallpapers.AsReadOnly();
    }

    /// <summary>
    /// Returns the wallpaper currently assigned to each monitor.
    /// </summary>
    public Task<IReadOnlyDictionary<int, WallpaperInfo>> GetActiveWallpapersAsync()
    {
        lock (_sync)
        {
            return Task.FromResult<IReadOnlyDictionary<int, WallpaperInfo>>(
                new Dictionary<int, WallpaperInfo>(_active));
        }
    }

    public async Task<OperationResult> SetWallpaperAsync(
        string wallpaperId,
        int monitorIndex,
        IReadOnlyDictionary<string, string>? properties = null)
    {
        var wallpaper = _library.Find(wallpaperId);
        if (wallpaper == null)
        {
            return OperationResult.Fail($"Wallpaper not found: {wallpaperId}");
        }

        var monitors = await _displayManager.GetMonitorsAsync();
        if (monitorIndex < 0 || monitorIndex >= monitors.Count)
        {
            monitorIndex = monitors.FirstOrDefault(m => m.IsPrimary)?.Index ?? 0;
        }

        try
        {
            CloseLiveWindow(monitorIndex);

            if (properties != null)
            {
                RememberAdjustments(wallpaperId, properties);
            }

            var applied = wallpaper with
            {
                MonitorIndex = monitorIndex,
                IsActive = true,
                Properties = MergeProperties(wallpaper, properties)
            };

            var desktopChanged = false;
            if (wallpaper.Path.StartsWith("color:", StringComparison.OrdinalIgnoreCase))
            {
                var color = wallpaper.Path["color:".Length..];
                _desktopWallpaper.SetSolidColor(color);
                desktopChanged = true;
            }
            else if (wallpaper.Type == WallpaperType.Image)
            {
                if (!_desktopWallpaper.SetWallpaper(wallpaper.Path, monitorIndex))
                {
                    return OperationResult.Fail("Windows rejected the wallpaper change.");
                }

                desktopChanged = true;
            }
            else
            {
                var bounds = GetMonitorBounds(monitorIndex);
                var error = await RunOnUiThreadAsync(async () =>
                {
                    var window = new LiveWallpaperWindow(_logger);
                    await window.LoadAsync(applied, monitorIndex, bounds, _maxFps, _hardwareAcceleration);

                    lock (_sync)
                    {
                        _liveWindows[monitorIndex] = window;
                    }

                    UpdateLiveWindowCount();

                    if (!_playbackService.IsPlaying(monitorIndex))
                    {
                        window.Pause();
                    }
                });

                if (error != null)
                {
                    return OperationResult.Fail(error.Message);
                }
            }

            lock (_sync)
            {
                _active[monitorIndex] = applied;
                if (desktopChanged)
                {
                    _desktopChanged = true;
                }
            }

            SaveState();
            WallpaperChanged?.Invoke(this, new WallpaperChangedEventArgs(applied, monitorIndex, WallpaperChangeReason.UserAction));
            return OperationResult.Ok($"{wallpaper.Name} applied to monitor {monitorIndex + 1}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set wallpaper {WallpaperId}", wallpaperId);
            WallpaperError?.Invoke(this, new WallpaperErrorEventArgs(wallpaperId, ex.Message));
            return OperationResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// Stores appearance adjustments for a wallpaper and pushes them to any
    /// live window that is currently showing it. The wallpaper keeps playing;
    /// only the CSS filter and playback speed change.
    /// </summary>
    public async Task<OperationResult> UpdateWallpaperSettingsAsync(
        string wallpaperId,
        int monitorIndex,
        IReadOnlyDictionary<string, string> properties)
    {
        var wallpaper = _library.Find(wallpaperId);
        if (wallpaper == null)
        {
            return OperationResult.Fail($"Wallpaper not found: {wallpaperId}");
        }

        var adjustments = WallpaperAdjustments.Extract(properties);
        Dictionary<string, string> effective;
        List<LiveWallpaperWindow> windows = new();
        WallpaperInfo? applied = null;

        lock (_sync)
        {
            if (adjustments.Count == 0)
            {
                _adjustments.Remove(wallpaperId);
            }
            else
            {
                _adjustments[wallpaperId] = adjustments;
            }

            effective = WallpaperAdjustments.Merge(wallpaper.Properties, adjustments);

            foreach (var pair in _active.ToList())
            {
                if (!pair.Value.Id.Equals(wallpaperId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                applied = pair.Value with { Properties = effective };
                _active[pair.Key] = applied;
            }

            foreach (var window in _liveWindows.Values)
            {
                if (window.Wallpaper?.Id.Equals(wallpaperId, StringComparison.OrdinalIgnoreCase) == true)
                {
                    windows.Add(window);
                }
            }
        }

        SaveAdjustments();
        SaveState();

        if (windows.Count > 0)
        {
            var error = await RunOnUiThreadAsync(() =>
            {
                foreach (var window in windows)
                {
                    window.ApplySettings(effective);
                }

                return Task.CompletedTask;
            });

            if (error != null)
            {
                return OperationResult.Fail(error.Message);
            }
        }

        if (applied != null)
        {
            WallpaperChanged?.Invoke(this, new WallpaperChangedEventArgs(
                applied,
                applied.MonitorIndex,
                WallpaperChangeReason.UserAction));
        }

        return OperationResult.Ok($"{wallpaper.Name} settings saved");
    }

    public Task<OperationResult> CloseWallpaperAsync(int monitorIndex)
    {
        try
        {
            CloseLiveWindow(monitorIndex);

            lock (_sync)
            {
                _active.Remove(monitorIndex);
                if (_active.Count == 0 && _desktopChanged)
                {
                    _desktopChanged = false;
                    _desktopWallpaper.RestoreOriginal();
                }
            }

            SaveState();
            WallpaperChanged?.Invoke(this, new WallpaperChangedEventArgs(
                new WallpaperInfo
                {
                    Id = "none",
                    Name = "Desktop wallpaper",
                    Path = string.Empty,
                    Type = WallpaperType.Unknown,
                    MonitorIndex = monitorIndex
                },
                monitorIndex,
                WallpaperChangeReason.UserAction));

            return Task.FromResult(OperationResult.Ok($"Wallpaper closed on monitor {monitorIndex + 1}"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to close wallpaper on monitor {Monitor}", monitorIndex);
            return Task.FromResult(OperationResult.Fail(ex.Message));
        }
    }

    public async Task<OperationResult> DeleteWallpaperAsync(string wallpaperId)
    {
        try
        {
            var wallpaper = _library.Find(wallpaperId);
            if (wallpaper == null)
            {
                return OperationResult.Fail("That wallpaper is no longer in the library.");
            }

            if (wallpaper.Properties.ContainsKey("solid") ||
                wallpaper.Path.StartsWith("color:", StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Fail("Built-in solid colours can't be deleted.");
            }

            var libraryRoot = Path.GetFullPath(_library.LibraryPath)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var sourcePath = Path.GetFullPath(wallpaper.Path);
            if (!sourcePath.StartsWith(libraryRoot, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Fail("Only wallpapers in the Willow library can be deleted.");
            }

            List<int> monitors;
            lock (_sync)
            {
                monitors = _active
                    .Where(pair => pair.Value.Id.Equals(wallpaperId, StringComparison.OrdinalIgnoreCase))
                    .Select(pair => pair.Key)
                    .ToList();
            }

            foreach (var monitor in monitors)
            {
                await CloseWallpaperAsync(monitor);
            }

            // A closing live window can hold the file for a moment.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Delete(sourcePath);
                    break;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 4)
                {
                    await Task.Delay(150);
                }
            }

            try
            {
                var thumbnail = _library.GetCachedThumbnailPath(sourcePath);
                if (File.Exists(thumbnail))
                {
                    File.Delete(thumbnail);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not delete the cached thumbnail for {Path}", sourcePath);
            }

            lock (_sync)
            {
                _adjustments.Remove(wallpaperId);
            }

            _library.Invalidate();
            SaveAdjustments();
            return OperationResult.Ok($"{wallpaper.Name} deleted");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete wallpaper {WallpaperId}", wallpaperId);
            return OperationResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// Restores wallpapers that were active when Willow Tools last exited.
    /// </summary>
    public async Task RestoreStateAsync()
    {
        if (_restored)
        {
            return;
        }

        _restored = true;

        try
        {
            var state = _stateStore.Load(new WallpaperStateFile());
            if (state.Assignments == null)
            {
                return;
            }

            IReadOnlyList<WallpaperInfo>? scanned = null;
            foreach (var assignment in state.Assignments.OrderBy(a => a.MonitorIndex))
            {
                var wallpaper = _library.Find(assignment.WallpaperId);
                if (wallpaper == null && !string.IsNullOrEmpty(assignment.Path))
                {
                    scanned ??= await _library.ScanAsync().ConfigureAwait(false);
                    wallpaper = scanned.FirstOrDefault(w => w.Path == assignment.Path);
                }

                if (wallpaper == null)
                {
                    continue;
                }

                await SetWallpaperAsync(wallpaper.Id, assignment.MonitorIndex).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not restore the previous wallpaper state");
        }
    }

    public void Dispose()
    {
        _playbackService.PlaybackStateChanged -= OnPlaybackStateChanged;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        List<LiveWallpaperWindow> windows;
        lock (_sync)
        {
            windows = _liveWindows.Values.ToList();
            _liveWindows.Clear();
        }

        foreach (var window in windows)
        {
            CloseWindow(window);
        }

        _playbackService.SetLiveWallpaperCount(0);
        _stateStore.Dispose();
        _adjustmentsStore.Dispose();
        GC.SuppressFinalize(this);
    }

    private void UpdateLiveWindowCount()
    {
        int count;
        lock (_sync)
        {
            count = _liveWindows.Count;
        }

        _playbackService.SetLiveWallpaperCount(count);
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Section is not ("All" or "Performance"))
        {
            return;
        }

        var settings = _settingsService.CurrentSettings;
        _maxFps = settings.MaxFps;
        _hardwareAcceleration = settings.HardwareAcceleration;

        List<LiveWallpaperWindow> windows;
        lock (_sync)
        {
            windows = _liveWindows.Values.ToList();
        }

        foreach (var window in windows)
        {
            var target = window;
            _ = RunOnUiThreadAsync(() =>
            {
                target.SetFrameRate(_maxFps);
                return Task.CompletedTask;
            });
        }
    }

    private void OnPlaybackStateChanged(object? sender, PlaybackStateChangedEventArgs e)
    {
        _ = RunOnUiThreadAsync(() =>
        {
            LiveWallpaperWindow? window;
            lock (_sync)
            {
                _liveWindows.TryGetValue(e.MonitorIndex, out window);
            }

            if (window == null)
            {
                return Task.CompletedTask;
            }

            if (e.IsPlaying)
            {
                window.Resume();
            }
            else
            {
                window.Pause();
            }

            return Task.CompletedTask;
        });
    }

    private void CloseLiveWindow(int monitorIndex)
    {
        LiveWallpaperWindow? window = null;
        lock (_sync)
        {
            if (_liveWindows.TryGetValue(monitorIndex, out var existing))
            {
                window = existing;
                _liveWindows.Remove(monitorIndex);
            }
        }

        if (window != null)
        {
            CloseWindow(window);
            UpdateLiveWindowCount();
        }
    }

    private void CloseWindow(LiveWallpaperWindow window)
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
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to close live wallpaper window");
        }
    }

    private MonitorBounds GetMonitorBounds(int monitorIndex)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (screens.Length == 0)
        {
            return new MonitorBounds(0, 0, 1920, 1080, 1.0);
        }

        var screen = screens[Math.Clamp(monitorIndex, 0, screens.Length - 1)];
        var point = new NativeMethods.POINT
        {
            X = screen.Bounds.X + screen.Bounds.Width / 2,
            Y = screen.Bounds.Y + screen.Bounds.Height / 2
        };

        var dpi = 96u;
        try
        {
            var monitor = NativeMethods.MonitorFromPoint(point, 2);
            if (NativeMethods.GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0)
            {
                dpi = dpiX;
            }
        }
        catch
        {
            // Default to 96 DPI.
        }

        return new MonitorBounds(
            screen.Bounds.X,
            screen.Bounds.Y,
            screen.Bounds.Width,
            screen.Bounds.Height,
            dpi / 96.0);
    }

    private async Task<Exception?> RunOnUiThreadAsync(Func<Task> action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            return new InvalidOperationException("The wallpaper UI thread is not available.");
        }

        if (dispatcher.CheckAccess())
        {
            try
            {
                await action();
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        return await dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await action();
                return (Exception?)null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }).Task.Unwrap();
    }

    private Dictionary<string, string> MergeProperties(
        WallpaperInfo wallpaper,
        IReadOnlyDictionary<string, string>? requestProperties)
    {
        Dictionary<string, string> stored;
        lock (_sync)
        {
            stored = _adjustments.TryGetValue(wallpaper.Id, out var current)
                ? new Dictionary<string, string>(current, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var merged = WallpaperAdjustments.Merge(wallpaper.Properties, stored);
        if (requestProperties != null)
        {
            foreach (var pair in requestProperties)
            {
                if (!WallpaperAdjustments.IsAdjustmentKey(pair.Key) &&
                    !string.IsNullOrWhiteSpace(pair.Value))
                {
                    merged[pair.Key] = pair.Value;
                }
            }
        }

        return merged;
    }

    private void RememberAdjustments(string wallpaperId, IReadOnlyDictionary<string, string> properties)
    {
        var adjustments = WallpaperAdjustments.Extract(properties);
        lock (_sync)
        {
            if (adjustments.Count == 0)
            {
                _adjustments.Remove(wallpaperId);
            }
            else
            {
                _adjustments[wallpaperId] = adjustments;
            }
        }

        SaveAdjustments();
    }

    private void LoadAdjustments()
    {
        var stored = _adjustmentsStore.Load(new Dictionary<string, Dictionary<string, string>>());
        try
        {
            lock (_sync)
            {
                _adjustments.Clear();
                foreach (var pair in stored)
                {
                    var adjustment = WallpaperAdjustments.Extract(pair.Value);
                    if (adjustment.Count > 0)
                    {
                        _adjustments[pair.Key] = adjustment;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load wallpaper adjustments");
        }
    }

    private void SaveAdjustments()
    {
        try
        {
            lock (_sync)
            {
                _adjustmentsStore.Save(_adjustments);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not persist wallpaper adjustments");
        }
    }

    private void SaveState()
    {
        try
        {
            WallpaperStateFile state;
            lock (_sync)
            {
                state = new WallpaperStateFile
                {
                    Assignments = _active.Values
                        .Select(w => new WallpaperAssignment
                        {
                            WallpaperId = w.Id,
                            MonitorIndex = w.MonitorIndex,
                            Path = w.Path
                        })
                        .ToList()
                };
            }

            _stateStore.Save(state);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not persist wallpaper state");
        }
    }

    private sealed class WallpaperStateFile
    {
        public List<WallpaperAssignment> Assignments { get; set; } = new();
    }

    private sealed class WallpaperAssignment
    {
        public string WallpaperId { get; set; } = string.Empty;
        public int MonitorIndex { get; set; }
        public string Path { get; set; } = string.Empty;
    }
}
