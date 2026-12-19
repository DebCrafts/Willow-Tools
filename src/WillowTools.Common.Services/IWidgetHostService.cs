using System.Collections.Generic;
using System.Threading.Tasks;

namespace WillowTools.Common.Services;

public interface IWidgetHostService
{
    /// <summary>
    /// Restores widgets that were active during the previous session.
    /// </summary>
    Task InitializeAsync();

    Task<IReadOnlyList<WidgetInfo>> GetWidgetsAsync();
    Task<OperationResult> LoadWidgetAsync(string widgetId, int monitorIndex, double x, double y, double width, double height, IReadOnlyDictionary<string, string>? config = null, bool autoPlace = true);
    Task<OperationResult> UnloadWidgetAsync(string widgetId);
    Task<OperationResult> DeleteWidgetAsync(string widgetId);
    Task<OperationResult> UpdateWidgetConfigAsync(string widgetId, IReadOnlyDictionary<string, string> config);
    Task<OperationResult> SetWidgetLockedAsync(string widgetId, bool locked);
    Task<OperationResult> ImportRainmeterSkinAsync(string skinPath, string destinationFolder);
    
    event EventHandler<WidgetUpdateEventArgs>? WidgetUpdated;
}

public record WidgetInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; } // "native", "rainmeter"
    public required string Path { get; init; }
    public int MonitorIndex { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public double Opacity { get; init; } = 1.0;
    public bool ClickThrough { get; init; } = false;
    public bool Locked { get; init; } = false;
    public int Layer { get; init; } = 1; // 0=Desktop, 1=Normal, 2=Topmost
    public bool IsActive { get; init; }
    public IReadOnlyDictionary<string, string> Config { get; init; } = new Dictionary<string, string>();
}

public record WidgetUpdateEventArgs(string WidgetId, WidgetUpdateType Type, WidgetInfo? Widget = null);

public enum WidgetUpdateType
{
    Loaded = 0,
    Unloaded = 1,
    ConfigChanged = 2,
    PositionChanged = 3,
    Error = 4,
    LockChanged = 5
}