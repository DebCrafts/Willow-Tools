using System.Collections.Generic;
using System.Threading.Tasks;

namespace WillowTools.Common.Services;

/// <summary>
/// Browses the curated Willow gallery and installs wallpapers or widget skins
/// into the local library.
/// </summary>
public interface IGalleryService
{
    /// <summary>Returns gallery entries annotated with installation state.</summary>
    Task<IReadOnlyList<GalleryItem>> GetItemsAsync();

    /// <summary>Installs a gallery item into the local library.</summary>
    Task<OperationResult> InstallAsync(string itemId);
}

/// <summary>One downloadable gallery entry.</summary>
public record GalleryItem
{
    public required string Id { get; init; }
    public required string Kind { get; init; } // "wallpaper" or "widget"
    public required string Name { get; init; }
    public string Author { get; init; } = "Willow";
    public string Description { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public string Accent { get; init; } = "#8FCBA1";
    public bool Installed { get; init; }
    public string DownloadUrl { get; init; } = string.Empty;
}
