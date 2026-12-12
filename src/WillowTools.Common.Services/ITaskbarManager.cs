using System.Collections.Generic;
using System.Threading.Tasks;

namespace WillowTools.Common.Services;

public interface ITaskbarManager
{
    Task<TaskbarState> GetStateAsync();
    Task<OperationResult> SetOpacityAsync(int opacity, int monitorIndex = -1);
    Task<OperationResult> SetModeAsync(TaskbarMode mode, int monitorIndex = -1);
    Task<OperationResult> SetColorAsync(string color, int monitorIndex = -1);
    Task<OperationResult> SetAutoHideAsync(bool enabled, int monitorIndex = -1);
    Task<OperationResult> SetVisibleAsync(bool visible);
    Task<OperationResult> MatchDesktopColorAsync(int monitorIndex = -1);
    
    event EventHandler<TaskbarChangeEventArgs>? TaskbarChanged;
}

public record TaskbarState
{
    public bool IsVisible { get; init; } = true;
    public TaskbarMode Mode { get; init; } = TaskbarMode.None;
    public int Opacity { get; init; } = 100;
    public string Color { get; init; } = "#000000";
    public bool AutoHide { get; init; } = false;
    public IReadOnlyList<MonitorTaskbarState> Monitors { get; init; } = new List<MonitorTaskbarState>();
}

public record MonitorTaskbarState
{
    public int MonitorIndex { get; init; }
    public required string DeviceName { get; init; }
    public bool IsVisible { get; init; } = true;
    public TaskbarMode Mode { get; init; } = TaskbarMode.None;
    public int Opacity { get; init; } = 100;
}

// TaskbarMode is defined in ISettingsService.cs

public record TaskbarChangeEventArgs(TaskbarChangeType Type, MonitorTaskbarState Monitor);

public enum TaskbarChangeType
{
    ModeChanged = 0,
    OpacityChanged = 1,
    ColorChanged = 2,
    VisibilityChanged = 3,
    AutoHideChanged = 4,
    ExplorerRestarted = 5
}