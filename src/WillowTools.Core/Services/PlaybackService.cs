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
    /// to another process, and covers the monitor bounds.
    /// True fullscreen apps (games, video players, presentations) typically use
    /// WS_POPUP style (no title bar, no borders) and cover the entire screen.
    /// Maximised windows with chrome/borders are explicitly excluded.
    /// </summary>
    private bool IsFullscreenAppForeground()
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
        var classNameStr = className.ToString();
        if (classNameStr is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow")
        {
            return false;
        }

        // Exclude windows with standard chrome (WS_CAPTION, WS_THICKFRAME, etc.)
        // True fullscreen apps typically have no title bar, no sizing border,
        // no minimize/maximize boxes. WS_SYSMENU alone is allowed (some fullscreen
        // apps retain a system menu). WS_POPUP is preferred but not required
        // (WPF WindowStyle=None windows may not set it).
        var style = NativeMethods.GetWindowLong(window, NativeMethods.GWL_STYLE);
        const int WS_CAPTION = 0x00C00000;      // WS_BORDER | WS_DLGFRAME
        const int WS_THICKFRAME = 0x00040000;   // sizing border
        const int WS_MINIMIZEBOX = 0x00020000;
        const int WS_MAXIMIZEBOX = 0x00010000;
        const int WS_POPUP = unchecked((int)0x80000000);

        // Chrome that disqualifies a window from being "true fullscreen"
        var hasDisqualifyingChrome = (style & (WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX)) != 0;
        var isPopup = (style & WS_POPUP) != 0;

        if (!NativeMethods.GetWindowRect(window, out var rect))
        {
            return false;
        }

        // Use full screen bounds (not working area) because true fullscreen
        // apps typically cover the entire screen including the taskbar area.
        var bounds = Screen.FromHandle(window).Bounds;

        var windowWidth = rect.Right - rect.Left;
        var windowHeight = rect.Bottom - rect.Top;
        var screenWidth = bounds.Right - bounds.Left;
        var screenHeight = bounds.Bottom - bounds.Top;

        // Require 98% coverage of the full screen
        const double coverageThreshold = 0.98;
        var horizontalCoverage = (double)windowWidth / screenWidth;
        var verticalCoverage = (double)windowHeight / screenHeight;

        // Must be aligned to the screen origin
        var horizontalAlignment = Math.Abs(rect.Left - bounds.Left) <= 4 &&
                                  Math.Abs(rect.Right - bounds.Right) <= 4;
        var verticalAlignment = Math.Abs(rect.Top - bounds.Top) <= 4 &&
                                Math.Abs(rect.Bottom - bounds.Bottom) <= 4;

        // A window is fullscreen if:
        // 1. It has no disqualifying chrome (caption, thickframe, min/max boxes)
        // 2. It covers 98%+ of the screen
        // 3. It's aligned to the screen edges
        // 4. It's either a popup window OR covers 100% exactly (for WPF fullscreen)
        var isFullscreen = !hasDisqualifyingChrome &&
                           horizontalCoverage >= coverageThreshold &&
                           verticalCoverage >= coverageThreshold &&
                           horizontalAlignment &&
                           verticalAlignment &&
                           (isPopup || (horizontalCoverage >= 1.0 && verticalCoverage >= 1.0));

        _logger.LogDebug("IsFullscreenAppForeground: window=0x{Window:X}, class={Class}, style=0x{Style:X8}, isPopup={IsPopup}, hasDisqualifyingChrome={HasChrome}, rect=({Left},{Top})-({Right},{Bottom}), bounds=({BoundsLeft},{BoundsTop})-({BoundsRight},{BoundsBottom}), hCov={HCov:P1}, vCov={VCov:P1}, hAlign={HAlign}, vAlign={VAlign}, result={Result}",
            window, classNameStr, style, isPopup, hasDisqualifyingChrome,
            rect.Left, rect.Top, rect.Right, rect.Bottom,
            bounds.Left, bounds.Top, bounds.Right, bounds.Bottom,
            horizontalCoverage, verticalCoverage, horizontalAlignment, verticalAlignment, isFullscreen);

        return isFullscreen;
    }
}
