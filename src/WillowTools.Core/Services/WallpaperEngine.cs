using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WillowTools.Common.Services;
using WillowTools.Core.Native;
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
    private readonly string _statePath;
    private readonly object _sync = new();
    private int _maxFps = 60;
    private bool _hardwareAcceleration = true;
    private bool _restored;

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

        _statePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WillowTools",
            "active-wallpapers.json");

        var settings = _settingsService.GetSettingsAsync().GetAwaiter().GetResult();
        _maxFps = settings.MaxFps;
        _hardwareAcceleration = settings.HardwareAcceleration;

        _playbackService.PlaybackStateChanged += OnPlaybackStateChanged;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public Task<IReadOnlyList<WallpaperInfo>> GetWallpapersAsync()
    {
        var wallpapers = _library.Scan()
            .Select(w =>
            {
                lock (_sync)
                {
                    var active = _active.Values.FirstOrDefault(a => a.Id == w.Id);
                    return active == null
                        ? w
                        : w with { IsActive = true, MonitorIndex = active.MonitorIndex };
                }
            })
            .ToList();

        // Web previews are captured in the background. The first library
        // refresh gets the glyph fallback; subsequent refreshes pick up the
        // cached snapshot without blocking the dashboard.
        _previewService.QueueMissing(wallpapers);

        return Task.FromResult<IReadOnlyList<WallpaperInfo>>(wallpapers.AsReadOnly());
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

            var propertiesCopy = properties != null
                ? new Dictionary<string, string>(properties)
                : new Dictionary<string, string>();

            var applied = wallpaper with
            {
                MonitorIndex = monitorIndex,
                IsActive = true,
                Properties = propertiesCopy.Count > 0 ? propertiesCopy : wallpaper.Properties
            };

            if (wallpaper.Path.StartsWith("color:", StringComparison.OrdinalIgnoreCase))
            {
                var color = wallpaper.Path["color:".Length..];
                _desktopWallpaper.SetSolidColor(color);
            }
            else if (wallpaper.Type == WallpaperType.Image)
            {
                if (!_desktopWallpaper.SetWallpaper(wallpaper.Path, monitorIndex))
                {
                    return OperationResult.Fail("Windows rejected the wallpaper change.");
                }
            }
            else
            {
                var bounds = GetMonitorBounds(monitorIndex);
                var error = await RunOnUiThreadAsync(async () =>
                {
                    var window = new LiveWallpaperWindow(_logger);
                    await window.LoadAsync(applied, monitorIndex, bounds, _maxFps, _hardwareAcceleration);

                    if (!_playbackService.IsPlaying(monitorIndex))
                    {
                        window.Pause();
                    }

                    lock (_sync)
                    {
                        _liveWindows[monitorIndex] = window;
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

    public async Task<OperationResult> CloseWallpaperAsync(int monitorIndex)
    {
        try
        {
            CloseLiveWindow(monitorIndex);

            lock (_sync)
            {
                _active.Remove(monitorIndex);
                if (_active.Count == 0)
                {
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

            return await Task.FromResult(OperationResult.Ok($"Wallpaper closed on monitor {monitorIndex + 1}"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to close wallpaper on monitor {Monitor}", monitorIndex);
            return OperationResult.Fail(ex.Message);
        }
    }

    public Task<OperationResult> PreviewWallpaperAsync(string wallpaperId, int width, int height)
    {
        var wallpaper = _library.Find(wallpaperId);
        return Task.FromResult(wallpaper == null
            ? OperationResult.Fail($"Wallpaper not found: {wallpaperId}")
            : OperationResult.Ok("Preview available in the library"));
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
            if (!File.Exists(_statePath))
            {
                return;
            }

            var json = await File.ReadAllTextAsync(_statePath);
            var state = JsonSerializer.Deserialize<WallpaperStateFile>(json);
            if (state?.Assignments == null)
            {
                return;
            }

            foreach (var assignment in state.Assignments.OrderBy(a => a.MonitorIndex))
            {
                var wallpaper = _library.Find(assignment.WallpaperId);
                if (wallpaper == null && !string.IsNullOrEmpty(assignment.Path))
                {
                    wallpaper = _library.Scan().FirstOrDefault(w => w.Path == assignment.Path);
                }

                if (wallpaper == null)
                {
                    continue;
                }

                await SetWallpaperAsync(wallpaper.Id, assignment.MonitorIndex);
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

        GC.SuppressFinalize(this);
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Section is not ("All" or "Performance"))
        {
            return;
        }

        var settings = _settingsService.GetSettingsAsync().GetAwaiter().GetResult();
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

            var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_statePath, json);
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
