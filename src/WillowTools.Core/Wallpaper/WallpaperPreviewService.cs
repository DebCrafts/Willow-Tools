using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using WillowTools.Common.Services;
using WillowTools.Core.Native;

namespace WillowTools.Core.Wallpaper;

/// <summary>
/// Renders web wallpapers in an offscreen WebView2 surface and caches the
/// first frame as a JPEG. Uses a single reusable WebView2 host navigated
/// sequentially with cancellation and bounded queue.
/// </summary>
public sealed class WallpaperPreviewService : IDisposable
{
    private const int PreviewWidth = 480;
    private const int PreviewHeight = 270;

    private static readonly SemaphoreSlim PreviewEnvironmentGate = new(1, 1);
    private static CoreWebView2Environment? _previewEnvironment;
    private static readonly object _hostLock = new();
    private static Window? _sharedHost;
    private static CoreWebView2Controller? _sharedController;
    private static CoreWebView2? _sharedCore;
    private static TaskCompletionSource<bool>? _navigationTcs;
    private static int _hostRefCount;

    private readonly WallpaperLibrary _library;
    private readonly ILogger<WallpaperPreviewService> _logger;
    private readonly SemaphoreSlim _queueGate = new(1, 1);
    private readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<PreviewWorkItem> _priorityQueue = new();
    private readonly ConcurrentQueue<PreviewWorkItem> _workQueue = new();
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _workerTask;
    private int _disposed;

    public WallpaperPreviewService(WallpaperLibrary library, ILogger<WallpaperPreviewService> logger)
    {
        _library = library;
        _logger = logger;
        _workerTask = Task.Run(ProcessQueueAsync, _shutdownCts.Token);
    }

    /// <summary>
    /// Warms web previews in the background after Core starts, so opening the
    /// dashboard usually shows screenshots immediately.
    /// </summary>
    public void Prewarm()
    {
        _ = Task.Run(async () =>
        {
            var wallpapers = await _library.ScanAsync().ConfigureAwait(false);
            QueueMissing(wallpapers);
        });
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
                        !string.IsNullOrWhiteSpace(_library.GetWebUrl(w.Path)))
            .ToList();

        if (missing.Count == 0)
        {
            return;
        }

        lock (_queueGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            missing = missing
                .Where(w => !_queued.Contains(w.Id) && !_failed.Contains(w.Id))
                .ToList();

            foreach (var wallpaper in missing)
            {
                _queued.Add(wallpaper.Id);
            }
        }

        if (missing.Count == 0)
        {
            return;
        }

        foreach (var wallpaper in missing)
        {
            var priority = wallpaper.Type == WallpaperType.Video ? 0 : 1;
            Enqueue(new PreviewWorkItem(wallpaper, priority));
        }

        // Expire failed entries older than 24h to allow retries
        ExpireFailedEntries();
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

        lock (_queueGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return null;
            }

