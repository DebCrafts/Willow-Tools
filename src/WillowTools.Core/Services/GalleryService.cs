using System.IO;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WillowTools.Common.Services;
using WillowTools.Core.Wallpaper;

namespace WillowTools.Core.Services;

/// <summary>
/// Built-in and remote catalogue of curated wallpapers and widget skins.
/// Items install into the normal local library so all existing flows work.
/// </summary>
public sealed class GalleryService : IGalleryService, IDisposable
{
    private const string RemoteCatalogUrl =
        "https://raw.githubusercontent.com/DebCrafts/Willow-Tools/master/gallery/catalog.json";

    private readonly WallpaperLibrary _library;
    private readonly IWidgetHostService _widgetHostService;
    private readonly ILogger<GalleryService> _logger;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<GalleryDefinition>? _catalog;

    public GalleryService(
        WallpaperLibrary library,
        IWidgetHostService widgetHostService,
        ILogger<GalleryService> logger)
    {
        _library = library;
        _widgetHostService = widgetHostService;
        _logger = logger;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("WillowTools/1.0");
    }

    public async Task<IReadOnlyList<GalleryItem>> GetItemsAsync()
    {
        var catalog = await GetCatalogAsync();
        var installedWallpapers = _library.Scan()
            .Select(w => w.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var installedWidgets = (await _widgetHostService.GetWidgetsAsync())
            .Select(w => w.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return catalog.Select(item => new GalleryItem
        {
            Id = item.Id,
            Kind = item.Kind,
            Name = item.Name,
            Author = item.Author,
            Description = item.Description,
            Type = item.Type,
            Accent = item.Accent,
            DownloadUrl = item.DownloadUrl,
            Installed = item.Kind == "widget"
                ? installedWidgets.Contains(item.Name)
                : installedWallpapers.Contains(item.Name)
        }).ToList();
    }

    public async Task<OperationResult> InstallAsync(string itemId)
    {
        var catalog = await GetCatalogAsync();
        var item = catalog.FirstOrDefault(candidate => candidate.Id == itemId);
        if (item == null)
        {
            return OperationResult.Fail("That gallery item is no longer available.");
        }

        if (item.Kind == "widget")
        {
            return await InstallWidgetAsync(item);
        }

        return await InstallWallpaperAsync(item);
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }

    private async Task<OperationResult> InstallWallpaperAsync(GalleryDefinition item)
    {
        try
        {
            var name = Sanitize(item.Name);
            var htmlPath = Path.Combine(_library.LibraryPath, name + ".html");
            var websPath = Path.Combine(_library.LibraryPath, name + ".webs");

            if (!string.IsNullOrWhiteSpace(item.Content))
            {
                await File.WriteAllTextAsync(htmlPath, item.Content);
            }
            else if (!string.IsNullOrWhiteSpace(item.DownloadUrl))
            {
                var bytes = await _http.GetByteArrayAsync(item.DownloadUrl);
                var extension = Path.GetExtension(new Uri(item.DownloadUrl).AbsolutePath);
                if (extension.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".htm", StringComparison.OrdinalIgnoreCase))
                {
                    await File.WriteAllBytesAsync(htmlPath, bytes);
                }
                else
                {
                    var target = Path.Combine(_library.LibraryPath, name + extension);
                    await File.WriteAllBytesAsync(target, bytes);
                    _logger.LogInformation("Installed gallery wallpaper {Name} from {Url}", item.Name, item.DownloadUrl);
                    return OperationResult.Ok($"“{item.Name}” added to your wallpaper library.");
                }
            }
            else
            {
                return OperationResult.Fail("This gallery item has no content to install.");
            }

            var metadata = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["name"] = item.Name,
                ["url"] = new Uri(htmlPath).AbsoluteUri,
                ["author"] = item.Author
            }, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(websPath, metadata);

            _logger.LogInformation("Installed gallery wallpaper {Name}", item.Name);
            return OperationResult.Ok($"“{item.Name}” added to your wallpaper library.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not install gallery wallpaper {Id}", item.Id);
            return OperationResult.Fail($"Could not install the wallpaper: {ex.Message}");
        }
    }

