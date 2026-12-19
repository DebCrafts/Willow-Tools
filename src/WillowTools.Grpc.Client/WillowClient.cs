using Grpc.Core;
using GrpcDotNetNamedPipes;
using WillowTools.Common;
using WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Grpc.Client;

/// <summary>
/// Typed, convenience-oriented wrapper around the Core gRPC services over a
/// named pipe. Used by the WinUI dashboard and the CLI.
/// </summary>
public sealed class WillowClient : IDisposable
{
    public const string DefaultPipeName = "WillowToolsGrpcPipe";

    private readonly NamedPipeChannel _channel;

    public WillowClient(string pipeName = DefaultPipeName)
    {
        // Fail fast when Core is offline so the dashboard can show its
        // connecting state instead of blocking on a 30 second pipe timeout.
        _channel = new NamedPipeChannel(
            ".",
            pipeName,
            new NamedPipeChannelOptions { ConnectionTimeout = 1200 });
        Desktop = new GrpcCommon.DesktopService.DesktopServiceClient(_channel);
        Settings = new GrpcCommon.SettingsService.SettingsServiceClient(_channel);
        Displays = new GrpcCommon.DisplayService.DisplayServiceClient(_channel);
        Widgets = new GrpcCommon.WidgetService.WidgetServiceClient(_channel);
        Taskbar = new GrpcCommon.TaskbarService.TaskbarServiceClient(_channel);
        Commands = new GrpcCommon.Commands.CommandsClient(_channel);
        Profiles = new GrpcCommon.ProfileService.ProfileServiceClient(_channel);
        Gallery = new GrpcCommon.GalleryService.GalleryServiceClient(_channel);
    }

    public GrpcCommon.DesktopService.DesktopServiceClient Desktop { get; }

    public GrpcCommon.SettingsService.SettingsServiceClient Settings { get; }

    public GrpcCommon.DisplayService.DisplayServiceClient Displays { get; }

    public GrpcCommon.WidgetService.WidgetServiceClient Widgets { get; }

    public GrpcCommon.TaskbarService.TaskbarServiceClient Taskbar { get; }

    public GrpcCommon.Commands.CommandsClient Commands { get; }

    public GrpcCommon.ProfileService.ProfileServiceClient Profiles { get; }

    public GrpcCommon.GalleryService.GalleryServiceClient Gallery { get; }

    /// <summary>
    /// Pings the Core process. Returns false when it is not running.
    /// </summary>
    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var options = new CallOptions(deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: cancellationToken);
            await Displays.GetScreensAsync(new GrpcCommon.Empty(), options);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Waits for Core, launching it from the development/install location when
    /// it is not already running.
    /// </summary>
    public async Task<bool> EnsureCoreAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (await PingAsync(cancellationToken))
        {
            return true;
        }

