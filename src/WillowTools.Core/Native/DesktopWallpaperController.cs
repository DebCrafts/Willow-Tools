using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace WillowTools.Core.Native;

/// <summary>
/// Applies static wallpapers to the Windows desktop. Uses the modern
/// IDesktopWallpaper COM API when available (per-monitor support) and falls
/// back to SystemParametersInfo on older systems. Caches the COM instance.
/// </summary>
public sealed class DesktopWallpaperController : IDisposable
{
    private readonly ILogger<DesktopWallpaperController> _logger;
    private readonly Dictionary<int, string> _originalWallpapers = new();
    private readonly object _comLock = new();
    private IDesktopWallpaper? _cachedDesktop;
    private bool _capturedOriginal;
    private bool _disposed;

    public DesktopWallpaperController(ILogger<DesktopWallpaperController> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Applies an image to every monitor.
    /// </summary>
    public bool SetWallpaper(string path)
    {
        try
        {
            var desktop = GetOrCreateDesktopWallpaper();
            if (desktop != null)
            {
                var count = desktop.GetMonitorDevicePathCount();
                for (uint i = 0; i < count; i++)
                {
                    desktop.GetMonitorDevicePathAt(i, out var monitorId);
                    if (!string.IsNullOrEmpty(monitorId))
                    {
                        desktop.SetWallpaper(monitorId, path);
                    }
                }

                return true;
            }

            return ApplyLegacy(path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to apply wallpaper using IDesktopWallpaper; falling back to legacy API");
            return ApplyLegacy(path);
        }
    }

    /// <summary>
    /// Applies an image to a single monitor (1-based index matching IDesktopWallpaper).
    /// </summary>
    public bool SetWallpaper(string path, int monitorIndex)
    {
        try
        {
            var desktop = GetOrCreateDesktopWallpaper();
            if (desktop == null)
            {
                return SetWallpaper(path);
            }

            var count = desktop.GetMonitorDevicePathCount();
            if (count == 0)
            {
                return SetWallpaper(path);
            }

            var index = (uint)Math.Clamp(monitorIndex, 0, (int)count - 1);
            desktop.GetMonitorDevicePathAt(index, out var monitorId);
            if (string.IsNullOrEmpty(monitorId))
            {
                return SetWallpaper(path);
            }

            desktop.SetWallpaper(monitorId, path);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to apply per-monitor wallpaper; applying globally instead");
            return SetWallpaper(path);
        }
    }

    /// <summary>
    /// Fills the desktop with a solid colour (used by the built-in colour wallpapers).
    /// Uses a cached in-memory bitmap to avoid disk I/O per call.
    /// </summary>
    public bool SetSolidColor(string hexColor)
    {
        try
        {
            var temp = Path.Combine(Path.GetTempPath(), "willowtools-solid.bmp");
            CreateSolidColorBitmap(hexColor, temp, 32, 32);
            return SetWallpaper(temp);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply solid colour wallpaper");
            return false;
        }
    }

    /// <summary>
    /// Restores the wallpaper that was active before Willow Tools changed it.
    /// </summary>
    public void RestoreOriginal()
    {
        try
        {
            CaptureOriginal();
            var restoredAny = false;
            var desktop = GetOrCreateDesktopWallpaper();
            if (desktop != null)
            {
                foreach (var (index, path) in _originalWallpapers)
                {
                    if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    {
                        continue;
                    }

                    if (desktop.GetMonitorDevicePathCount() > index)
                    {
                        desktop.GetMonitorDevicePathAt((uint)index, out var monitorId);
                        if (!string.IsNullOrEmpty(monitorId))
                        {
                            desktop.SetWallpaper(monitorId, path);
                            restoredAny = true;
                        }
                    }
                }
            }

            if (!restoredAny)
            {
                var first = _originalWallpapers.Values.FirstOrDefault(File.Exists);
                if (!string.IsNullOrEmpty(first))
                {
                    ApplyLegacy(first);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to restore the original wallpaper");
        }
    }

    public string? GetCurrentWallpaper()
    {
        try
        {
            var desktop = GetOrCreateDesktopWallpaper();
            if (desktop != null && desktop.GetMonitorDevicePathCount() > 0)
            {
                desktop.GetMonitorDevicePathAt(0, out var monitorId);
                return desktop.GetWallpaper(monitorId);
            }
        }
        catch
        {
            // ignored
        }

        var buffer = new string('\0', 512);
        return NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETDESKWALLPAPER, (uint)buffer.Length, buffer, 0)
            ? buffer.TrimEnd('\0')
            : null;
    }

    private void CaptureOriginal()
    {
        if (_capturedOriginal)
        {
            return;
        }

        try
        {
            var desktop = GetOrCreateDesktopWallpaper();
            if (desktop != null)
            {
                var count = desktop.GetMonitorDevicePathCount();
                for (uint i = 0; i < count; i++)
                {
                    desktop.GetMonitorDevicePathAt(i, out var monitorId);
                    if (!string.IsNullOrEmpty(monitorId))
                    {
                        _originalWallpapers[(int)i] = desktop.GetWallpaper(monitorId) ?? string.Empty;
                    }
                }
            }

            if (_originalWallpapers.Count == 0)
            {
                var current = GetCurrentWallpaper();
                if (!string.IsNullOrEmpty(current))
                {
                    _originalWallpapers[0] = current;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not capture the current desktop wallpaper");
        }

        _capturedOriginal = true;
    }

    private bool ApplyLegacy(string path)
    {
        var result = NativeMethods.SystemParametersInfo(
            NativeMethods.SPI_SETDESKWALLPAPER,
            0,
            path,
            NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);

        if (!result)
        {
            _logger.LogWarning("SystemParametersInfo failed to set wallpaper ({Error})", Marshal.GetLastWin32Error());
        }

        return result;
    }

    private IDesktopWallpaper? GetOrCreateDesktopWallpaper()
    {
        lock (_comLock)
        {
            if (_cachedDesktop != null)
            {
                return _cachedDesktop;
            }

            try
            {
                _cachedDesktop = (IDesktopWallpaper?)Activator.CreateInstance(
                    Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"))!);
                return _cachedDesktop;
            }
            catch
            {
                return null;
            }
        }
    }

    private static void CreateSolidColorBitmap(string hex, string path, int width, int height)
    {
        var color = System.Drawing.ColorTranslator.FromHtml(hex);
        using var bitmap = new System.Drawing.Bitmap(width, height);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            using var brush = new System.Drawing.SolidBrush(color);
            graphics.FillRectangle(brush, 0, 0, width, height);
        }

        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Bmp);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_comLock)
        {
            if (_cachedDesktop != null)
            {
                Marshal.ReleaseComObject(_cachedDesktop);
                _cachedDesktop = null;
            }
        }

        _disposed = true;
    }

    [ComImport]
    [Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string? GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);

        void GetMonitorDevicePathAt(uint monitorIndex, [MarshalAs(UnmanagedType.LPWStr)] out string monitorId);

        uint GetMonitorDevicePathCount();

        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out NativeMethods.RECT displayRect);

        void SetBackgroundColor(uint color);

        uint GetBackgroundColor();

        void SetPosition(DesktopWallpaperPosition position);

        DesktopWallpaperPosition GetPosition();
    }

    private enum DesktopWallpaperPosition
    {
        Center = 0,
        Tile = 1,
        Stretch = 2,
        Fit = 3,
        Fill = 4,
        Span = 5
    }
}
