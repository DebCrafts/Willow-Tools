using System.IO;
using System.Net.Http;
using System.Text;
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

    private static readonly JsonSerializerOptions MetadataOptions = new() { WriteIndented = true };
    private static readonly char[] InvalidFileNameCharsArray = Path.GetInvalidFileNameChars();
    private static readonly HashSet<char> InvalidFileNameChars = new(InvalidFileNameCharsArray);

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
        var catalogTask = GetCatalogAsync();
        var wallpapersTask = _library.ScanAsync();
        var widgetsTask = _widgetHostService.GetWidgetsAsync();
        await Task.WhenAll(catalogTask, wallpapersTask, widgetsTask).ConfigureAwait(false);

        var catalog = await catalogTask.ConfigureAwait(false);
        var installedWallpapers = (await wallpapersTask.ConfigureAwait(false))
            .Select(w => w.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var installedWidgets = (await widgetsTask.ConfigureAwait(false))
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
                    _library.Invalidate();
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
            }, MetadataOptions);
            await File.WriteAllTextAsync(websPath, metadata);

            _library.Invalidate();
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
            await Task.Run(() =>
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }

                Directory.CreateDirectory(folder);
            }).ConfigureAwait(false);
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
                var json = await _http.GetStringAsync(RemoteCatalogUrl).ConfigureAwait(false);
                var remote = JsonSerializer.Deserialize<RemoteCatalog>(json);
                if (remote?.Items is { Count: > 0 })
                {
                    _catalog = MergeRemoteCatalog(builtIn, remote.Items);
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

    private static IReadOnlyList<GalleryDefinition> MergeRemoteCatalog(
        IReadOnlyList<GalleryDefinition> builtIn,
        IReadOnlyList<RemoteItem> remoteItems)
    {
        var builtInById = new Dictionary<string, GalleryDefinition>(StringComparer.Ordinal);
        foreach (var item in builtIn)
        {
            builtInById.TryAdd(item.Id, item);
        }

        var replacements = new Dictionary<string, (int Index, GalleryDefinition Item)>(StringComparer.Ordinal);
        for (var i = 0; i < remoteItems.Count; i++)
        {
            var entry = remoteItems[i];
            builtInById.TryGetValue(entry.Id, out var existing);
            replacements[entry.Id] = (i, new GalleryDefinition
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
            });
        }

        var merged = new List<GalleryDefinition>(builtIn.Count + replacements.Count);
        foreach (var item in builtIn)
        {
            if (!replacements.ContainsKey(item.Id))
            {
                merged.Add(item);
            }
        }

        foreach (var replacement in replacements.Values.OrderBy(value => value.Index))
        {
            merged.Add(replacement.Item);
        }

        return merged;
    }

    private static string Sanitize(string name)
    {
        if (name.IndexOfAny(InvalidFileNameCharsArray) < 0)
        {
            return name.Trim();
        }

        var builder = new StringBuilder(name.Length);
        foreach (var character in name)
        {
            builder.Append(InvalidFileNameChars.Contains(character) ? ' ' : character);
        }

        return builder.ToString().Trim();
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
