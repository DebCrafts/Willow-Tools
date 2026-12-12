using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    private const string WebExtension = ".webs";

    private readonly object _sync = new();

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
    }

    public string LibraryPath { get; }

    public string ThumbnailPath { get; }

    public IReadOnlyList<WallpaperInfo> Scan()
    {
        lock (_sync)
        {
            var result = new List<WallpaperInfo>();

            foreach (var path in Directory.EnumerateFiles(LibraryPath).OrderBy(Path.GetFileName))
            {
                var extension = Path.GetExtension(path).ToLowerInvariant();
                var type = GetWallpaperType(extension);
                if (type == WallpaperType.Unknown)
                {
                    continue;
                }

                if (type == WallpaperType.Image || type == WallpaperType.Gif)
                {
                    result.Add(CreateWallpaper(path, type, GetOrCreateThumbnail(path)));
                }
                else if (type == WallpaperType.Video)
                {
                    // Scanning stays fast: missing frames are extracted on a
                    // background STA thread by WallpaperPreviewService.
                    result.Add(CreateWallpaper(path, type, GetVideoThumbnail(path)));
                }
                else
                {
                    result.Add(CreateWallpaper(path, type, GetWebThumbnail(path), ReadWebName(path)));
                }
            }

            // Built-in solid colours are always available.
            var colors = new (string Name, string Hex)[]
            {
                ("Ink Black", "#05070A"),
                ("Paper White", "#F2F0EA"),
                ("Willow Green", "#3F6B52"),
                ("Deep Teal", "#0E3B3E"),
                ("Plum Night", "#241429"),
            };

            foreach (var (name, hex) in colors)
            {
                var id = "solid-" + name.ToLowerInvariant().Replace(' ', '-');
                result.Insert(0, new WallpaperInfo
                {
                    Id = id,
                    Name = name,
                    Path = "color:" + hex,
                    Type = WallpaperType.Image,
                    Properties = new Dictionary<string, string> { ["color"] = hex, ["solid"] = "true" }
                });
            }

            return result;
        }
    }

    public WallpaperInfo? Find(string id)
    {
        return Scan().FirstOrDefault(w => w.Id == id);
    }

    public static string? ReadWebUrl(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var text = File.ReadAllText(path).Trim();
            if (text.StartsWith('{'))
            {
                using var document = JsonDocument.Parse(text);
                foreach (var name in new[] { "url", "Url", "URL" })
                {
                    if (document.RootElement.TryGetProperty(name, out var url))
                    {
                        return url.GetString();
                    }
                }
            }

            return text.Length > 0 ? text : null;
        }
        catch
        {
            return null;
        }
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

    private static WallpaperInfo CreateWallpaper(string path, WallpaperType type, string? thumbnail, string? displayName = null)
    {
        return new WallpaperInfo
        {
            Id = CreateIdForPath(path),
            Name = displayName ?? Path.GetFileNameWithoutExtension(path),
            Path = path,
            Type = type,
            ThumbnailPath = thumbnail,
            Properties = new Dictionary<string, string>()
        };
    }

    private static string? ReadWebName(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            if (text.TrimStart().StartsWith('{'))
            {
                using var document = JsonDocument.Parse(text);
                if (document.RootElement.TryGetProperty("name", out var name))
                {
                    return name.GetString();
                }
            }
        }
        catch
        {
            // ignored
        }

        return null;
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

    private string GetOrCreateThumbnail(string imagePath)
    {
        try
        {
            var thumbnail = GetCachedThumbnailPath(imagePath);
            var source = new FileInfo(imagePath);
            var cached = new FileInfo(thumbnail);
            if (cached.Exists && cached.LastWriteTimeUtc >= source.LastWriteTimeUtc)
            {
                return thumbnail;
            }

            using var image = Image.FromFile(imagePath);
            using var resized = Resize(image, 480, 270);
            resized.Save(thumbnail, ImageFormat.Jpeg);
            return thumbnail;
        }
        catch
        {
            return imagePath;
        }
    }

    private string? GetVideoThumbnail(string videoPath)
    {
        try
        {
            var thumbnail = GetCachedThumbnailPath(videoPath);
            var source = new FileInfo(videoPath);
            var cached = new FileInfo(thumbnail);
            return cached.Exists && cached.LastWriteTimeUtc >= source.LastWriteTimeUtc
                ? thumbnail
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

    private string? GetWebThumbnail(string webPath)
    {
        try
        {
            var thumbnail = GetCachedThumbnailPath(webPath);
            if (!File.Exists(thumbnail))
            {
                return null;
            }

            var sourceTime = File.GetLastWriteTimeUtc(webPath);
            var url = ReadWebUrl(webPath);
            if (!string.IsNullOrWhiteSpace(url) &&
                Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                uri.IsFile &&
                File.Exists(uri.LocalPath))
            {
                var pageTime = File.GetLastWriteTimeUtc(uri.LocalPath);
                if (pageTime > sourceTime)
                {
                    sourceTime = pageTime;
                }
            }

            return File.GetLastWriteTimeUtc(thumbnail) >= sourceTime ? thumbnail : null;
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
                    GetOrCreateThumbnail(path);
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
