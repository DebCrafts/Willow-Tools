using System.Collections.Generic;
using System.Threading.Tasks;

namespace WillowTools.Common.Services;

public interface IWallpaperEngine
{
    Task<IReadOnlyList<WallpaperInfo>> GetWallpapersAsync();
    Task<IReadOnlyDictionary<int, WallpaperInfo>> GetActiveWallpapersAsync();
    Task<OperationResult> SetWallpaperAsync(string wallpaperId, int monitorIndex, IReadOnlyDictionary<string, string>? properties = null);
    Task<OperationResult> UpdateWallpaperSettingsAsync(string wallpaperId, int monitorIndex, IReadOnlyDictionary<string, string> properties);
    Task<OperationResult> CloseWallpaperAsync(int monitorIndex);
    Task<OperationResult> DeleteWallpaperAsync(string wallpaperId);
    
    event EventHandler<WallpaperChangedEventArgs>? WallpaperChanged;
    event EventHandler<WallpaperErrorEventArgs>? WallpaperError;
}

public record WallpaperInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required WallpaperType Type { get; init; }
    public int MonitorIndex { get; init; }
    public bool IsActive { get; init; }
    public string? ThumbnailPath { get; init; }
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>();
}

public enum WallpaperType
{
    Unknown = 0,
    Image = 1,
    Video = 2,
    Web = 3,
    Gif = 4,
    Slideshow = 5,
    Application = 6
}

public record WallpaperChangedEventArgs(WallpaperInfo Wallpaper, int MonitorIndex, WallpaperChangeReason Reason);

public enum WallpaperChangeReason
{
    UserAction = 0,
    PlaybackRule = 1,
    MonitorChange = 2,
    Startup = 3
}

public record WallpaperErrorEventArgs(string WallpaperId, string ErrorMessage);

public record OperationResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    
    public static OperationResult Ok(string message = "") => new() { Success = true, Message = message };
    public static OperationResult Fail(string message) => new() { Success = false, Message = message };
}