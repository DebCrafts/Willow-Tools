using Grpc.Core;
using Microsoft.Extensions.Logging;
using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Core.GrpcServices;

public class SettingsServiceImpl : GrpcCommon.SettingsService.SettingsServiceBase
{
    private readonly Svc.ISettingsService _settingsService;
    private readonly ILogger<SettingsServiceImpl> _logger;

    public SettingsServiceImpl(Svc.ISettingsService settingsService, ILogger<SettingsServiceImpl> logger)
    {
        _settingsService = settingsService;
        _logger = logger;
    }

    public override async Task<GrpcCommon.SettingsModel> GetSettings(GrpcCommon.Empty request, ServerCallContext context)
    {
        var settings = await _settingsService.GetSettingsAsync().ConfigureAwait(false);
        return MapToGrpc(settings);
    }

    public override async Task<GrpcCommon.OperationResult> UpdateSettings(GrpcCommon.SettingsModel request, ServerCallContext context)
    {
        var settings = MapFromGrpc(request);
        var result = await _settingsService.UpdateSettingsAsync(settings).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> ResetSettings(GrpcCommon.Empty request, ServerCallContext context)
    {
        var result = await _settingsService.ResetSettingsAsync().ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.ApplicationRulesModel> GetApplicationRules(GrpcCommon.Empty request, ServerCallContext context)
    {
        var rules = await _settingsService.GetApplicationRulesAsync().ConfigureAwait(false);
        return MapRulesToGrpc(rules);
    }

    public override async Task<GrpcCommon.OperationResult> UpdateApplicationRules(GrpcCommon.ApplicationRulesModel request, ServerCallContext context)
    {
        var rules = MapRulesFromGrpc(request);
        var result = await _settingsService.UpdateApplicationRulesAsync(rules).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.SettingsExport> ExportSettings(GrpcCommon.Empty request, ServerCallContext context)
    {
        var json = await _settingsService.ExportSettingsAsync().ConfigureAwait(false);
        return new GrpcCommon.SettingsExport { Json = json };
    }

    public override async Task<GrpcCommon.OperationResult> ImportSettings(GrpcCommon.ImportSettingsRequest request, ServerCallContext context)
    {
        var result = await _settingsService.ImportSettingsAsync(request.Json).ConfigureAwait(false);
        return result.ToGrpc();
    }

    private GrpcCommon.SettingsModel MapToGrpc(Svc.SettingsModel settings)
    {
        return new GrpcCommon.SettingsModel
        {
            StartMinimized = settings.StartMinimized,
            StartWithWindows = settings.StartWithWindows,
            CheckUpdates = settings.CheckUpdates,
            Theme = settings.Theme,
            Language = settings.Language,
            PauseOnFullscreen = settings.PauseOnFullscreen,
            PauseOnBattery = settings.PauseOnBattery,
            MaxFps = settings.MaxFps,
            HardwareAcceleration = settings.HardwareAcceleration,
            Arrangement = (GrpcCommon.WallpaperArrangement)settings.Arrangement,
            SlideshowEnabled = settings.SlideshowEnabled,
            SlideshowIntervalSeconds = settings.SlideshowIntervalSeconds,
            Transition = (GrpcCommon.SlideshowTransition)settings.Transition,
            Taskbar = new GrpcCommon.TaskbarSettings
            {
                Enabled = settings.Taskbar.Enabled,
                Mode = (GrpcCommon.TaskbarMode)settings.Taskbar.Mode,
                Opacity = settings.Taskbar.Opacity,
                Color = settings.Taskbar.Color,
                PerMonitor = settings.Taskbar.PerMonitor,
                AutoHide = settings.Taskbar.AutoHide,
                HideOnFullscreen = settings.Taskbar.HideOnFullscreen,
                RestoreOnExplorerRestart = settings.Taskbar.RestoreOnExplorerRestart
            },
            Widgets = new GrpcCommon.WidgetSettings
            {
                Enabled = settings.Widgets.Enabled,
                ClickThrough = settings.Widgets.ClickThrough,
                Layer = settings.Widgets.Layer,
                ShowOnAllMonitors = settings.Widgets.ShowOnAllMonitors
            }
        };
    }

    private Svc.SettingsModel MapFromGrpc(GrpcCommon.SettingsModel settings)
    {
        return new Svc.SettingsModel
        {
            StartMinimized = settings.StartMinimized,
            StartWithWindows = settings.StartWithWindows,
            CheckUpdates = settings.CheckUpdates,
            Theme = settings.Theme,
            Language = settings.Language,
            PauseOnFullscreen = settings.PauseOnFullscreen,
            PauseOnBattery = settings.PauseOnBattery,
            MaxFps = settings.MaxFps,
            HardwareAcceleration = settings.HardwareAcceleration,
            Arrangement = (Svc.WallpaperArrangement)settings.Arrangement,
            SlideshowEnabled = settings.SlideshowEnabled,
            SlideshowIntervalSeconds = settings.SlideshowIntervalSeconds,
            Transition = (Svc.SlideshowTransition)settings.Transition,
            Taskbar = new Svc.TaskbarSettings
            {
                Enabled = settings.Taskbar.Enabled,
                Mode = (Svc.TaskbarMode)settings.Taskbar.Mode,
                Opacity = settings.Taskbar.Opacity,
                Color = settings.Taskbar.Color,
                PerMonitor = settings.Taskbar.PerMonitor,
                AutoHide = settings.Taskbar.AutoHide,
                HideOnFullscreen = settings.Taskbar.HideOnFullscreen,
                RestoreOnExplorerRestart = settings.Taskbar.RestoreOnExplorerRestart
            },
            Widgets = new Svc.WidgetSettings
            {
                Enabled = settings.Widgets.Enabled,
                ClickThrough = settings.Widgets.ClickThrough,
                Layer = settings.Widgets.Layer,
                ShowOnAllMonitors = settings.Widgets.ShowOnAllMonitors
            }
        };
    }

    private GrpcCommon.ApplicationRulesModel MapRulesToGrpc(Svc.ApplicationRulesModel rules)
    {
        var grpcRules = new GrpcCommon.ApplicationRulesModel();
        foreach (var kvp in rules.Rules)
        {
            grpcRules.Rules[kvp.Key] = new GrpcCommon.ApplicationRule
            {
                ProcessName = kvp.Value.ProcessName,
                Action = (GrpcCommon.WallpaperAction)kvp.Value.Action
            };
        }
        return grpcRules;
    }

    private Svc.ApplicationRulesModel MapRulesFromGrpc(GrpcCommon.ApplicationRulesModel rules)
    {
        var dict = new Dictionary<string, Svc.ApplicationRule>();
        foreach (var kvp in rules.Rules)
        {
            dict[kvp.Key] = new Svc.ApplicationRule
            {
                ProcessName = kvp.Value.ProcessName,
                Action = (Svc.WallpaperAction)kvp.Value.Action
            };
        }
        return new Svc.ApplicationRulesModel { Rules = dict };
    }
}
