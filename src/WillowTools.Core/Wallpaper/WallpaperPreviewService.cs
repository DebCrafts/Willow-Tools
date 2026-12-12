using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using WillowTools.Common.Services;

namespace WillowTools.Core.Wallpaper;

/// <summary>
/// Renders web wallpapers in an offscreen WebView2 surface and caches the
/// first frame as a JPEG. The gallery can then show a real snapshot instead
/// of a generic glyph, and the same cache powers hover and full previews.
/// </summary>
public sealed class WallpaperPreviewService
{
    private const int PreviewWidth = 480;
    private const int PreviewHeight = 270;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static readonly SemaphoreSlim PreviewEnvironmentGate = new(1, 1);
    private static CoreWebView2Environment? _previewEnvironment;
    private readonly WallpaperLibrary _library;
    private readonly ILogger<WallpaperPreviewService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _queueSync = new();

    public WallpaperPreviewService(WallpaperLibrary library, ILogger<WallpaperPreviewService> logger)
    {
        _library = library;
        _logger = logger;
    }

    /// <summary>
    /// Warms web previews in the background after Core starts, so opening the
    /// dashboard usually shows screenshots immediately.
    /// </summary>
    public void Prewarm()
    {
        _ = Task.Run(() => QueueMissing(_library.Scan()));
    }

