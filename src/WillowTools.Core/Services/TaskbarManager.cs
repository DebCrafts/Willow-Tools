using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using WillowTools.Common.Services;
using WillowTools.Core.Native;

namespace WillowTools.Core.Services;

/// <summary>
/// Real taskbar customisation using the Windows composition attribute API
/// (the same technique used by TranslucentTB).
/// </summary>
public class TaskbarManager : ITaskbarManager, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly ILogger<TaskbarManager> _logger;
    private readonly System.Threading.Timer _timer;
    private readonly object _sync = new();
    private readonly Dictionary<int, MonitorTaskbarState> _monitorStates = new();
    private readonly HashSet<IntPtr> _knownTaskbars = new();

    private TaskbarMode _mode = TaskbarMode.None;
    private int _opacity = 100;
    private string _color = "#0B0F0C";
    private bool _autoHide;
    private bool _visible = true;
    private bool _enabled = true;
    private bool _forceApply = true;
    private bool _accentApplied;
    private bool? _autoHideApplied;
    private bool _disposed;

    public event EventHandler<TaskbarChangeEventArgs>? TaskbarChanged;

    public TaskbarManager(ISettingsService settingsService, ILogger<TaskbarManager> logger)
    {
        _settingsService = settingsService;
        _logger = logger;

        LoadSettings();
        InitializeMonitorStates();

        _settingsService.SettingsChanged += OnSettingsChanged;
        _timer = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(1500));
    }

    public Task<TaskbarState> GetStateAsync()
    {
        lock (_sync)
        {
            RefreshMonitorStates();
            var state = new TaskbarState
            {
                IsVisible = _visible,
                Mode = _mode,
                Opacity = _opacity,
                Color = _color,
                AutoHide = _autoHide,
                Monitors = _monitorStates.Values.OrderBy(m => m.MonitorIndex).ToList().AsReadOnly()
            };

            return Task.FromResult(state);
        }
    }

    public Task<OperationResult> SetOpacityAsync(int opacity, int monitorIndex = -1)
    {
        lock (_sync)
        {
            _opacity = Math.Clamp(opacity, 0, 100);
            UpdateMonitorStates(s => s with { Opacity = _opacity });
            _forceApply = true;
        }

        ApplyAppearance(force: true);
        RaiseChanged(TaskbarChangeType.OpacityChanged);
        _ = PersistSettingsAsync();
        return Task.FromResult(OperationResult.Ok($"Taskbar opacity set to {_opacity}%"));
    }

    public Task<OperationResult> SetModeAsync(TaskbarMode mode, int monitorIndex = -1)
    {
        lock (_sync)
        {
            _mode = mode;
            UpdateMonitorStates(s => s with { Mode = mode });
            _forceApply = true;
        }

        ApplyAppearance(force: true);
        RaiseChanged(TaskbarChangeType.ModeChanged);
        _ = PersistSettingsAsync();
        return Task.FromResult(OperationResult.Ok($"Taskbar mode set to {mode}"));
    }

    public Task<OperationResult> SetColorAsync(string color, int monitorIndex = -1)
    {
        if (!TryNormalizeColor(color, out var normalized))
        {
            return Task.FromResult(OperationResult.Fail($"Invalid colour: {color}. Use a hex value such as #1A2B3C."));
        }

        lock (_sync)
        {
            _color = normalized;
            _forceApply = true;
        }

        ApplyAppearance(force: true);
        RaiseChanged(TaskbarChangeType.ColorChanged);
        _ = PersistSettingsAsync();
        return Task.FromResult(OperationResult.Ok($"Taskbar tint set to {normalized}"));
    }

    public Task<OperationResult> SetAutoHideAsync(bool enabled, int monitorIndex = -1)
    {
        lock (_sync)
        {
            _autoHide = enabled;
        }

        ApplyAutoHide(enabled);
        RaiseChanged(TaskbarChangeType.AutoHideChanged);
        _ = PersistSettingsAsync();
        return Task.FromResult(OperationResult.Ok($"Taskbar auto-hide {(enabled ? "enabled" : "disabled")}"));
    }

    public Task<OperationResult> SetVisibleAsync(bool visible)
    {
        lock (_sync)
        {
            _visible = visible;
        }

        var taskbars = FindTaskbars();
        foreach (var taskbar in taskbars)
        {
            NativeMethods.ShowWindow(taskbar, visible ? NativeMethods.SW_SHOW : NativeMethods.SW_HIDE);
        }

        RaiseChanged(TaskbarChangeType.VisibilityChanged);
        _forceApply = true;
        return Task.FromResult(OperationResult.Ok(visible ? "Taskbar shown" : "Taskbar hidden"));
    }

    public void RestoreOnExit()
    {
        try
        {
            if (!_visible)
            {
                foreach (var taskbar in FindTaskbars())
                {
                    NativeMethods.ShowWindow(taskbar, NativeMethods.SW_SHOW);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not restore the taskbar on exit");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Dispose();
        _settingsService.SettingsChanged -= OnSettingsChanged;
        RestoreOnExit();
        GC.SuppressFinalize(this);
    }

    private void Tick()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            var taskbars = FindTaskbars();
            var changed = false;
            lock (_sync)
            {
                if (taskbars.Count != _knownTaskbars.Count || taskbars.Any(t => !_knownTaskbars.Contains(t)))
                {
                    _knownTaskbars.Clear();
                    foreach (var taskbar in taskbars)
                    {
                        _knownTaskbars.Add(taskbar);
                    }

                    changed = true;
                }
            }

            if (changed || _forceApply)
            {
                ApplyAppearance(force: true);
            }
            else if (!_visible)
            {
                foreach (var taskbar in taskbars)
                {
                    if (NativeMethods.IsWindowVisible(taskbar))
                    {
                        NativeMethods.ShowWindow(taskbar, NativeMethods.SW_HIDE);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Taskbar watchdog tick failed");
        }
    }

    private void ApplyAppearance(bool force)
    {
        lock (_sync)
        {
            if (!force && !_forceApply)
            {
                return;
            }

            _forceApply = false;
        }

        try
        {
            var taskbars = FindTaskbars();
            if (taskbars.Count == 0)
            {
                lock (_sync)
                {
                    _forceApply = true;
                }

                return;
            }

            TaskbarMode mode;
            int opacity;
            string color;
            bool enabled;
            bool visible;
            lock (_sync)
            {
                mode = _mode;
                opacity = _opacity;
                color = _color;
                enabled = _enabled;
                visible = _visible;
            }

            var (r, g, b) = ParseColor(color);
            var alpha = (int)Math.Round(Math.Clamp(opacity, 0, 100) * 2.55);
            var gradient = (alpha << 24) | (b << 16) | (g << 8) | r;

            foreach (var taskbar in taskbars)
            {
                if (!NativeMethods.IsWindow(taskbar))
                {
                    continue;
                }

                if (!visible)
                {
                    NativeMethods.ShowWindow(taskbar, NativeMethods.SW_HIDE);
                    continue;
                }

                if (!NativeMethods.IsWindowVisible(taskbar))
                {
                    NativeMethods.ShowWindow(taskbar, NativeMethods.SW_SHOW);
                }

                if (!enabled)
                {
                    if (_accentApplied)
                    {
                        ClearAccent(taskbar);
                        _accentApplied = false;
                    }

                    continue;
                }

                var state = mode switch
                {
                    TaskbarMode.None => NativeMethods.AccentState.Disabled,
                    TaskbarMode.Clear => NativeMethods.AccentState.EnableTransparentGradient,
                    TaskbarMode.Blur => NativeMethods.AccentState.EnableBlurBehind,
                    TaskbarMode.Acrylic => NativeMethods.AccentState.EnableAcrylicBlurBehind,
                    TaskbarMode.Fluent => NativeMethods.AccentState.EnableAcrylicBlurBehind,
                    TaskbarMode.Color => NativeMethods.AccentState.EnableGradient,
                    TaskbarMode.Wallpaper => NativeMethods.AccentState.EnableTransparentGradient,
                    _ => NativeMethods.AccentState.Disabled
                };

                // A fully opaque taskbar with no custom mode should look native.
                if (mode == TaskbarMode.None && opacity >= 100)
                {
                    if (_accentApplied)
                    {
                        ClearAccent(taskbar);
                        _accentApplied = false;
                    }

                    continue;
                }

                ApplyAccent(taskbar, state, gradient);
                _accentApplied = true;
            }

            if (_autoHideApplied != _autoHide)
            {
                ApplyAutoHide(_autoHide);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to apply taskbar appearance");
        }
    }

    private void ApplyAccent(IntPtr hwnd, NativeMethods.AccentState state, int gradientColor)
    {
        var policy = new NativeMethods.AccentPolicy
        {
            AccentState = state,
            AccentFlags = 2,
            GradientColor = gradientColor,
            AnimationId = 0
        };

        var size = Marshal.SizeOf<NativeMethods.AccentPolicy>();
        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, pointer, false);
            var data = new NativeMethods.WindowCompositionAttributeData
            {
                Attribute = NativeMethods.WindowCompositionAttribute.WcaAccentPolicy,
                Data = pointer,
                SizeOfData = size
            };

            if (NativeMethods.SetWindowCompositionAttribute(hwnd, ref data) == 0)
            {
                _logger.LogDebug("SetWindowCompositionAttribute failed for taskbar {Hwnd}", hwnd);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    private static void ClearAccent(IntPtr hwnd)
    {
        var policy = new NativeMethods.AccentPolicy
        {
            AccentState = NativeMethods.AccentState.Disabled,
            AccentFlags = 0,
            GradientColor = 0,
            AnimationId = 0
        };

        var size = Marshal.SizeOf<NativeMethods.AccentPolicy>();
        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, pointer, false);
            var data = new NativeMethods.WindowCompositionAttributeData
            {
                Attribute = NativeMethods.WindowCompositionAttribute.WcaAccentPolicy,
                Data = pointer,
                SizeOfData = size
            };
            NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    private void ApplyAutoHide(bool enabled)
    {
        var taskbar = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero)
        {
            return;
        }

        var data = new NativeMethods.APPBARDATA
        {
            cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>(),
            hWnd = taskbar
        };

        data.lParam = enabled ? NativeMethods.ABS_AUTOHIDE : NativeMethods.ABS_ALWAYSONTOP;
        NativeMethods.SHAppBarMessage(NativeMethods.ABM_SETSTATE, ref data);
        _autoHideApplied = enabled;
    }

    private static List<IntPtr> FindTaskbars()
    {
        var result = new List<IntPtr>();
        var primary = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
        {
            result.Add(primary);
        }

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            var className = new StringBuilder(64);
            NativeMethods.GetClassName(hwnd, className, className.Capacity);
            if (className.ToString().Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(hwnd);
            }

            return true;
        }, IntPtr.Zero);

        return result;
    }

    private void InitializeMonitorStates()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        for (var i = 0; i < screens.Length; i++)
        {
            _monitorStates[i] = new MonitorTaskbarState
            {
                MonitorIndex = i,
                DeviceName = screens[i].DeviceName,
                IsVisible = _visible,
                Mode = _mode,
                Opacity = _opacity
            };
        }
    }

    private void RefreshMonitorStates()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        for (var i = 0; i < screens.Length; i++)
        {
            if (!_monitorStates.ContainsKey(i))
            {
                _monitorStates[i] = new MonitorTaskbarState
                {
                    MonitorIndex = i,
                    DeviceName = screens[i].DeviceName,
                    IsVisible = _visible,
                    Mode = _mode,
                    Opacity = _opacity
                };
            }
        }
    }

    private void UpdateMonitorStates(Func<MonitorTaskbarState, MonitorTaskbarState> update)
    {
        foreach (var (index, state) in _monitorStates.ToList())
        {
            _monitorStates[index] = update(state);
        }
    }

    private void RaiseChanged(TaskbarChangeType type)
    {
        var state = _monitorStates.Values.FirstOrDefault() ?? new MonitorTaskbarState
        {
            MonitorIndex = 0,
            DeviceName = "Primary",
            IsVisible = _visible
        };

        TaskbarChanged?.Invoke(this, new TaskbarChangeEventArgs(type, state));
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Section is not ("Taskbar" or "All"))
        {
            return;
        }

        LoadSettings();
        lock (_sync)
        {
            UpdateMonitorStates(s => s with { Mode = _mode, Opacity = _opacity, IsVisible = _visible });
            _forceApply = true;
        }

        ApplyAppearance(force: true);
    }

    private void LoadSettings()
    {
        try
        {
            var settings = _settingsService.GetSettingsAsync().GetAwaiter().GetResult();
            lock (_sync)
            {
                _enabled = settings.Taskbar.Enabled;
                _mode = settings.Taskbar.Mode;
                _opacity = Math.Clamp(settings.Taskbar.Opacity, 0, 100);
                _color = TryNormalizeColor(settings.Taskbar.Color, out var normalized) ? normalized : "#0B0F0C";
                _autoHide = settings.Taskbar.AutoHide;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load taskbar settings");
        }
    }

    private async Task PersistSettingsAsync()
    {
        try
        {
            var settings = await _settingsService.GetSettingsAsync();
            TaskbarMode mode;
            int opacity;
            string color;
            bool autoHide;
            lock (_sync)
            {
                mode = _mode;
                opacity = _opacity;
                color = _color;
                autoHide = _autoHide;
            }

            var updated = settings with
            {
                Taskbar = settings.Taskbar with
                {
                    Enabled = _enabled,
                    Mode = mode,
                    Opacity = opacity,
                    Color = color,
                    AutoHide = autoHide
                }
            };

            await _settingsService.UpdateSettingsAsync(updated);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not persist taskbar settings");
        }
    }

    private static bool TryNormalizeColor(string? color, out string normalized)
    {
        normalized = "#0B0F0C";
        if (string.IsNullOrWhiteSpace(color))
        {
            return false;
        }

        var value = color.Trim();
        if (!value.StartsWith('#'))
        {
            value = "#" + value;
        }

        if (value.Length == 7 && value[1..].All(Uri.IsHexDigit))
        {
            normalized = value.ToUpperInvariant();
            return true;
        }

        if (value.Length == 4 && value[1..].All(Uri.IsHexDigit))
        {
            var r = value[1];
            var g = value[2];
            var b = value[3];
            normalized = $"#{r}{r}{g}{g}{b}{b}".ToUpperInvariant();
            return true;
        }

        return false;
    }

    private static (int R, int G, int B) ParseColor(string hex)
    {
        if (TryNormalizeColor(hex, out var normalized))
        {
            return (
                Convert.ToInt32(normalized.Substring(1, 2), 16),
                Convert.ToInt32(normalized.Substring(3, 2), 16),
                Convert.ToInt32(normalized.Substring(5, 2), 16));
        }

        return (11, 15, 12);
    }
}