    private async Task<OperationResult> InstallWidgetAsync(GalleryDefinition item)
    {
        try
        {
            string iniContent;
            if (!string.IsNullOrWhiteSpace(item.Content))
            {
                iniContent = item.Content;
            }
            else if (!string.IsNullOrWhiteSpace(item.DownloadUrl))
            {
                iniContent = await _http.GetStringAsync(item.DownloadUrl);
            }
            else
            {
                return OperationResult.Fail("This gallery item has no content to install.");
            }

            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WillowTools",
                "GalleryCache",
                Sanitize(item.Name));
            Directory.CreateDirectory(folder);
            var iniPath = Path.Combine(folder, Sanitize(item.Name) + ".ini");
            await File.WriteAllTextAsync(iniPath, iniContent);

            var result = await _widgetHostService.ImportRainmeterSkinAsync(iniPath, string.Empty);
            if (!result.Success)
            {
                return result;
            }

            _logger.LogInformation("Installed gallery widget {Name}", item.Name);
            return OperationResult.Ok($"“{item.Name}” imported. Add it from the Widgets page.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not install gallery widget {Id}", item.Id);
            return OperationResult.Fail($"Could not install the widget: {ex.Message}");
        }
    }

    private async Task<IReadOnlyList<GalleryDefinition>> GetCatalogAsync()
    {
        if (_catalog != null)
        {
            return _catalog;
        }

        await _gate.WaitAsync();
        try
        {
            if (_catalog != null)
            {
                return _catalog;
            }

            var builtIn = GalleryCatalog.BuiltIn;
            try
            {
                var json = await _http.GetStringAsync(RemoteCatalogUrl);
                var remote = JsonSerializer.Deserialize<RemoteCatalog>(json);
                if (remote?.Items is { Count: > 0 })
                {
                    var merged = new List<GalleryDefinition>(builtIn);
                    foreach (var entry in remote.Items)
                    {
                        var existing = merged.FirstOrDefault(x => x.Id == entry.Id);
                        var replacement = new GalleryDefinition
                        {
                            Id = entry.Id,
                            Kind = entry.Kind,
                            Name = entry.Name,
                            Author = entry.Author,
                            Description = entry.Description,
                            Type = entry.Type,
                            Accent = entry.Accent,
                            DownloadUrl = entry.DownloadUrl,
                            Content = existing?.Content ?? string.Empty
                        };

                        if (existing != null)
                        {
                            merged.Remove(existing);
                        }

                        merged.Add(replacement);
                    }

                    _catalog = merged;
                    return _catalog;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Gallery catalogue is offline; using the bundled items");
            }

            _catalog = builtIn;
            return _catalog;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Sanitize(string name)
    {
        var cleaned = name;
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            cleaned = cleaned.Replace(invalid, ' ');
        }

        return cleaned.Trim();
    }

    private sealed class RemoteCatalog
    {
        public List<RemoteItem> Items { get; set; } = new();
    }

    private sealed class RemoteItem
    {
        public string Id { get; set; } = string.Empty;
        public string Kind { get; set; } = "wallpaper";
        public string Name { get; set; } = string.Empty;
        public string Author { get; set; } = "Willow";
        public string Description { get; set; } = string.Empty;
        public string Type { get; set; } = "web";
        public string Accent { get; set; } = "#8FCBA1";
        public string DownloadUrl { get; set; } = string.Empty;
    }

    internal sealed class GalleryDefinition
    {
        public required string Id { get; init; }
        public required string Kind { get; init; }
        public required string Name { get; init; }
        public string Author { get; init; } = "Willow Studio";
        public string Description { get; init; } = string.Empty;
        public string Type { get; init; } = "web";
        public string Accent { get; init; } = "#8FCBA1";
        public string DownloadUrl { get; init; } = string.Empty;
        public string Content { get; init; } = string.Empty;
    }
}
