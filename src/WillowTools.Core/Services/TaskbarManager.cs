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

    /// <summary>
    /// Samples the wallpaper just above the taskbar and turns the dominant
    /// colour into a deep matching tint. Works for images, video, GIF and web
    /// wallpapers because it reads what is actually on screen.
    /// </summary>
    public Task<OperationResult> MatchDesktopColorAsync(int monitorIndex = -1)
    {
        try
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            var screen = monitorIndex >= 0 && monitorIndex < screens.Length
                ? screens[monitorIndex]
                : System.Windows.Forms.Screen.PrimaryScreen;

            if (screen == null)
            {
                return Task.FromResult(OperationResult.Fail("No display is available to sample."));
            }

            var bounds = screen.Bounds;
            var work = screen.WorkingArea;
            var width = Math.Max(64, bounds.Width);
            var height = Math.Clamp(work.Height / 4, 48, 150);
            var top = Math.Max(bounds.Top, work.Bottom - height);
            var sampleHeight = Math.Max(24, Math.Min(height, work.Bottom - top));

            using var bitmap = new System.Drawing.Bitmap(width, sampleHeight);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(bounds.Left, top, 0, 0, bitmap.Size);
            }

            var stepX = Math.Max(2, width / 90);
            var stepY = Math.Max(2, sampleHeight / 45);
            double coloredR = 0, coloredG = 0, coloredB = 0, weight = 0;
            double allR = 0, allG = 0, allB = 0;
            var colored = 0;
            var all = 0;

            for (var y = 0; y < bitmap.Height; y += stepY)
            {
                for (var x = 0; x < bitmap.Width; x += stepX)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    allR += pixel.R;
                    allG += pixel.G;
                    allB += pixel.B;
                    all++;

                    var max = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                    var min = Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
                    var saturation = max == 0 ? 0 : (max - min) / (double)max;
                    if (saturation < 0.16 || max < 24)
                    {
                        continue;
                    }

                    var w = saturation * saturation;
                    coloredR += pixel.R * w;
                    coloredG += pixel.G * w;
                    coloredB += pixel.B * w;
                    weight += w;
                    colored++;
                }
            }

            if (all == 0)
            {
                return Task.FromResult(OperationResult.Fail("The desktop could not be sampled."));
            }

            double r, g, b;
            if (colored > 4 && weight > 0)
            {
                r = coloredR / weight;
                g = coloredG / weight;
                b = coloredB / weight;
            }
            else
            {
                r = allR / all;
                g = allG / all;
                b = allB / all;
            }

            var (hue, saturationValue, _) = RgbToHsl(r, g, b);
            var tintSaturation = saturationValue < 0.08
                ? 0.14
                : Math.Clamp(saturationValue * 1.35, 0.30, 0.58);
            var (tr, tg, tb) = HslToRgb(hue, tintSaturation, 0.22);
            var sampled = $"#{tr:X2}{tg:X2}{tb:X2}";

            lock (_sync)
            {
                _color = sampled;
                if (_mode == TaskbarMode.None)
                {
                    _mode = TaskbarMode.Color;
                }

                UpdateMonitorStates(s => s with { Mode = _mode });
                _forceApply = true;
            }

            ApplyAppearance(force: true);
            RaiseChanged(TaskbarChangeType.ColorChanged);
            _ = PersistSettingsAsync();
            _logger.LogInformation("Matched taskbar tint to the desktop: {Color}", sampled);
            return Task.FromResult(OperationResult.Ok($"Taskbar tint matched to the wallpaper ({sampled})."));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not sample the desktop colour");
            return Task.FromResult(OperationResult.Fail($"Could not sample the wallpaper: {ex.Message}"));
        }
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

    private static (double H, double S, double L) RgbToHsl(double r, double g, double b)
    {
        r /= 255;
        g /= 255;
        b /= 255;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        if (Math.Abs(max - min) < 0.0001)
        {
            return (0, 0, l);
        }

        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h;
        if (max == r)
        {
            h = (g - b) / d + (g < b ? 6 : 0);
        }
        else if (max == g)
        {
            h = (b - r) / d + 2;
        }
        else
        {
            h = (r - g) / d + 4;
        }

        return (h / 6, s, l);
    }

    private static (byte R, byte G, byte B) HslToRgb(double h, double s, double l)
    {
        if (s <= 0)
        {
            var v = (byte)Math.Round(Math.Clamp(l, 0, 1) * 255);
            return (v, v, v);
        }

        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        var r = HueToRgb(p, q, h + 1.0 / 3);
        var g = HueToRgb(p, q, h);
        var b = HueToRgb(p, q, h - 1.0 / 3);
        return (
            (byte)Math.Round(Math.Clamp(r, 0, 1) * 255),
            (byte)Math.Round(Math.Clamp(g, 0, 1) * 255),
            (byte)Math.Round(Math.Clamp(b, 0, 1) * 255));
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0)
        {
            t += 1;
        }

        if (t > 1)
        {
            t -= 1;
        }

        if (t < 1.0 / 6)
        {
            return p + (q - p) * 6 * t;
        }

        if (t < 1.0 / 2)
        {
            return q;
        }

        if (t < 2.0 / 3)
        {
            return p + (q - p) * (2.0 / 3 - t) * 6;
        }

        return p;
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
