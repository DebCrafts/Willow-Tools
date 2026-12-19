using System.Collections.Generic;
using System.Threading.Tasks;

namespace WillowTools.Common.Services;

public interface ISettingsService
{
    /// <summary>
    /// The latest settings snapshot, safe to read without blocking or awaiting.
    /// </summary>
    SettingsModel CurrentSettings { get; }

    Task<SettingsModel> GetSettingsAsync();
    Task<OperationResult> UpdateSettingsAsync(SettingsModel settings);
    Task<OperationResult> ResetSettingsAsync();
    Task<ApplicationRulesModel> GetApplicationRulesAsync();
    Task<OperationResult> UpdateApplicationRulesAsync(ApplicationRulesModel rules);
    Task<string> ExportSettingsAsync();
    Task<OperationResult> ImportSettingsAsync(string json);
    
    event EventHandler<SettingsChangedEventArgs>? SettingsChanged;
}

public record SettingsChangedEventArgs(string Section);

public record SettingsModel
{
    // General
    public bool StartMinimized { get; init; } = false;
    public bool StartWithWindows { get; init; } = false;
    public bool CheckUpdates { get; init; } = true;
    public string Theme { get; init; } = "system"; // system, light, dark
    public string Language { get; init; } = "en";

    // Performance
    public bool PauseOnFullscreen { get; init; } = true;
    public bool PauseOnBattery { get; init; } = true;
    public int MaxFps { get; init; } = 60;
    public bool HardwareAcceleration { get; init; } = true;

    // Wallpaper
    public WallpaperArrangement Arrangement { get; init; } = WallpaperArrangement.PerMonitor;
    public bool SlideshowEnabled { get; init; } = false;
    public int SlideshowIntervalSeconds { get; init; } = 300;
    public SlideshowTransition Transition { get; init; } = SlideshowTransition.Crossfade;

    // Taskbar
    public TaskbarSettings Taskbar { get; init; } = new();

    // Widgets
    public WidgetSettings Widgets { get; init; } = new();
}

public enum WallpaperArrangement
{
    PerMonitor = 0,
    Span = 1,
    Clone = 2
}

public enum SlideshowTransition
{
    None = 0,
    Crossfade = 1,
    Slide = 2,
    Zoom = 3
}

public record TaskbarSettings
{
    public bool Enabled { get; init; } = true;
    public TaskbarMode Mode { get; init; } = TaskbarMode.None;
    public int Opacity { get; init; } = 100; // 0-100
    public string Color { get; init; } = "#000000"; // hex
    public bool PerMonitor { get; init; } = false;
    public bool AutoHide { get; init; } = false;
    public bool HideOnFullscreen { get; init; } = false;
    public bool RestoreOnExplorerRestart { get; init; } = true;
}

public enum TaskbarMode
{
    None = 0,
    Clear = 1,
    Blur = 2,
    Acrylic = 3,
    Fluent = 4,
    Color = 5,
    Wallpaper = 6
}

public record WidgetSettings
{
    public bool Enabled { get; init; } = true;
    public bool ClickThrough { get; init; } = false;
    public int Layer { get; init; } = 1; // 0=Desktop, 1=Normal, 2=Topmost
    public bool ShowOnAllMonitors { get; init; } = true;
}

public record ApplicationRulesModel
{
    public IReadOnlyDictionary<string, ApplicationRule> Rules { get; init; } = new Dictionary<string, ApplicationRule>();
}

public record ApplicationRule
{
    public required string ProcessName { get; init; }
    public WallpaperAction Action { get; init; }
}

public enum WallpaperAction
{
    Pause = 0,
    Continue = 1,
    Hide = 2
}