    /// <summary>
    /// Queues any web wallpapers that do not have a cached preview yet. This
    /// is intentionally fire-and-forget: the library response is never blocked
    /// by a page load.
    /// </summary>
    public void QueueMissing(IEnumerable<WallpaperInfo> wallpapers)
    {
        var missing = wallpapers
            .Where(w => string.IsNullOrWhiteSpace(w.ThumbnailPath))
            .Where(w => w.Type is WallpaperType.Web or WallpaperType.Video)
            .Where(w => w.Type != WallpaperType.Web ||
                        !string.IsNullOrWhiteSpace(WallpaperLibrary.ReadWebUrl(w.Path)))
            .ToList();

        if (missing.Count == 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            foreach (var wallpaper in missing)
            {
                if (wallpaper.Type == WallpaperType.Video)
                {
                    await EnsureVideoThumbnailAsync(wallpaper);
                }
                else
                {
                    await EnsurePreviewAsync(wallpaper);
                }
            }
        });
    }

    private async Task EnsureVideoThumbnailAsync(WallpaperInfo wallpaper)
    {
        lock (_queueSync)
        {
            if (!_queued.Add(wallpaper.Id) || _failed.Contains(wallpaper.Id))
            {
                return;
            }
        }

        try
        {
            var path = await Task.Run(() => _library.CreateVideoThumbnail(wallpaper.Path));
            if (path == null)
            {
                lock (_queueSync)
                {
                    _failed.Add(wallpaper.Id);
                }
            }
        }
        finally
        {
            lock (_queueSync)
            {
                _queued.Remove(wallpaper.Id);
            }
        }
    }

    /// <summary>
    /// Captures one preview if it is not already queued. Returns the cached
    /// JPEG path, or null if the render failed.
    /// </summary>
    public async Task<string?> EnsurePreviewAsync(WallpaperInfo wallpaper)
    {
        if (wallpaper.Type != WallpaperType.Web)
        {
            return null;
        }

        lock (_queueSync)
        {
            if (!_queued.Add(wallpaper.Id) || _failed.Contains(wallpaper.Id))
            {
                return null;
            }
        }

        await _gate.WaitAsync();
        try
        {
            var cachePath = _library.GetCachedThumbnailPath(wallpaper.Path);
            var result = await CaptureOnUiThreadAsync(wallpaper, cachePath);
            if (result == null)
            {
                lock (_queueSync)
                {
                    _failed.Add(wallpaper.Id);
                }
            }

            return result;
        }
        finally
        {
            _gate.Release();
            lock (_queueSync)
            {
                _queued.Remove(wallpaper.Id);
            }
        }
    }

    /// <summary>
    /// Preview rendering uses its own user data folder and browser process.
    /// The WebView2 runtime rejects a second controller when the live
    /// wallpaper's controller already owns the shared environment.
    /// </summary>
    private static async Task<CoreWebView2Environment> GetPreviewEnvironmentAsync()
    {
        if (_previewEnvironment != null)
        {
            return _previewEnvironment;
        }

        await PreviewEnvironmentGate.WaitAsync();
        try
        {
            if (_previewEnvironment == null)
            {
                var options = new CoreWebView2EnvironmentOptions(
                    LiveWallpaperWindow.BuildBrowserArguments(hardwareAcceleration: true));

                var dataPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WillowTools",
                    "WebView2Preview");

                _previewEnvironment = await CoreWebView2Environment.CreateAsync(
                    null,
                    dataPath,
                    options);
            }
        }
        finally
        {
            PreviewEnvironmentGate.Release();
        }

        return _previewEnvironment;
    }

    private Task<string?> CaptureOnUiThreadAsync(WallpaperInfo wallpaper, string cachePath)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            return Task.FromResult<string?>(null);
        }

        return dispatcher.InvokeAsync(() => CaptureCoreAsync(wallpaper, cachePath)).Task.Unwrap();
    }

    private async Task<string?> CaptureCoreAsync(WallpaperInfo wallpaper, string cachePath)
    {
        Window? host = null;
        CoreWebView2Controller? controller = null;

        try
        {
            // A real top-level WPF window works where a bare HwndSource at an
            // offscreen position makes WebView2 refuse controller creation.
            host = new Window
            {
                Width = PreviewWidth,
                Height = PreviewHeight,
                Left = -20000,
                Top = 0,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Content = new Border { Background = System.Windows.Media.Brushes.Black }
            };
            host.Show();

            var handle = new WindowInteropHelper(host).Handle;
            var environment = await GetPreviewEnvironmentAsync();

            for (var attempt = 0; controller == null; attempt++)
            {
                await LiveWallpaperWindow.ControllerCreationGate.WaitAsync();
                try
                {
                    controller = await environment.CreateCoreWebView2ControllerAsync(handle);
                }
                catch (COMException ex) when (
                    ex.HResult == unchecked((int)0x8007139F) && attempt < 5)
                {
                    _logger.LogDebug(
                        "WebView2 controller busy for {Name}; retrying ({Attempt})",
                        wallpaper.Name,
                        attempt + 1);
                }
                finally
                {
                    LiveWallpaperWindow.ControllerCreationGate.Release();
                }

                if (controller == null)
                {
                    await Task.Delay(400 * (attempt + 1));
                }
            }
            controller.Bounds = new Rectangle(0, 0, PreviewWidth, PreviewHeight);
            controller.DefaultBackgroundColor = System.Drawing.Color.Black;
            controller.AllowExternalDrop = false;
            controller.IsVisible = true;

            var core = controller.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;

            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted += (_, args) => loaded.TrySetResult(args.IsSuccess);

            var url = LiveWallpaperWindow.BuildNavigationUrl(core, wallpaper);
            _logger.LogDebug("Rendering web wallpaper preview for {Name} from {Url}", wallpaper.Name, url);
            core.Navigate(url);

            var completed = await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(14)));
            if (completed != loaded.Task || !loaded.Task.Result)
            {
                _logger.LogDebug("Web wallpaper preview timed out for {Name}", wallpaper.Name);
                return null;
            }

            // Give CSS/canvas wallpapers a moment to paint their first frame.
            await Task.Delay(1500);

            using var stream = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            stream.Position = 0;

            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            using var image = System.Drawing.Image.FromStream(stream);
            image.Save(cachePath, ImageFormat.Jpeg);

            _logger.LogInformation(
                "Captured web wallpaper preview {Name} ({Width}x{Height}) to {Path}",
                wallpaper.Name,
                PreviewWidth,
                PreviewHeight,
                cachePath);

            return cachePath;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not capture a preview for web wallpaper {Name}", wallpaper.Name);
            return null;
        }
        finally
        {
            try
            {
                controller?.Close();
            }
            catch
            {
                // Closing a failed preview host is best-effort.
            }

            try
            {
                host?.Close();
            }
            catch
            {
                // ignored
            }
        }
    }
}
