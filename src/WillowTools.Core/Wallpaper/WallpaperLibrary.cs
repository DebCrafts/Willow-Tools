using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using WillowTools.Common.Services;

namespace WillowTools.Core.Wallpaper;

/// <summary>
/// Scans and maintains the local wallpaper library stored under
/// %LOCALAPPDATA%\WillowTools\Wallpapers.
/// </summary>
public sealed class WallpaperLibrary
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif"];
    private static readonly string[] VideoExtensions = [".mp4", ".wmv", ".avi", ".mov", ".webm", ".mkv"];
    private static readonly string[] WebUrlKeys = ["url", "Url", "URL"];
    private const string WebExtension = ".webs";

    private static readonly (string Name, string Hex)[] SolidColors =
    [
        ("Ink Black", "#05070A"),
        ("Paper White", "#F2F0EA"),
        ("Willow Green", "#3F6B52"),
        ("Deep Teal", "#0E3B3E"),
        ("Plum Night", "#241429"),
    ];

    private static readonly WallpaperInfo[] SolidWallpapers = CreateSolidWallpapers();

    private readonly object _scanGate = new();
    private readonly object _scanTaskSync = new();
    private readonly object _catalogSync = new();
    private readonly Dictionary<string, CatalogEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, WallpaperInfo> _byId = new(StringComparer.Ordinal);
    private IReadOnlyList<WallpaperInfo> _snapshot = Array.Empty<WallpaperInfo>();
    private string[] _lastOrderedPaths = Array.Empty<string>();
    private Task<IReadOnlyList<WallpaperInfo>>? _inFlightScan;
    private bool _catalogInitialized;
    private bool _catalogStale;
    private bool _snapshotDirty;

    private readonly Channel<ThumbnailWork> _thumbnailQueue =
        Channel.CreateUnbounded<ThumbnailWork>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly ConcurrentDictionary<string, byte> _pendingThumbnailJobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _failedThumbnailJobs = new(StringComparer.OrdinalIgnoreCase);

    public WallpaperLibrary()
    {
        LibraryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WillowTools",
            "Wallpapers");

        ThumbnailPath = Path.Combine(LibraryPath, ".thumbnails");
        Directory.CreateDirectory(LibraryPath);
        Directory.CreateDirectory(ThumbnailPath);

        EnsureSeedWallpapers();
        _ = Task.Run(ProcessThumbnailQueueAsync);
    }

    public string LibraryPath { get; }

    public string ThumbnailPath { get; }

    /// <summary>
    /// Returns the current catalogue, re-statting files so added, removed and
    /// edited wallpapers are picked up while unchanged entries reuse cached
    /// metadata and hashes.
    /// </summary>
    public IReadOnlyList<WallpaperInfo> Scan()
    {
        lock (_scanGate)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var orderedPaths = new List<string>();
            var changed = false;

            foreach (var path in Directory.EnumerateFiles(LibraryPath).OrderBy(Path.GetFileName))
            {
                var extension = Path.GetExtension(path).ToLowerInvariant();
                var type = GetWallpaperType(extension);
                if (type == WallpaperType.Unknown)
                {
                    continue;
                }

                long length;
                DateTime lastWriteUtc;
                try
                {
                    var fileInfo = new FileInfo(path);
                    if (!fileInfo.Exists)
                    {
                        continue;
                    }

                    length = fileInfo.Length;
                    lastWriteUtc = fileInfo.LastWriteTimeUtc;
                }
                catch
                {
                    continue;
                }

                seen.Add(path);
                orderedPaths.Add(path);

                CatalogEntry? existing;
                lock (_catalogSync)
                {
                    _entries.TryGetValue(path, out existing);
                }

                if (existing != null &&
                    existing.Type == type &&
                    existing.Length == length &&
                    existing.LastWriteTimeUtc == lastWriteUtc)
                {
                    if (RefreshEntryThumbnail(existing, type, path, lastWriteUtc))
                    {
                        changed = true;
                    }

                    continue;
                }

                var newEntry = CreateEntry(path, type, length, lastWriteUtc);
                lock (_catalogSync)
                {
                    if (existing != null)
                    {
                        _byId.Remove(existing.Info.Id);
                    }

                    _entries[path] = newEntry;
                    _byId[newEntry.Info.Id] = newEntry.Info;
                }

                changed = true;
            }

            lock (_catalogSync)
            {
                if (_entries.Count > seen.Count)
                {
                    List<string>? removed = null;
                    foreach (var key in _entries.Keys)
                    {
                        if (!seen.Contains(key))
                        {
                            (removed ??= new List<string>()).Add(key);
                        }
                    }

                    if (removed != null)
                    {
                        foreach (var key in removed)
                        {
                            if (_entries.Remove(key, out var removedEntry))
                            {
                                _byId.Remove(removedEntry.Info.Id);
                                changed = true;
                            }
                        }
                    }
                }

                if (!changed && !PathsEqual(_lastOrderedPaths, orderedPaths))
                {
                    changed = true;
                }

                _lastOrderedPaths = orderedPaths.ToArray();
                if (changed || _snapshotDirty || !_catalogInitialized)
                {
                    RebuildSnapshotLocked(orderedPaths);
                    _snapshotDirty = false;
                }

                _catalogInitialized = true;
                _catalogStale = false;
                return _snapshot;
            }
        }
    }

    /// <summary>
    /// Coalesces concurrent refresh requests onto a single background scan.
    /// </summary>
    public Task<IReadOnlyList<WallpaperInfo>> ScanAsync(CancellationToken cancellationToken = default)
    {
        Task<IReadOnlyList<WallpaperInfo>> scanTask;
        lock (_scanTaskSync)
        {
            if (_inFlightScan == null || _inFlightScan.IsCompleted)
            {
                _inFlightScan = Task.Run(Scan);
            }

            scanTask = _inFlightScan;
        }

        return cancellationToken.CanBeCanceled ? scanTask.WaitAsync(cancellationToken) : scanTask;
    }

    /// <summary>
    /// Marks the catalogue stale so the next lookup performs a refresh even
    /// when the requested id was cached previously.
    /// </summary>
    public void Invalidate()
    {
        lock (_catalogSync)
        {
            _catalogStale = true;
        }
    }

    public WallpaperInfo? Find(string id)
    {
        lock (_catalogSync)
        {
            if (!_catalogStale && _catalogInitialized && _byId.TryGetValue(id, out var cached))
            {
                return cached;
            }
        }

        Scan();

        lock (_catalogSync)
        {
            return _byId.TryGetValue(id, out var info) ? info : null;
        }
    }

    /// <summary>
    /// Returns the cached web URL for a scanned wallpaper, falling back to
    /// reading the descriptor when the catalogue has not seen it yet.
    /// </summary>
    public string? GetWebUrl(string path)
    {
        lock (_catalogSync)
        {
            if (_entries.TryGetValue(path, out var entry))
            {
                return entry.WebUrl;
            }
        }

        return ReadWebUrl(path);
    }

    public static string? ReadWebUrl(string path)
    {
        return ReadWebMetadata(path).Url;
    }

    public static string CreateIdForPath(string path)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
        return "wp-" + Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    /// <summary>
    /// The JPEG cache location used for image, video and web thumbnails.
    /// </summary>
    public string GetCachedThumbnailPath(string sourcePath)
    {
        return Path.Combine(ThumbnailPath, CreateIdForPath(sourcePath) + ".jpg");
    }

    private string GetCachedThumbnailPathForId(string id)
    {
        return Path.Combine(ThumbnailPath, id + ".jpg");
    }

    private static WallpaperInfo[] CreateSolidWallpapers()
    {
        var wallpapers = new WallpaperInfo[SolidColors.Length];
        for (var i = 0; i < SolidColors.Length; i++)
        {
            var (name, hex) = SolidColors[i];
            wallpapers[i] = new WallpaperInfo
            {
                Id = "solid-" + name.ToLowerInvariant().Replace(' ', '-'),
                Name = name,
                Path = "color:" + hex,
                Type = WallpaperType.Image,
                Properties = new Dictionary<string, string> { ["color"] = hex, ["solid"] = "true" }
            };
        }

        return wallpapers;
    }

    private void RebuildSnapshotLocked(IReadOnlyList<string> orderedPaths)
    {
        var result = new List<WallpaperInfo>(orderedPaths.Count + SolidWallpapers.Length);
        for (var i = SolidWallpapers.Length - 1; i >= 0; i--)
        {
            result.Add(SolidWallpapers[i]);
        }

        foreach (var path in orderedPaths)
        {
            if (_entries.TryGetValue(path, out var entry))
            {
                result.Add(entry.Info);
            }
        }

        _snapshot = result;

        var byId = new Dictionary<string, WallpaperInfo>(StringComparer.Ordinal);
        foreach (var solid in SolidWallpapers)
        {
            byId[solid.Id] = solid;
        }

        foreach (var path in orderedPaths)
        {
            if (_entries.TryGetValue(path, out var entry))
            {
                byId[entry.Info.Id] = entry.Info;
            }
        }

        _byId = byId;
    }

    private static bool PathsEqual(string[] previous, List<string> current)
    {
        if (previous.Length != current.Count)
        {
            return false;
        }

        for (var i = 0; i < previous.Length; i++)
        {
            if (!string.Equals(previous[i], current[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private CatalogEntry CreateEntry(string path, WallpaperType type, long length, DateTime lastWriteUtc)
    {
        var id = CreateIdForPath(path);
        var cachedThumbnailPath = GetCachedThumbnailPathForId(id);
        string? webUrl = null;
        string? webName = null;
        string? thumbnailPath;

        switch (type)
        {
            case WallpaperType.Image:
            case WallpaperType.Gif:
                thumbnailPath = ResolveImageThumbnail(path, cachedThumbnailPath, length, lastWriteUtc);
                break;
            case WallpaperType.Video:
                thumbnailPath = ResolveVideoThumbnail(cachedThumbnailPath, lastWriteUtc);
                break;
            case WallpaperType.Web:
                var metadata = ReadWebMetadata(path);
                webUrl = metadata.Url;
                webName = metadata.Name;
                thumbnailPath = ResolveWebThumbnail(cachedThumbnailPath, lastWriteUtc, webUrl);
                break;
            default:
                thumbnailPath = null;
                break;
        }

        var properties = new Dictionary<string, string>();
        if (type == WallpaperType.Web && !string.IsNullOrWhiteSpace(webUrl))
        {
            properties["url"] = webUrl;
        }

        var info = new WallpaperInfo
        {
            Id = id,
            Name = webName ?? Path.GetFileNameWithoutExtension(path),
            Path = path,
            Type = type,
            ThumbnailPath = thumbnailPath,
            Properties = properties
        };

        return new CatalogEntry
        {
            Path = path,
            Type = type,
            Length = length,
            LastWriteTimeUtc = lastWriteUtc,
            CachedThumbnailPath = cachedThumbnailPath,
            WebUrl = webUrl,
            WebName = webName,
            Info = info
        };
    }

    private bool RefreshEntryThumbnail(CatalogEntry entry, WallpaperType type, string path, DateTime lastWriteUtc)
    {
        string? newThumbnail;
        switch (type)
        {
            case WallpaperType.Image:
            case WallpaperType.Gif:
                newThumbnail = ResolveImageThumbnail(path, entry.CachedThumbnailPath, entry.Length, lastWriteUtc);
                break;
            case WallpaperType.Video:
                newThumbnail = ResolveVideoThumbnail(entry.CachedThumbnailPath, lastWriteUtc);
                break;
            case WallpaperType.Web:
                newThumbnail = ResolveWebThumbnail(entry.CachedThumbnailPath, lastWriteUtc, entry.WebUrl);
                break;
            default:
                return false;
        }

        if (string.Equals(entry.Info.ThumbnailPath, newThumbnail, StringComparison.Ordinal))
        {
            return false;
        }

        lock (_catalogSync)
        {
            entry.Info = entry.Info with { ThumbnailPath = newThumbnail };
            _byId[entry.Info.Id] = entry.Info;
            _snapshotDirty = true;
        }

        return true;
    }

    private string ResolveImageThumbnail(string imagePath, string cachedThumbnailPath, long length, DateTime lastWriteUtc)
    {
        try
        {
            var cached = new FileInfo(cachedThumbnailPath);
            if (cached.Exists && cached.LastWriteTimeUtc >= lastWriteUtc)
            {
                return cachedThumbnailPath;
            }

            ScheduleThumbnail(imagePath, cachedThumbnailPath, length, lastWriteUtc);
            return imagePath;
        }
        catch
        {
            return imagePath;
        }
    }

    private void ScheduleThumbnail(string imagePath, string cachedThumbnailPath, long length, DateTime lastWriteUtc)
    {
        var key = string.Concat(
            imagePath,
            "|",
            length.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "|",
            lastWriteUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));

        if (_failedThumbnailJobs.ContainsKey(key) || !_pendingThumbnailJobs.TryAdd(key, 0))
        {
            return;
        }

        if (!_thumbnailQueue.Writer.TryWrite(new ThumbnailWork(key, imagePath, cachedThumbnailPath, length, lastWriteUtc)))
        {
            _pendingThumbnailJobs.TryRemove(key, out _);
        }
    }

    private async Task ProcessThumbnailQueueAsync()
    {
        var reader = _thumbnailQueue.Reader;
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var work))
                {
                    try
                    {
                        var source = new FileInfo(work.ImagePath);
                        if (!source.Exists ||
                            source.Length != work.Length ||
                            source.LastWriteTimeUtc != work.LastWriteTimeUtc)
                        {
                            continue;
                        }

                        WriteImageThumbnail(work.ImagePath, work.CachedThumbnailPath);

                        lock (_catalogSync)
                        {
                            if (_entries.TryGetValue(work.ImagePath, out var entry) &&
                                entry.Length == work.Length &&
                                entry.LastWriteTimeUtc == work.LastWriteTimeUtc &&
                                !string.Equals(entry.Info.ThumbnailPath, work.CachedThumbnailPath, StringComparison.Ordinal))
                            {
                                entry.Info = entry.Info with { ThumbnailPath = work.CachedThumbnailPath };
                                _byId[entry.Info.Id] = entry.Info;
                                _snapshotDirty = true;
                            }
                        }
                    }
                    catch
                    {
                        _failedThumbnailJobs.TryAdd(work.Key, 0);
                    }
                    finally
                    {
                        _pendingThumbnailJobs.TryRemove(work.Key, out _);
                    }
                }
            }
        }
        catch
        {
            // Background thumbnail generation is best-effort.
        }
    }

    private static void WriteImageThumbnail(string imagePath, string thumbnailPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(thumbnailPath)!);
        var tempPath = thumbnailPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var image = Image.FromFile(imagePath);
            using var resized = Resize(image, 480, 270);
            resized.Save(tempPath, ImageFormat.Jpeg);
            File.Move(tempPath, thumbnailPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of the temporary thumbnail.
            }
        }
    }

    private static (string? Url, string? Name) ReadWebMetadata(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return (null, null);
            }

            var text = File.ReadAllText(path);
            var trimmed = text.Trim();
            string? url = null;
            string? name = null;

            if (trimmed.StartsWith('{'))
            {
                using var document = JsonDocument.Parse(trimmed);
                var hasUrl = false;
                foreach (var key in WebUrlKeys)
                {
                    if (document.RootElement.TryGetProperty(key, out var urlElement))
                    {
                        try
                        {
                            url = urlElement.GetString();
                        }
                        catch
                        {
                            url = null;
                        }

                        hasUrl = true;
                        break;
                    }
                }

                if (!hasUrl)
                {
                    url = trimmed.Length > 0 ? trimmed : null;
                }

                try
                {
                    if (document.RootElement.TryGetProperty("name", out var nameElement))
                    {
                        name = nameElement.GetString();
                    }
                }
                catch
                {
                    name = null;
                }

                return (url, name);
            }

            return (trimmed.Length > 0 ? trimmed : null, null);
        }
        catch
        {
            return (null, null);
        }
    }

    private static WallpaperType GetWallpaperType(string extension)
    {
        if (extension == WebExtension)
        {
            return WallpaperType.Web;
        }

        if (extension == ".gif")
        {
            return WallpaperType.Gif;
        }

        if (ImageExtensions.Contains(extension))
        {
            return WallpaperType.Image;
        }

        return VideoExtensions.Contains(extension) ? WallpaperType.Video : WallpaperType.Unknown;
    }

    private static string? ResolveVideoThumbnail(string cachedThumbnailPath, DateTime sourceTimeUtc)
    {
        try
        {
            var cached = new FileInfo(cachedThumbnailPath);
            return cached.Exists && cached.LastWriteTimeUtc >= sourceTimeUtc
                ? cachedThumbnailPath
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Extracts a representative video frame through the Windows shell. This
    /// can take several seconds on a cold codec, so callers should run it off
    /// the UI and RPC threads.
    /// </summary>
    public string? CreateVideoThumbnail(string videoPath)
    {
        try
        {
            var thumbnail = GetCachedThumbnailPath(videoPath);
            var source = new FileInfo(videoPath);
            var cached = new FileInfo(thumbnail);
            if (cached.Exists && cached.LastWriteTimeUtc >= source.LastWriteTimeUtc)
            {
                return thumbnail;
            }

            return TryExtractShellThumbnail(videoPath, thumbnail, 480, 270)
                ? thumbnail
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveWebThumbnail(string cachedThumbnailPath, DateTime sourceTimeUtc, string? url)
    {
        try
        {
            var cached = new FileInfo(cachedThumbnailPath);
            if (!cached.Exists)
            {
                return null;
            }

            var compareTime = sourceTimeUtc;
            if (!string.IsNullOrWhiteSpace(url) &&
                Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                uri.IsFile &&
                File.Exists(uri.LocalPath))
            {
                var pageTime = File.GetLastWriteTimeUtc(uri.LocalPath);
                if (pageTime > compareTime)
                {
                    compareTime = pageTime;
                }
            }

            return cached.LastWriteTimeUtc >= compareTime ? cachedThumbnailPath : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Asks the Windows shell thumbnail provider for a representative video
    /// frame. Shell providers can require STA and may block on a broken codec,
    /// so the work runs on a short-lived STA thread with a timeout.
    /// </summary>
    private static bool TryExtractShellThumbnail(string source, string destination, int width, int height)
    {
        var extracted = false;
        var thread = new Thread(() =>
        {
            IShellItemImageFactory? factory = null;
            var bitmapHandle = IntPtr.Zero;

            try
            {
                var iid = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(source, IntPtr.Zero, ref iid, out factory) != 0 ||
                    factory == null)
                {
                    return;
                }

                var size = new SIZE { cx = width, cy = height };
                var flags = SIIGBF.ThumbnailOnly | SIIGBF.BiggerSizeOk;
                var hr = factory.GetImage(size, flags, out bitmapHandle);
                if (hr != 0 || bitmapHandle == IntPtr.Zero)
                {
                    if (bitmapHandle != IntPtr.Zero)
                    {
                        DeleteObject(bitmapHandle);
                        bitmapHandle = IntPtr.Zero;
                    }

                    hr = factory.GetImage(size, SIIGBF.ResizeToFit | SIIGBF.BiggerSizeOk, out bitmapHandle);
                }

                if (hr != 0 || bitmapHandle == IntPtr.Zero)
                {
                    return;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var image = Image.FromHbitmap(bitmapHandle);
                using var resized = Resize(image, width, height);
                resized.Save(destination, ImageFormat.Jpeg);
                extracted = true;
            }
            catch
            {
                // A missing codec or a shell provider failure just means the
                // card keeps its video glyph.
            }
            finally
            {
                if (bitmapHandle != IntPtr.Zero)
                {
                    DeleteObject(bitmapHandle);
                }

                if (factory != null)
                {
                    Marshal.FinalReleaseComObject(factory);
                }
            }
        })
        {
            IsBackground = true,
            Name = "Willow video thumbnail"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!thread.Join(TimeSpan.FromSeconds(6)))
        {
            return false;
        }

        return extracted && File.Exists(destination);
    }

    private void EnsureSeedWallpapers()
    {
        if (Directory.EnumerateFiles(LibraryPath)
            .Any(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())
                      || VideoExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())
                      || Path.GetExtension(f).Equals(WebExtension, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _ = Task.Run(() =>
        {
            var seeds = new (string Name, Color Start, Color End, Color Glow)[]
            {
                ("Willow Dawn", Color.FromArgb(9, 24, 19), Color.FromArgb(86, 121, 74), Color.FromArgb(224, 196, 122)),
                ("Aurora Drift", Color.FromArgb(5, 10, 25), Color.FromArgb(13, 66, 76), Color.FromArgb(88, 234, 170)),
                ("Midnight Bloom", Color.FromArgb(14, 8, 25), Color.FromArgb(76, 30, 84), Color.FromArgb(219, 106, 177)),
                ("Ocean Glass", Color.FromArgb(4, 15, 29), Color.FromArgb(17, 77, 102), Color.FromArgb(96, 198, 218)),
                ("Ember Field", Color.FromArgb(24, 9, 6), Color.FromArgb(105, 48, 19), Color.FromArgb(239, 154, 76)),
                ("Quiet Slate", Color.FromArgb(13, 16, 19), Color.FromArgb(54, 62, 68), Color.FromArgb(172, 187, 194)),
            };

            foreach (var (name, start, end, glow) in seeds)
            {
                var path = Path.Combine(LibraryPath, name + ".jpg");
                if (File.Exists(path))
                {
                    continue;
                }

                try
                {
                    using var image = RenderGradientWallpaper(start, end, glow);
                    image.Save(path, ImageFormat.Jpeg);
                    WriteImageThumbnail(path, GetCachedThumbnailPath(path));
                }
                catch
                {
                    // Seeding is best-effort.
                }
            }
        });
    }

    private static Bitmap RenderGradientWallpaper(Color start, Color end, Color glow)
    {
        const int width = 1920;
        const int height = 1080;
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.CompositingQuality = CompositingQuality.HighQuality;

        using (var gradient = new LinearGradientBrush(
                   new Rectangle(0, 0, width, height),
                   start,
                   end,
                   LinearGradientMode.ForwardDiagonal))
        {
            graphics.FillRectangle(gradient, 0, 0, width, height);
        }

        // Soft light bloom.
        for (var i = 0; i < 7; i++)
        {
            var size = 620 - i * 55;
            var x = width - 480 + i * 22;
            var y = -160 + i * 46;
            using var path = new GraphicsPath();
            path.AddEllipse(x, y, size, size);
            using var brush = new PathGradientBrush(path)
            {
                CenterColor = Color.FromArgb(90 - i * 9, glow),
                SurroundColors = [Color.FromArgb(0, glow)]
            };
            graphics.FillPath(brush, path);
        }

        // Flowing ribbons.
        for (var i = 0; i < 4; i++)
        {
            using var path = new GraphicsPath();
            path.AddBezier(
                -200,
                780 + i * 40,
                420,
                480 + i * 35,
                1100,
                1080 - i * 60,
                2140,
                620 + i * 25);
            using var pen = new Pen(Color.FromArgb(26 + i * 5, glow), 22 - i * 3);
            graphics.DrawPath(pen, path);
        }

        using (var noise = new Pen(Color.FromArgb(8, Color.White), 1))
        {
            var random = new Random(start.ToArgb());
            for (var i = 0; i < 260; i++)
            {
                var x = random.Next(width);
                var y = random.Next(height);
                graphics.DrawLine(noise, x, y, x + 2, y + 1);
            }
        }

        return bitmap;
    }

    private static Bitmap Resize(Image image, int maxWidth, int maxHeight)
    {
        var ratio = Math.Min((double)maxWidth / image.Width, (double)maxHeight / image.Height);
        var width = Math.Max(1, (int)(image.Width * ratio));
        var height = Math.Max(1, (int)(image.Height * ratio));
        var bitmap = new Bitmap(width, height);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(image, 0, 0, width, height);
        return bitmap;
    }

    private sealed class CatalogEntry
    {
        public required string Path { get; init; }
        public required WallpaperType Type { get; init; }
        public required long Length { get; init; }
        public required DateTime LastWriteTimeUtc { get; init; }
        public required string CachedThumbnailPath { get; init; }
        public string? WebUrl { get; init; }
        public string? WebName { get; init; }
        public required WallpaperInfo Info { get; set; }
    }

    private sealed record ThumbnailWork(
        string Key,
        string ImagePath,
        string CachedThumbnailPath,
        long Length,
        DateTime LastWriteTimeUtc);

    [Flags]
    private enum SIIGBF
    {
        ResizeToFit = 0x00,
        BiggerSizeOk = 0x01,
        MemoryOnly = 0x02,
        IconOnly = 0x04,
        ThumbnailOnly = 0x08,
        InCacheOnly = 0x10,
        CropToSquare = 0x20,
        WideThumbnails = 0x40,
        IconBackground = 0x80,
        ScaleUp = 0x100
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path,
        IntPtr bindingContext,
        ref Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory shellItem);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr objectHandle);
}
