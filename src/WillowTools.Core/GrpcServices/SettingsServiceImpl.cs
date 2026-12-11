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

    public override Task<GrpcCommon.SettingsModel> GetSettings(GrpcCommon.Empty request, ServerCallContext context)
    {
        var settings = _settingsService.GetSettingsAsync().Result;
        return Task.FromResult(MapToGrpc(settings));
    }

    public override Task<GrpcCommon.OperationResult> UpdateSettings(GrpcCommon.SettingsModel request, ServerCallContext context)
    {
        var settings = MapFromGrpc(request);
        var result = _settingsService.UpdateSettingsAsync(settings).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.OperationResult> ResetSettings(GrpcCommon.Empty request, ServerCallContext context)
    {
        var result = _settingsService.ResetSettingsAsync().Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.ApplicationRulesModel> GetApplicationRules(GrpcCommon.Empty request, ServerCallContext context)
    {
        var rules = _settingsService.GetApplicationRulesAsync().Result;
        return Task.FromResult(MapRulesToGrpc(rules));
    }

    public override Task<GrpcCommon.OperationResult> UpdateApplicationRules(GrpcCommon.ApplicationRulesModel request, ServerCallContext context)
    {
        var rules = MapRulesFromGrpc(request);
        var result = _settingsService.UpdateApplicationRulesAsync(rules).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.SettingsExport> ExportSettings(GrpcCommon.Empty request, ServerCallContext context)
    {
        var json = _settingsService.ExportSettingsAsync().Result;
        return Task.FromResult(new GrpcCommon.SettingsExport { Json = json });
    }

    public override Task<GrpcCommon.OperationResult> ImportSettings(GrpcCommon.ImportSettingsRequest request, ServerCallContext context)
    {
        var result = _settingsService.ImportSettingsAsync(request.Json).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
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