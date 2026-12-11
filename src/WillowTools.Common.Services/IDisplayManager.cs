using System.Collections.Generic;
using System.Threading.Tasks;

namespace WillowTools.Common.Services;

public interface IDisplayManager
{
    Task<IReadOnlyList<DisplayMonitor>> GetMonitorsAsync();
    Task<VirtualScreenBounds> GetVirtualScreenBoundsAsync();
    
    event EventHandler<DisplayChangedEventArgs>? DisplayChanged;
}

public record DisplayMonitor
{
    public required string DeviceName { get; init; }
    public required string FriendlyName { get; init; }
    public int Index { get; init; }
    public bool IsPrimary { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double DpiScale { get; init; } = 1.0;
    public int RefreshRate { get; init; } = 60;
    public bool IsEnabled { get; init; } = true;
}

public record VirtualScreenBounds
{
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
}

public record DisplayChangedEventArgs(DisplayMonitor Monitor, DisplayChangeType ChangeType);

public enum DisplayChangeType
{
    Added = 0,
    Removed = 1,
    Changed = 2,
    Rearranged = 3
}