        StartCore();

        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(400, cancellationToken);
            if (await PingAsync(cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    public static bool StartCore()
    {
        var path = AppPaths.FindProjectExecutable("WillowTools.Core", "WILLOWTOOLS_CORE_PATH");
        return AppPaths.TryStartExecutable(path, "--background");
    }

    public async Task<IReadOnlyList<GrpcCommon.DisplayMonitor>> GetDisplaysAsync()
    {
        var result = await Displays.GetScreensAsync(new GrpcCommon.Empty());
        return result.Monitors.ToList();
    }

    public async Task<IReadOnlyList<GrpcCommon.WallpaperInfo>> GetWallpapersAsync()
    {
        var result = await Desktop.GetWallpapersAsync(new GrpcCommon.Empty());
        return result.Wallpapers.ToList();
    }

    public async Task<OperationResult> SetWallpaperAsync(
        string wallpaperId,
        int monitorIndex,
        IReadOnlyDictionary<string, string>? properties = null)
    {
        var request = new GrpcCommon.SetWallpaperRequest
        {
            WallpaperId = wallpaperId,
            MonitorIndex = monitorIndex
        };

        if (properties != null)
        {
            foreach (var pair in properties)
            {
                request.Properties[pair.Key] = pair.Value;
            }
        }

        var result = await Desktop.SetWallpaperAsync(request);
        return result.ToOperationResult();
    }

    public async Task<OperationResult> UpdateWallpaperSettingsAsync(
        string wallpaperId,
        int monitorIndex,
        IReadOnlyDictionary<string, string> properties)
    {
        var request = new GrpcCommon.UpdateWallpaperSettingsRequest
        {
            WallpaperId = wallpaperId,
            MonitorIndex = monitorIndex
        };
        foreach (var pair in properties)
        {
            request.Properties[pair.Key] = pair.Value;
        }

        var result = await Desktop.UpdateWallpaperSettingsAsync(request);
        return result.ToOperationResult();
    }

    public async Task<OperationResult> CloseWallpaperAsync(int monitorIndex)
    {
        var result = await Desktop.CloseWallpaperAsync(new GrpcCommon.CloseWallpaperRequest { MonitorIndex = monitorIndex });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> DeleteWallpaperAsync(string wallpaperId)
    {
        var result = await Desktop.DeleteWallpaperAsync(new GrpcCommon.DeleteWallpaperRequest { WallpaperId = wallpaperId });
        return result.ToOperationResult();
    }

    public async Task<IReadOnlyList<GrpcCommon.WidgetInfo>> GetWidgetsAsync()
    {
        var result = await Widgets.GetWidgetsAsync(new GrpcCommon.Empty());
        return result.Widgets.ToList();
    }

    public async Task<OperationResult> LoadWidgetAsync(string widgetId, int monitorIndex, double x = 0, double y = 0, double width = 0, double height = 0, bool autoPlace = true)
    {
        var result = await Widgets.LoadWidgetAsync(new GrpcCommon.LoadWidgetRequest
        {
            WidgetId = widgetId,
            MonitorIndex = monitorIndex,
            X = x,
            Y = y,
            Width = width,
            Height = height,
            AutoPlace = autoPlace
        });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> UnloadWidgetAsync(string widgetId)
    {
        var result = await Widgets.UnloadWidgetAsync(new GrpcCommon.UnloadWidgetRequest { WidgetId = widgetId });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> DeleteWidgetAsync(string widgetId)
    {
        var result = await Widgets.DeleteWidgetAsync(new GrpcCommon.DeleteWidgetRequest { WidgetId = widgetId });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> SetWidgetLockedAsync(string widgetId, bool locked)
    {
        var result = await Widgets.SetWidgetLockedAsync(new GrpcCommon.SetWidgetLockedRequest
        {
            WidgetId = widgetId,
            Locked = locked
        });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> ImportRainmeterSkinAsync(string path)
    {
        var result = await Widgets.ImportRainmeterSkinAsync(new GrpcCommon.ImportRainmeterRequest { SkinPath = path });
        return result.ToOperationResult();
    }

    public async Task<GrpcCommon.TaskbarState> GetTaskbarStateAsync()
    {
        return await Taskbar.GetTaskbarStateAsync(new GrpcCommon.Empty());
    }

    public async Task<OperationResult> SetTaskbarOpacityAsync(int opacity, int monitorIndex = -1)
    {
        var result = await Taskbar.SetOpacityAsync(new GrpcCommon.SetOpacityRequest
        {
            Opacity = opacity,
            MonitorIndex = monitorIndex
        });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> SetTaskbarModeAsync(TaskbarMode mode, int monitorIndex = -1)
    {
        var result = await Taskbar.SetModeAsync(new GrpcCommon.SetModeRequest
        {
            Mode = (GrpcCommon.TaskbarMode)mode,
            MonitorIndex = monitorIndex
        });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> SetTaskbarColorAsync(string color, int monitorIndex = -1)
    {
        var result = await Taskbar.SetColorAsync(new GrpcCommon.SetColorRequest
        {
            Color = color,
            MonitorIndex = monitorIndex
        });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> SetTaskbarAutoHideAsync(bool enabled)
    {
        var result = await Taskbar.SetAutoHideAsync(new GrpcCommon.SetAutoHideRequest { Enabled = enabled });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> SetTaskbarVisibleAsync(bool visible)
    {
        var result = await Taskbar.SetVisibleAsync(new GrpcCommon.SetVisibleRequest { Visible = visible });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> MatchTaskbarColorAsync(int monitorIndex = -1)
    {
        var result = await Taskbar.MatchDesktopColorAsync(
            new GrpcCommon.MatchDesktopColorRequest { MonitorIndex = monitorIndex });
        return result.ToOperationResult();
    }

    public async Task<GrpcCommon.SettingsModel> GetSettingsAsync()
    {
        return await Settings.GetSettingsAsync(new GrpcCommon.Empty());
    }

    public async Task<OperationResult> UpdateSettingsAsync(GrpcCommon.SettingsModel settings)
    {
        var result = await Settings.UpdateSettingsAsync(settings);
        return result.ToOperationResult();
    }

    public async Task<OperationResult> ResetSettingsAsync()
    {
        var result = await Settings.ResetSettingsAsync(new GrpcCommon.Empty());
        return result.ToOperationResult();
    }

    public async Task<string> ExportSettingsAsync()
    {
        var result = await Settings.ExportSettingsAsync(new GrpcCommon.Empty());
        return result.Json;
    }

    public async Task<OperationResult> ImportSettingsAsync(string json)
    {
        var result = await Settings.ImportSettingsAsync(new GrpcCommon.ImportSettingsRequest { Json = json });
        return result.ToOperationResult();
    }

    public async Task<IReadOnlyList<GrpcCommon.ProfileSummary>> GetProfilesAsync()
    {
        var result = await Profiles.GetProfilesAsync(new GrpcCommon.Empty());
        return result.Profiles.ToList();
    }

    public async Task<OperationResult> SaveProfileAsync(string name, string description = "")
    {
        var result = await Profiles.SaveProfileAsync(new GrpcCommon.SaveProfileRequest
        {
            Name = name,
            Description = description
        });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> ApplyProfileAsync(string profileId)
    {
        var result = await Profiles.ApplyProfileAsync(new GrpcCommon.ApplyProfileRequest { ProfileId = profileId });
        return result.ToOperationResult();
    }

    public async Task<OperationResult> DeleteProfileAsync(string profileId)
    {
        var result = await Profiles.DeleteProfileAsync(new GrpcCommon.DeleteProfileRequest { ProfileId = profileId });
        return result.ToOperationResult();
    }

    public async Task<IReadOnlyList<GrpcCommon.ScheduleEntry>> GetScheduleAsync()
    {
        var result = await Profiles.GetScheduleAsync(new GrpcCommon.Empty());
        return result.Entries.ToList();
    }

    public async Task<OperationResult> UpdateScheduleAsync(IEnumerable<GrpcCommon.ScheduleEntry> entries)
    {
        var model = new GrpcCommon.ScheduleModel();
        model.Entries.AddRange(entries);
        var result = await Profiles.UpdateScheduleAsync(model);
        return result.ToOperationResult();
    }

    public async Task<IReadOnlyList<GrpcCommon.GalleryItem>> GetGalleryAsync()
    {
        var result = await Gallery.GetGalleryAsync(new GrpcCommon.Empty());
        return result.Items.ToList();
    }

    public async Task<OperationResult> InstallGalleryItemAsync(string itemId)
    {
        var result = await Gallery.InstallItemAsync(new GrpcCommon.InstallGalleryItemRequest { ItemId = itemId });
        return result.ToOperationResult();
    }

    public void Dispose()
    {
        // NamedPipeChannel opens a per-call pipe and has no shared connection to
        // tear down; the method exists so callers can use `using`.
    }
}
