using System.IO;
using System.Text;
using System.Text.Json;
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

    private static readonly SemaphoreSlim EnvironmentGate = new(1, 1);
    private static CoreWebView2Environment? _environment;

    private readonly ILogger _logger;
    private readonly string _liveRoot;
    private HwndSource? _host;
    private CoreWebView2Controller? _controller;
    private MonitorBounds _bounds = new(0, 0, 1, 1, 1.0);
    private int _maxFps = 60;
    private bool _hardwareAcceleration = true;
    private bool _paused;
    private bool _disposed;
    private Dictionary<string, string> _appliedProperties =
        new(StringComparer.OrdinalIgnoreCase);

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

    public async Task LoadAsync(
        WallpaperInfo wallpaper,
        int monitorIndex,
        MonitorBounds bounds,
        int maxFps = 60,
        bool hardwareAcceleration = true)
    {
        Wallpaper = wallpaper;
        MonitorIndex = monitorIndex;
        _bounds = bounds;
        _maxFps = Math.Max(0, maxFps);
        _hardwareAcceleration = hardwareAcceleration;
        _appliedProperties = new Dictionary<string, string>(
            wallpaper.Properties,
            StringComparer.OrdinalIgnoreCase);

        var layout = DesktopWorker.Resolve();
        CreateHost(layout);
        await EnsureWebViewAsync();
        AttachToDesktop(layout);
        Navigate(wallpaper);
    }

    public void SetFrameRate(int maxFps)
    {
        _maxFps = Math.Max(0, maxFps);
        ExecuteScript(
            $"(() => {{ try {{ sessionStorage.setItem('willow.fps', '{_maxFps}'); }} catch (e) {{}} if (window.__willowSetFps) {{ window.__willowSetFps({_maxFps}); }} }})();");
        _logger.LogDebug(
            "Live wallpaper frame cap set to {MaxFps} fps on monitor {Monitor}",
            _maxFps == 0 ? "unlimited" : _maxFps,
            MonitorIndex + 1);
    }

    /// <summary>
    /// Applies brightness, contrast, saturation, hue, zoom, playback speed and volume
    /// without reloading the wallpaper surface.
    /// </summary>
    public void ApplySettings(IReadOnlyDictionary<string, string> properties)
    {
        _appliedProperties = new Dictionary<string, string>(
            properties,
            StringComparer.OrdinalIgnoreCase);

        var payload = JsonSerializer.Serialize(new
        {
            filter = WallpaperAdjustments.BuildCssFilter(properties),
            zoom = Math.Clamp(WallpaperAdjustments.GetInt(properties, WallpaperAdjustments.ZoomKey, 100), 25, 300) / 100.0,
            speed = Math.Clamp(WallpaperAdjustments.GetInt(properties, WallpaperAdjustments.SpeedKey, 100), 25, 300) / 100.0,
            volume = Math.Clamp(WallpaperAdjustments.GetInt(properties, WallpaperAdjustments.VolumeKey, 0), 0, 100) / 100.0
        });

        ExecuteScript(
            "(() => { const v = " + payload + "; " +
            "const media = document.getElementById('media'); " +
            "if (media) { media.style.filter = v.filter; media.style.transform = v.zoom === 1 ? '' : 'scale(' + v.zoom + ')'; " +
            "if (media.tagName === 'VIDEO') { try { media.playbackRate = v.speed; media.volume = v.volume; media.muted = v.volume === 0; } catch (e) {} } } " +
            "else { document.documentElement.style.filter = v.filter; document.body.style.zoom = v.zoom; " +
            "document.querySelectorAll('video').forEach(video => { try { video.playbackRate = v.speed; video.volume = v.volume; video.muted = v.volume === 0; } catch (e) {} }); } " +
            "window.__willowFilter = v.filter; })();");
    }

    public void Pause()
    {
        _paused = true;
        ExecuteScript(
            "(() => { if (window.__willowSetPaused) { window.__willowSetPaused(true); } if (typeof window.willowPause === 'function') { try { window.willowPause(); } catch (e) {} } else { document.querySelectorAll('video').forEach(v => { try { v.pause(); } catch (e) {} }); if (!document.getElementById('willow-pause-style')) { const style = document.createElement('style'); style.id = 'willow-pause-style'; style.textContent = '*,*::before,*::after{animation-play-state:paused!important;transition:none!important;}'; document.head.appendChild(style); } } })();");
    }

    public void Resume()
    {
        _paused = false;
        ExecuteScript(
            "(() => { if (window.__willowSetPaused) { window.__willowSetPaused(false); } if (typeof window.willowResume === 'function') { try { window.willowResume(); } catch (e) {} } else { document.querySelectorAll('video').forEach(v => { try { v.play().catch(() => {}); } catch (e) {} }); document.getElementById('willow-pause-style')?.remove(); } })();");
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
            ExtendedWindowStyle = OverlayWindowHelper.ExtendedOverlayStyle,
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

        var environment = await GetSharedEnvironmentAsync(_hardwareAcceleration);
        await ControllerCreationGate.WaitAsync();
        try
        {
            _controller = await environment.CreateCoreWebView2ControllerAsync(_host.Handle);
        }
        finally
        {
            ControllerCreationGate.Release();
        }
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
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.AreDefaultScriptDialogsEnabled = false;

        // The frame controller overrides requestAnimationFrame before page
        // scripts run. It keeps all animations behind a single cap and can
        // freeze JavaScript-driven wallpapers without burning a core.
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildFrameControllerScript(_maxFps));

        core.WebMessageReceived += (_, args) =>
        {
            try
            {
                var message = args.TryGetWebMessageAsString();
                if (message.StartsWith("willow:", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogInformation("Live wallpaper {Monitor}: {Message}", MonitorIndex + 1, message);
                }
            }
            catch
            {
                // The page can post non-string messages; they are not used.
            }
        };

        core.NavigationCompleted += (_, args) =>
        {
            if (!args.IsSuccess)
            {
                _logger.LogWarning(
                    "Live wallpaper {Monitor} navigation failed: {Status}",
                    MonitorIndex + 1,
                    args.WebErrorStatus);
            }

            ExecuteScript(
                $"(() => {{ if (window.__willowSetFps) window.__willowSetFps({_maxFps}); if (window.__willowSetPaused) window.__willowSetPaused({(_paused ? "true" : "false")}); if ({(_paused ? "true" : "false")} && typeof window.willowPause === 'function') {{ try {{ window.willowPause(); }} catch (e) {{}} }} }})();");

            ApplySettings(_appliedProperties);
        };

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

    /// <summary>
    /// WebView2 can transiently reject controller creation while another
    /// controller in the same process is still initializing. All controller
    /// creation goes through this gate.
    /// </summary>
    internal static SemaphoreSlim ControllerCreationGate { get; } = new(1, 1);

    internal static string BuildBrowserArguments(bool hardwareAcceleration)
    {
        var arguments = new StringBuilder();
        arguments.Append("--autoplay-policy=no-user-gesture-required ");
        arguments.Append("--disable-background-timer-throttling ");
        arguments.Append("--disable-renderer-backgrounding ");
        arguments.Append("--disable-backgrounding-occluded-windows ");
        arguments.Append("--no-first-run --no-default-browser-check ");

        if (hardwareAcceleration)
        {
            // Keep WebView2 on the GPU pipeline and let it use zero-copy
            // video even on integrated graphics. All animation pacing is
            // handled by the injected frame controller.
            arguments.Append("--enable-gpu-rasterization ");
            arguments.Append("--enable-zero-copy ");
            arguments.Append("--ignore-gpu-blocklist ");
            arguments.Append("--enable-accelerated-video-decode ");
        }
        else
        {
            arguments.Append("--disable-gpu ");
            arguments.Append("--disable-gpu-compositing ");
            arguments.Append("--disable-accelerated-video-decode ");
        }

        return arguments.ToString().Trim();
    }

    internal static async Task<CoreWebView2Environment> GetSharedEnvironmentAsync(bool hardwareAcceleration = true)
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
                var options = new CoreWebView2EnvironmentOptions(BuildBrowserArguments(hardwareAcceleration));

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

    internal static string BuildNavigationUrl(CoreWebView2 core, WallpaperInfo wallpaper)
    {
        if (wallpaper.Path.StartsWith("color:", StringComparison.OrdinalIgnoreCase))
        {
            var color = wallpaper.Path["color:".Length..];
            return $"https://willow.live/wallpaper.html?type=color&color={Uri.EscapeDataString(color)}";
        }

        if (wallpaper.Type == WallpaperType.Web)
        {
            var url = wallpaper.Properties.TryGetValue("url", out var cachedUrl) &&
                      !string.IsNullOrWhiteSpace(cachedUrl)
                ? cachedUrl
                : WallpaperLibrary.ReadWebUrl(wallpaper.Path);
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
        var still = string.Empty;

        // Chromium animates GIFs even when every CSS animation is paused.
        // The extracted first frame lets the player show a frozen still while
        // the playback policy is active.
        if (wallpaper.Type == WallpaperType.Gif &&
            !string.IsNullOrWhiteSpace(wallpaper.ThumbnailPath) &&
            File.Exists(wallpaper.ThumbnailPath))
        {
            var relative = Path.GetRelativePath(folder, wallpaper.ThumbnailPath).Replace('\\', '/');
            var stillSource = "https://willow.media/" + string.Join(
                "/",
                relative.Split('/').Select(Uri.EscapeDataString));
            still = "&still=" + Uri.EscapeDataString(stillSource);
        }

        return $"https://willow.live/wallpaper.html?type={type}&src={Uri.EscapeDataString(source)}{still}";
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
        var flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;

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
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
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

    /// <summary>
    /// Installs a single requestAnimationFrame controller. Animation callbacks
    /// are queued, delivered at most at the configured frame rate, and held
    /// while playback is paused. It is installed before the wallpaper's own
    /// scripts, so three.js, canvas loops and custom rAF loops all obey it.
    /// </summary>
    private static string BuildFrameControllerScript(int maxFps)
    {
        return $$"""
            (() => {
              if (window.__willowFrameControllerInstalled) { return; }
              window.__willowFrameControllerInstalled = true;

              const nativeRaf = window.requestAnimationFrame.bind(window);
              const pending = new Map();
              let nextId = 1;
              let fps = {{Math.Max(0, maxFps)}};
              let paused = false;
              let lastFrame = 0;
              let scheduled = false;
              let renderedFrames = 0;
              let measuredAt = performance.now();

              try {
                const stored = Number(sessionStorage.getItem('willow.fps'));
                if (Number.isFinite(stored) && stored >= 0) { fps = stored; }
              } catch (e) {}

              function schedule() {
                if (scheduled || paused || pending.size === 0) { return; }
                scheduled = true;
                nativeRaf(tick);
              }

              function tick(timestamp) {
                scheduled = false;
                if (paused) { return; }

                if (fps > 0 && lastFrame > 0) {
                  const interval = 1000 / fps;
                  if (timestamp - lastFrame < interval - 1) {
                    schedule();
                    return;
                  }
                }

                lastFrame = timestamp;
                const callbacks = Array.from(pending.values());
                pending.clear();
                if (callbacks.length > 0) { renderedFrames++; }

                for (const callback of callbacks) {
                  try { callback(timestamp); } catch (error) { console.error(error); }
                }

                schedule();
              }

              window.requestAnimationFrame = function (callback) {
                const id = nextId++;
                pending.set(id, callback);
                schedule();
                return id;
              };

              window.cancelAnimationFrame = function (id) {
                pending.delete(id);
              };

              window.__willowSetFps = function (value) {
                const next = Number(value);
                fps = Number.isFinite(next) && next >= 0 ? next : 0;
                lastFrame = 0;
                try { sessionStorage.setItem('willow.fps', String(fps)); } catch (e) {}
                schedule();
              };

              window.__willowSetPaused = function (value) {
                paused = Boolean(value);
                if (!paused) { lastFrame = 0; schedule(); }
              };

              window.__willowFps = function () { return fps; };
              window.__willowIsPaused = function () { return paused; };

              try { sessionStorage.setItem('willow.fps', String(fps)); } catch (e) {}

              setInterval(function () {
                const seconds = (performance.now() - measuredAt) / 1000;
                if (seconds < 4) { return; }
                const rate = seconds > 0 ? renderedFrames / seconds : 0;
                if (renderedFrames > 0) {
                  const message = 'willow: ' + rate.toFixed(1) + ' fps delivered (cap ' +
                    (fps > 0 ? fps : 'unlimited') + ')' + (paused ? ' [paused]' : '');
                  console.info(message);
                  try { window.chrome?.webview?.postMessage(message); } catch (e) {}
                }
                renderedFrames = 0;
                measuredAt = performance.now();
              }, 5000);
            })();
            """;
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
                const still = query.get('still');
                let media = null;

                if (type === 'video' && src) {
                  media = document.createElement('video');
                  media.autoplay = true;
                  media.loop = true;
                  media.playsInline = true;
                  media.preload = 'auto';
                  media.src = src;
                  // Default volume: 0 (muted) unless user has set a preference
                  try {
                    const saved = Number(sessionStorage.getItem('willow.volume'));
                    if (Number.isFinite(saved) && saved >= 0 && saved <= 1) {
                      media.volume = saved;
                      media.muted = saved === 0;
                    } else {
                      media.volume = 0;
                      media.muted = true;
                    }
                  } catch (e) {
                    media.volume = 0;
                    media.muted = true;
                  }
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

                window.willowSetVolume = function (vol) {
                  const v = Math.max(0, Math.min(1, Number(vol) || 0));
                  document.querySelectorAll('video').forEach(function (video) {
                    try {
                      video.volume = v;
                      video.muted = v === 0;
                    } catch (e) {}
                  });
                  try { sessionStorage.setItem('willow.volume', String(v)); } catch (e) {}
                };

                window.willowPause = function () {
                  document.querySelectorAll('video').forEach(function (video) {
                    try { video.pause(); } catch (e) {}
                  });

                  if (!document.getElementById('willow-pause-style')) {
                    const style = document.createElement('style');
                    style.id = 'willow-pause-style';
                    style.textContent = '*,*::before,*::after{animation-play-state:paused!important;transition:none!important;}';
                    document.head.appendChild(style);
                  }

                  // A GIF keeps animating in Chromium regardless of CSS, so
                  // swap it for the cached first frame while paused.
                  if (type === 'image' && still && media) {
                    document.body.style.background = '#000 url("' + still + '") center / cover no-repeat';
                    document.body.style.filter = window.__willowFilter || '';
                    media.style.visibility = 'hidden';
                  }
                };

                window.willowResume = function () {
                  document.querySelectorAll('video').forEach(function (video) {
                    try { video.play().catch(function () {}); } catch (e) {}
                  });
                  document.getElementById('willow-pause-style')?.remove();
                  document.body.style.background = '#000';
                  document.body.style.filter = '';
                  if (media) { media.style.visibility = 'visible'; }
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
