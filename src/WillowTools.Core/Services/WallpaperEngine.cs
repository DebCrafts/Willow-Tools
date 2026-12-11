using System.Collections.Concurrent;
using WillowTools.Common.Services;

namespace WillowTools.Core.Services;

public class WallpaperEngine : IWallpaperEngine
{
    private readonly ConcurrentDictionary<string, WallpaperInfo> _wallpapers = new();
    private readonly ISettingsService _settingsService;
    private readonly IDisplayManager _displayManager;

    public event EventHandler<WallpaperChangedEventArgs>? WallpaperChanged;
#pragma warning disable CS0067
    public event EventHandler<WallpaperErrorEventArgs>? WallpaperError;
#pragma warning restore CS0067

    public WallpaperEngine(ISettingsService settingsService, IDisplayManager displayManager)
    {
        _settingsService = settingsService;
        _displayManager = displayManager;
        
        // Load built-in wallpapers
        InitializeBuiltInWallpapers();
    }

    private void InitializeBuiltInWallpapers()
    {
        // Add solid color wallpapers
        var colors = new[]
        {
            ("Black", "#000000"),
            ("White", "#FFFFFF"),
            ("Gray", "#808080"),
            ("Dark Blue", "#001F3F"),
            ("Dark Green", "#004D00"),
        };

        foreach (var (name, hex) in colors)
        {
            var id = $"solid-{name.ToLowerInvariant().Replace(" ", "-")}";
            _wallpapers.TryAdd(id, new WallpaperInfo
            {
                Id = id,
                Name = name,
                Path = $"color:{hex}",
                Type = WallpaperType.Image,
                Properties = new Dictionary<string, string> { ["color"] = hex }
            });
        }
    }

    public Task<IReadOnlyList<WallpaperInfo>> GetWallpapersAsync()
    {
        // Combine built-in with user wallpapers
        var wallpapers = _wallpapers.Values.ToList();
        return Task.FromResult<IReadOnlyList<WallpaperInfo>>(wallpapers.AsReadOnly());
    }

    public Task<OperationResult> SetWallpaperAsync(string wallpaperId, int monitorIndex, IReadOnlyDictionary<string, string>? properties = null)
    {
        if (!_wallpapers.TryGetValue(wallpaperId, out var wallpaper))
        {
            return Task.FromResult(OperationResult.Fail($"Wallpaper not found: {wallpaperId}"));
        }

        // In a real implementation, this would spawn a player process
        // For now, just fire the event
        var updatedWallpaper = wallpaper with 
        { 
            MonitorIndex = monitorIndex,
            IsActive = true,
            Properties = properties != null ? new Dictionary<string, string>(properties) : wallpaper.Properties
        };
        
        _wallpapers[wallpaperId] = updatedWallpaper;
        
        WallpaperChanged?.Invoke(this, new WallpaperChangedEventArgs(updatedWallpaper, monitorIndex, WallpaperChangeReason.UserAction));
        
        return Task.FromResult(OperationResult.Ok($"Wallpaper {wallpaperId} applied to monitor {monitorIndex}"));
    }

    public Task<OperationResult> CloseWallpaperAsync(int monitorIndex)
    {
        foreach (var kvp in _wallpapers)
        {
            if (kvp.Value.MonitorIndex == monitorIndex && kvp.Value.IsActive)
            {
                var updated = kvp.Value with { IsActive = false };
                _wallpapers[kvp.Key] = updated;
                WallpaperChanged?.Invoke(this, new WallpaperChangedEventArgs(updated, monitorIndex, WallpaperChangeReason.UserAction));
            }
        }
        
        return Task.FromResult(OperationResult.Ok($"Wallpaper closed on monitor {monitorIndex}"));
    }

    public Task<OperationResult> PreviewWallpaperAsync(string wallpaperId, int width, int height)
    {
        if (!_wallpapers.TryGetValue(wallpaperId, out var wallpaper))
        {
            return Task.FromResult(OperationResult.Fail($"Wallpaper not found: {wallpaperId}"));
        }

        // In a real implementation, this would generate a thumbnail
        return Task.FromResult(OperationResult.Ok("Preview generated"));
    }
}