using System.IO;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using WillowTools.Common.Services;
using WillowTools.Core.Native;

namespace WillowTools.Core.Wallpaper;

/// <summary>
/// Renders a live wallpaper on the desktop. The visual content is hosted in a
/// WebView2 surface inside a child window placed between Explorer's icon layer
/// and its wallpaper layer. WebView2 uses DirectComposition, which is required
/// on Windows 11 24H2+ where GDI/WPF child windows no longer composite inside
/// the "raised desktop" Progman window.
/// </summary>
public sealed class LiveWallpaperWindow : IDisposable
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;
    private const int WS_CLIPCHILDREN = 0x02000000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private static readonly SemaphoreSlim EnvironmentGate = new(1, 1);
    private static CoreWebView2Environment? _environment;

    private readonly ILogger _logger;
    private readonly string _liveRoot;
    private HwndSource? _host;
    private CoreWebView2Controller? _controller;
    private MonitorBounds _bounds = new(0, 0, 1, 1, 1.0);
    private bool _disposed;

    public LiveWallpaperWindow(ILogger logger)
    {
        _logger = logger;
        _liveRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WillowTools",
            "Live");

        Directory.CreateDirectory(_liveRoot);
        WritePlayerPage();
    }

    public int MonitorIndex { get; private set; }

    public WallpaperInfo? Wallpaper { get; private set; }

    public async Task LoadAsync(WallpaperInfo wallpaper, int monitorIndex, MonitorBounds bounds)
    {
        Wallpaper = wallpaper;
        MonitorIndex = monitorIndex;
        _bounds = bounds;

        var layout = DesktopWorker.Resolve();
        CreateHost(layout);
        await EnsureWebViewAsync();
        AttachToDesktop(layout);
        Navigate(wallpaper);
    }

    public void Pause()
    {
        ExecuteScript(
            "(() => { document.querySelectorAll('video').forEach(v => { try { v.pause(); } catch {} }); document.querySelectorAll('*').forEach(e => e.style.animationPlayState = 'paused'); })();");
    }

    public void Resume()
    {
        ExecuteScript(
            "(() => { document.querySelectorAll('video').forEach(v => { try { v.play().catch(() => {}); } catch {} }); document.querySelectorAll('*').forEach(e => e.style.animationPlayState = 'running'); })();");
    }

    public void Reposition(MonitorBounds bounds)
    {
        if (_disposed)
        {
            return;
        }

        _bounds = bounds;
        var layout = DesktopWorker.Resolve();
        AttachToDesktop(layout);

        if (_controller != null)
        {
            _controller.Bounds = new System.Drawing.Rectangle(0, 0, bounds.Width, bounds.Height);
        }
    }

    public void Close()
    {
        Dispose();
    }

    private void CreateHost(DesktopLayout layout)
    {
        var parent = layout.Parent;
        var style = parent == IntPtr.Zero
            ? WS_POPUP | WS_VISIBLE
            : WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN;

        var parameters = new HwndSourceParameters("Willow Tools Live Wallpaper")
        {
            ParentWindow = parent,
            WindowStyle = style,
            ExtendedWindowStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            PositionX = 0,
            PositionY = 0,
            Width = Math.Max(1, _bounds.Width),
            Height = Math.Max(1, _bounds.Height)
        };

        _host = new HwndSource(parameters)
        {
            RootVisual = new Border { Background = System.Windows.Media.Brushes.Black }
        };

        _logger.LogInformation(
            "Live wallpaper host created (0x{Host:X}, parent 0x{Parent:X}, raised={Raised})",
            _host.Handle.ToInt64(),
            parent.ToInt64(),
            layout.IsRaised);
    }

    private async Task EnsureWebViewAsync()
    {
        if (_host == null || _controller != null)
        {
            return;
        }

        var environment = await GetEnvironmentAsync();
        _controller = await environment.CreateCoreWebView2ControllerAsync(_host.Handle);
        _controller.Bounds = new System.Drawing.Rectangle(0, 0, Math.Max(1, _bounds.Width), Math.Max(1, _bounds.Height));
        _controller.DefaultBackgroundColor = System.Drawing.Color.Black;
        _controller.AllowExternalDrop = false;
        _controller.IsVisible = true;

        var core = _controller.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsSwipeNavigationEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;

        core.SetVirtualHostNameToFolderMapping(
            "willow.live",
            _liveRoot,
            CoreWebView2HostResourceAccessKind.Allow);

        // Audio-reactive web wallpapers may ask for the microphone. Only the
        // local Willow surfaces are allowed to use it.
        core.PermissionRequested += (_, args) =>
        {
            if (args.PermissionKind == CoreWebView2PermissionKind.Microphone &&
                args.Uri.Contains("willow.", StringComparison.OrdinalIgnoreCase))
            {
                args.State = CoreWebView2PermissionState.Allow;
                args.SavesInProfile = false;
            }
        };

        core.ProcessFailed += (_, args) =>
        {
            _logger.LogWarning("The live wallpaper browser process failed: {Reason}", args.ProcessFailedKind);
        };
    }

    private static async Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        if (_environment != null)
        {
            return _environment;
        }

        await EnvironmentGate.WaitAsync();
        try
        {
            if (_environment == null)
            {
                var options = new CoreWebView2EnvironmentOptions(
                    "--autoplay-policy=no-user-gesture-required " +
                    "--disable-background-timer-throttling " +
                    "--disable-renderer-backgrounding " +
                    "--disable-backgrounding-occluded-windows");

                var dataPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WillowTools",
                    "WebView2");

                _environment = await CoreWebView2Environment.CreateAsync(null, dataPath, options);
            }
        }
        finally
        {
            EnvironmentGate.Release();
        }

        return _environment;
    }

    private void Navigate(WallpaperInfo wallpaper)
    {
        if (_controller?.CoreWebView2 is not { } core)
        {
            return;
        }

        try
        {
            var url = BuildNavigationUrl(core, wallpaper);
            _logger.LogInformation("Live wallpaper navigating to {Url}", url);
            core.Navigate(url);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not navigate the live wallpaper surface");
            ShowError(wallpaper.Name, ex.Message);
        }
    }

    private string BuildNavigationUrl(CoreWebView2 core, WallpaperInfo wallpaper)
    {
        if (wallpaper.Path.StartsWith("color:", StringComparison.OrdinalIgnoreCase))
        {
            var color = wallpaper.Path["color:".Length..];
            return $"https://willow.live/wallpaper.html?type=color&color={Uri.EscapeDataString(color)}";
        }

        if (wallpaper.Type == WallpaperType.Web)
        {
            var url = WallpaperLibrary.ReadWebUrl(wallpaper.Path);
            if (string.IsNullOrWhiteSpace(url))
            {
                throw new InvalidOperationException("The web wallpaper does not contain a URL.");
            }

            if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(url, UriKind.Absolute, out var fileUri))
            {
                var localPath = fileUri.LocalPath;
                if (File.Exists(localPath))
                {
                    core.SetVirtualHostNameToFolderMapping(
                        "willow.web",
                        Path.GetDirectoryName(localPath)!,
                        CoreWebView2HostResourceAccessKind.Allow);

                    return "https://willow.web/" + Uri.EscapeDataString(Path.GetFileName(localPath));
                }
            }

            if (!url.Contains("://", StringComparison.Ordinal))
            {
                url = "https://" + url;
            }

            return url;
        }

        if (!File.Exists(wallpaper.Path))
        {
            throw new FileNotFoundException("The wallpaper file could not be found.", wallpaper.Path);
        }

        var folder = Path.GetDirectoryName(wallpaper.Path)!;
        core.SetVirtualHostNameToFolderMapping(
            "willow.media",
            folder,
            CoreWebView2HostResourceAccessKind.Allow);

        var type = wallpaper.Type == WallpaperType.Video ? "video" : "image";
        var source = "https://willow.media/" + Uri.EscapeDataString(Path.GetFileName(wallpaper.Path));
        return $"https://willow.live/wallpaper.html?type={type}&src={Uri.EscapeDataString(source)}";
    }

    private void ShowError(string title, string message)
    {
        var safeTitle = System.Net.WebUtility.HtmlEncode(title);
        var safeMessage = System.Net.WebUtility.HtmlEncode(message);
        _controller?.CoreWebView2?.NavigateToString(
            $"""
            <html>
            <body style="margin:0;background:#07100c;color:#e6f2e8;font-family:'Segoe UI',sans-serif;display:flex;align-items:center;justify-content:center;height:100vh">
              <div style="text-align:center;max-width:640px">
                <div style="font-size:28px;font-weight:600">{safeTitle}</div>
                <div style="margin-top:10px;color:#8fa696">{safeMessage}</div>
              </div>
            </body>
            </html>
            """);
    }

    private void AttachToDesktop(DesktopLayout layout)
    {
        if (_host == null || _host.Handle == IntPtr.Zero)
        {
            return;
        }

        var handle = _host.Handle;
        var parent = layout.Parent;
        var currentParent = NativeMethods.GetParent(handle);
        if (parent != IntPtr.Zero && currentParent != parent)
        {
            NativeMethods.SetParent(handle, parent);
        }

        var (originX, originY) = DesktopWorker.GetOrigin(parent);
        var insertAfter = layout.IsRaised ? layout.DefView : IntPtr.Zero;
        var flags = SWP_NOACTIVATE | SWP_SHOWWINDOW;

        NativeMethods.SetWindowPos(
            handle,
            insertAfter,
            _bounds.X - originX,
            _bounds.Y - originY,
            _bounds.Width,
            _bounds.Height,
            flags);

        // Keep Explorer's own wallpaper layer below every Willow surface so
        // the WebView2 composition remains visible above it.
        if (layout.IsRaised && layout.WorkerW != IntPtr.Zero)
        {
            var bottomMost = DesktopWorker.FindBottomMostChildOfCurrentProcess(layout.Progman);
            if (bottomMost != IntPtr.Zero)
            {
                NativeMethods.SetWindowPos(
                    layout.WorkerW,
                    bottomMost,
                    0,
                    0,
                    0,
                    0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }
    }

    private void ExecuteScript(string script)
    {
        var core = _controller?.CoreWebView2;
        if (core == null)
        {
            return;
        }

        try
        {
            _ = core.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not run a live wallpaper script");
        }
    }

    private void WritePlayerPage()
    {
        var page = """
            <!doctype html>
            <html>
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <style>
                html, body { margin: 0; padding: 0; height: 100%; overflow: hidden; background: #000; }
                #media { position: fixed; inset: 0; width: 100%; height: 100%; object-fit: cover; }
                * { user-select: none; -webkit-user-drag: none; }
              </style>
            </head>
            <body>
            <script>
              (function () {
                const query = new URLSearchParams(location.search);
                const type = query.get('type');
                const src = query.get('src');
                const color = query.get('color');
                let media = null;

                if (type === 'video' && src) {
                  media = document.createElement('video');
                  media.autoplay = true;
                  media.loop = true;
                  media.muted = true;
                  media.playsInline = true;
                  media.preload = 'auto';
                  media.src = src;
                } else if (type === 'image' && src) {
                  media = document.createElement('img');
                  media.decoding = 'async';
                  media.src = src;
                } else if (type === 'color') {
                  document.body.style.background = color || '#000';
                }

                if (media) {
                  media.id = 'media';
                  document.body.appendChild(media);
                  if (type === 'video') {
                    const start = () => media.play().catch(function () {});
                    if (media.readyState >= 2) { start(); } else { media.addEventListener('canplay', start, { once: true }); }
                  }
                }

                window.willowPause = function () {
                  document.querySelectorAll('video').forEach(function (video) {
                    try { video.pause(); } catch (e) {}
                  });
                  document.querySelectorAll('*').forEach(function (element) {
                    element.style.animationPlayState = 'paused';
                  });
                };

                window.willowResume = function () {
                  document.querySelectorAll('video').forEach(function (video) {
                    try { video.play().catch(function () {}); } catch (e) {}
                  });
                  document.querySelectorAll('*').forEach(function (element) {
                    element.style.animationPlayState = 'running';
                  });
                };
              })();
            </script>
            </body>
            </html>
            """;

        var path = Path.Combine(_liveRoot, "wallpaper.html");
        try
        {
            if (!File.Exists(path) || File.ReadAllText(path) != page)
            {
                File.WriteAllText(path, page);
            }
        }
        catch
        {
            // A read-only profile directory should not prevent the wallpaper from loading.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _controller?.Close();
            _controller = null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to close the live wallpaper browser surface");
        }

        try
        {
            _host?.Dispose();
            _host = null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to destroy the live wallpaper host window");
        }
    }
}

/// <summary>
/// Physical bounds of a monitor used by the wallpaper layer.
/// </summary>
public record MonitorBounds(int X, int Y, int Width, int Height, double DpiScale);

/// <summary>
/// The current desktop window topology used to place live wallpapers.
/// </summary>
internal sealed record DesktopLayout(IntPtr Progman, IntPtr DefView, IntPtr WorkerW, bool IsRaised)
{
    public IntPtr Parent => IsRaised ? Progman : WorkerW != IntPtr.Zero ? WorkerW : Progman;
}

/// <summary>
/// Locates the shell windows that make up the desktop background.
/// </summary>
internal static class DesktopWorker
{
    public static DesktopLayout Resolve()
    {
        var progman = NativeMethods.FindWindow("Progman", null);
        var defView = IntPtr.Zero;
        var workerW = IntPtr.Zero;
        var isRaised = false;

        if (progman != IntPtr.Zero)
        {
            var style = NativeMethods.GetWindowLong(progman, NativeMethods.GWL_EXSTYLE);
            isRaised = (style & NativeMethods.WS_EX_NOREDIRECTIONBITMAP) != 0;
            defView = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            workerW = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        }

        if (workerW == IntPtr.Zero && progman != IntPtr.Zero)
        {
            NativeMethods.SendMessageTimeout(
                progman,
                NativeMethods.WM_SPAWN_WORKER,
                new IntPtr(0xD),
                new IntPtr(0x1),
                NativeMethods.SMTO_NORMAL,
                1000,
                out _);

            workerW = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        }

        if (defView == IntPtr.Zero)
        {
            NativeMethods.EnumWindows((top, _) =>
            {
                var view = NativeMethods.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (view == IntPtr.Zero)
                {
                    return true;
                }

                defView = view;
                var candidate = NativeMethods.FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                if (candidate != IntPtr.Zero)
                {
                    workerW = candidate;
                }

                return false;
            }, IntPtr.Zero);
        }

        return new DesktopLayout(progman, defView, workerW, isRaised && progman != IntPtr.Zero);
    }

    public static (int X, int Y) GetOrigin(IntPtr window)
    {
        if (window == IntPtr.Zero || !NativeMethods.GetWindowRect(window, out var rect))
        {
            return (0, 0);
        }

        return (rect.Left, rect.Top);
    }

    public static IntPtr FindBottomMostChildOfCurrentProcess(IntPtr progman)
    {
        var processId = (uint)Environment.ProcessId;
        var bottomMost = IntPtr.Zero;

        NativeMethods.EnumChildWindows(progman, (handle, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(handle, out var owner);
            if (owner == processId)
            {
                bottomMost = handle;
            }

            return true;
        }, IntPtr.Zero);

        return bottomMost;
    }
}