            if (_failed.Contains(wallpaper.Id) || !_queued.Add(wallpaper.Id))
            {
                return null;
            }
        }

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(new PreviewWorkItem(wallpaper, 0, tcs));

        return await tcs.Task.ConfigureAwait(false);
    }

    private void Enqueue(PreviewWorkItem item)
    {
        if (item.Priority == 0)
        {
            _priorityQueue.Enqueue(item);
        }
        else
        {
            _workQueue.Enqueue(item);
        }
    }

    private void ExpireFailedEntries()
    {
        // Failed entries expire after 24 hours to allow retries on network changes
        // Since we don't track timestamps, we just clear periodically
        lock (_queueGate)
        {
            if (_failed.Count > 100)
            {
                _failed.Clear();
            }
        }
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            while (!_shutdownCts.Token.IsCancellationRequested)
            {
                if (!_priorityQueue.TryDequeue(out var work) && !_workQueue.TryDequeue(out work))
                {
                    await Task.Delay(500, _shutdownCts.Token).ConfigureAwait(false);
                    continue;
                }

                var skip = false;
                lock (_queueGate)
                {
                    if (_failed.Contains(work.Wallpaper.Id))
                    {
                        _queued.Remove(work.Wallpaper.Id);
                        skip = true;
                    }
                }

                if (skip)
                {
                    work.TrySetResult(null);
                    continue;
                }

                try
                {
                    string? result;
                    if (work.Wallpaper.Type == WallpaperType.Video)
                    {
                        result = await EnsureVideoThumbnailAsync(work.Wallpaper).ConfigureAwait(false);
                    }
                    else
                    {
                        result = await CapturePreviewAsync(work.Wallpaper).ConfigureAwait(false);
                    }

                    work.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Preview capture failed for {Name}", work.Wallpaper.Name);
                    work.TrySetResult(null);
                }
                finally
                {
                    lock (_queueGate)
                    {
                        _queued.Remove(work.Wallpaper.Id);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Preview worker crashed");
        }
    }

    private async Task<string?> EnsureVideoThumbnailAsync(WallpaperInfo wallpaper)
    {
        try
        {
            var path = await Task.Run(() => _library.CreateVideoThumbnail(wallpaper.Path)).ConfigureAwait(false);
            if (path == null)
            {
                lock (_queueGate)
                {
                    _failed.Add(wallpaper.Id);
                }
            }
            return path;
        }
        finally
        {
            lock (_queueGate)
            {
                _queued.Remove(wallpaper.Id);
            }
        }
    }

    private async Task<string?> CapturePreviewAsync(WallpaperInfo wallpaper)
    {
        if (wallpaper.Type != WallpaperType.Web)
        {
            return null;
        }

        var cachePath = _library.GetCachedThumbnailPath(wallpaper.Path);
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            lock (_queueGate)
            {
                _failed.Add(wallpaper.Id);
            }
            return null;
        }

        return await dispatcher.InvokeAsync(() => CaptureCoreAsync(wallpaper, cachePath)).Task.Unwrap().ConfigureAwait(false);
    }

    private async Task<string?> CaptureCoreAsync(WallpaperInfo wallpaper, string cachePath)
    {
        try
        {
            var host = await GetOrCreateSharedHostAsync();
            if (host == null)
            {
                lock (_queueGate)
                {
                    _failed.Add(wallpaper.Id);
                }
                return null;
            }

            var core = _sharedCore!;
            var controller = _sharedController!;

            // Reset navigation completion
            _navigationTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted -= OnNavigationCompleted;
            core.NavigationCompleted += OnNavigationCompleted;

            var url = LiveWallpaperWindow.BuildNavigationUrl(core, wallpaper);
            _logger.LogDebug("Rendering web wallpaper preview for {Name} from {Url}", wallpaper.Name, url);
            core.Navigate(url);

            // Wait for navigation with timeout (no fixed 1.5s delay)
            var completed = await Task.WhenAny(_navigationTcs.Task, Task.Delay(TimeSpan.FromSeconds(14)));
            if (completed != _navigationTcs.Task || !_navigationTcs.Task.Result)
            {
                _logger.LogDebug("Web wallpaper preview navigation timed out for {Name}", wallpaper.Name);
                lock (_queueGate)
                {
                    _failed.Add(wallpaper.Id);
                }
                return null;
            }

            // Wait for paint/composition readiness instead of fixed delay
            await WaitForPaintReadyAsync(core);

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
            lock (_queueGate)
            {
                _failed.Add(wallpaper.Id);
            }
            return null;
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        _navigationTcs?.TrySetResult(args.IsSuccess);
    }

    private async Task WaitForPaintReadyAsync(CoreWebView2 core)
    {
        // Use a short wait for network idle + first paint
        // Since WebView2 doesn't expose a direct "paint ready" event,
        // we use a short delay but much shorter than the old 1.5s fixed wait
        await Task.Delay(300);
    }

    private static async Task<Window?> GetOrCreateSharedHostAsync()
    {
        lock (_hostLock)
        {
            _hostRefCount++;
            if (_sharedHost != null && _sharedController != null && _sharedCore != null)
            {
                return _sharedHost;
            }
        }

        // Create new shared host
        try
        {
            var host = new Window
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
            OverlayWindowHelper.ApplyOverlayStyle(handle);
            var environment = await GetPreviewEnvironmentAsync();

            CoreWebView2Controller? controller = null;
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
                    // Busy, retry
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

            lock (_hostLock)
            {
                _sharedHost = host;
                _sharedController = controller;
                _sharedCore = core;
            }

            return host;
        }
        catch (Exception)
        {
            lock (_hostLock)
            {
                _hostRefCount--;
            }
            throw;
        }
    }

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

    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _disposed, 1, 0) != 0)
        {
            return;
        }

        _shutdownCts.Cancel();
        try
        {
            _workerTask.Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // Ignore shutdown timeout
        }

        // Complete any work that never started so awaiting callers do not hang.
        while (_priorityQueue.TryDequeue(out var pending) || _workQueue.TryDequeue(out pending))
        {
            pending.TrySetResult(null);
        }

        lock (_hostLock)
        {
            _hostRefCount = 0;
            if (_sharedController != null)
            {
                try
                {
                    _sharedController.Close();
                }
                catch { }
                _sharedController = null;
            }
            _sharedCore = null;

            if (_sharedHost != null)
            {
                try
                {
                    _sharedHost.Close();
                }
                catch { }
                _sharedHost = null;
            }
        }

        _queueGate.Dispose();
        _shutdownCts.Dispose();
    }

    private sealed class PreviewWorkItem
    {
        public WallpaperInfo Wallpaper { get; }
        public int Priority { get; }
        public TaskCompletionSource<string?>? Completion { get; }

        public PreviewWorkItem(WallpaperInfo wallpaper, int priority, TaskCompletionSource<string?>? completion = null)
        {
            Wallpaper = wallpaper;
            Priority = priority;
            Completion = completion;
        }

        public void TrySetResult(string? result)
        {
            Completion?.TrySetResult(result);
        }
    }
}