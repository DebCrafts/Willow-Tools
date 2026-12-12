using System.Collections.Concurrent;
using System.Text;
using System.Windows.Forms;
using Microsoft.Extensions.Logging;
using WillowTools.Common.Services;
using WillowTools.Core.Native;

namespace WillowTools.Core.Services;

/// <summary>
/// Tracks live-wallpaper playback per monitor. Besides explicit pause/resume
/// requests, it applies the user's fullscreen and battery policies once a
/// second so videos and web wallpapers stop consuming resources whenever they
/// are hidden behind a game or presentation.
/// </summary>
public sealed class PlaybackService : IPlaybackService, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly ILogger<PlaybackService> _logger;
    private readonly ConcurrentDictionary<int, bool> _playbackStates = new();
    private readonly ConcurrentDictionary<int, bool> _manualOverrides = new();
    private readonly System.Threading.Timer _policyTimer;
    private int _evaluating;
    private bool _disposed;

    public PlaybackService(ISettingsService settingsService, ILogger<PlaybackService> logger)
    {
        _settingsService = settingsService;
        _logger = logger;

        _settingsService.SettingsChanged += OnSettingsChanged;
        _policyTimer = new System.Threading.Timer(
            _ => Evaluate(),
            null,
            TimeSpan.FromMilliseconds(600),
            TimeSpan.FromSeconds(1));
    }

    public event EventHandler<PlaybackStateChangedEventArgs>? PlaybackStateChanged;

    public Task<OperationResult> PauseAllAsync()
    {
        var screens = Screen.AllScreens;
        for (var index = 0; index < screens.Length; index++)
        {
            _manualOverrides[index] = false;
            SetState(index, false, "manually paused");
        }

        return Task.FromResult(OperationResult.Ok("All playback paused"));
    }

    public Task<OperationResult> ResumeAllAsync()
    {
        _manualOverrides.Clear();
        Evaluate();
        return Task.FromResult(OperationResult.Ok("All playback resumed"));
    }

    public Task<OperationResult> PauseMonitorAsync(int monitorIndex)
    {
        _manualOverrides[monitorIndex] = false;
        SetState(monitorIndex, false, "manually paused");
        return Task.FromResult(OperationResult.Ok($"Playback paused on monitor {monitorIndex}"));
    }

    public Task<OperationResult> ResumeMonitorAsync(int monitorIndex)
    {
        _manualOverrides.TryRemove(monitorIndex, out _);
        Evaluate();
        return Task.FromResult(OperationResult.Ok($"Playback resumed on monitor {monitorIndex}"));
    }

    public bool IsPlaying(int monitorIndex)
    {
        return !_playbackStates.TryGetValue(monitorIndex, out var playing) || playing;
    }

    /// <summary>
    /// Updates the playback state without creating a manual override. Used by
    /// integrations that already know the desired state.
    /// </summary>
    public void SetPlaying(int monitorIndex, bool isPlaying)
    {
        SetState(monitorIndex, isPlaying, isPlaying ? "requested" : "requested pause");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _policyTimer.Dispose();
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Section is "All" or "Performance")
        {
            Evaluate();
        }
    }

    private void Evaluate()
    {
        if (_disposed || Interlocked.Exchange(ref _evaluating, 1) == 1)
        {
            return;
        }

        try
        {
            var settings = _settingsService.GetSettingsAsync().GetAwaiter().GetResult();
            var fullscreen = settings.PauseOnFullscreen && IsFullscreenAppForeground();
            var onBattery = settings.PauseOnBattery && NativeMethods.IsOnBattery();

            var pauseForPolicy = fullscreen || onBattery;
            var policyReason = (fullscreen, onBattery) switch
            {
                (true, true) => "fullscreen app and battery power",
                (true, false) => "fullscreen app",
                (false, true) => "battery power",
                _ => string.Empty
            };

            var screens = Screen.AllScreens;
            for (var index = 0; index < screens.Length; index++)
            {
                if (_manualOverrides.TryGetValue(index, out var manual))
                {
                    SetState(index, manual, manual ? "manual resume" : "manually paused");
                }
                else if (pauseForPolicy)
                {
                    SetState(index, false, policyReason);
                }
                else
                {
                    SetState(index, true, "desktop active");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not evaluate the live wallpaper playback policy");
        }
        finally
        {
            Interlocked.Exchange(ref _evaluating, 0);
        }
    }

    private void SetState(int monitorIndex, bool isPlaying, string reason)
    {
        if (_playbackStates.TryGetValue(monitorIndex, out var current) && current == isPlaying)
        {
            return;
        }

        _playbackStates[monitorIndex] = isPlaying;
        _logger.LogInformation(
            "Live wallpaper playback {State} on monitor {Monitor} ({Reason})",
            isPlaying ? "resumed" : "paused",
            monitorIndex + 1,
            reason);

        PlaybackStateChanged?.Invoke(this, new PlaybackStateChangedEventArgs(monitorIndex, isPlaying));
    }

    /// <summary>
    /// A window counts as fullscreen when it is the foreground window, belongs
    /// to another process, and covers the bounds of its monitor edge to edge.
    /// Maximised windows stop above the taskbar and do not trigger the policy.
    /// </summary>
    private static bool IsFullscreenAppForeground()
    {
        var window = NativeMethods.GetForegroundWindow();
        if (window == IntPtr.Zero ||
            !NativeMethods.IsWindowVisible(window) ||
            NativeMethods.IsIconic(window) ||
            NativeMethods.IsDesktopWindow(window))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == (uint)Environment.ProcessId)
        {
            return false;
        }

        var className = new StringBuilder(96);
        NativeMethods.GetClassName(window, className, className.Capacity);
        if (className.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow")
        {
            return false;
        }

        if (!NativeMethods.GetWindowRect(window, out var rect))
        {
            return false;
        }

        var bounds = Screen.FromHandle(window).Bounds;
        const int tolerance = 2;
        return rect.Left <= bounds.Left + tolerance &&
               rect.Top <= bounds.Top + tolerance &&
               rect.Right >= bounds.Right - tolerance &&
               rect.Bottom >= bounds.Bottom - tolerance;
    }
}
