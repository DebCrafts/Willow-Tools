using Grpc.Core;
using Microsoft.Extensions.Logging;
using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Core.GrpcServices;

public class TaskbarServiceImpl : GrpcCommon.TaskbarService.TaskbarServiceBase
{
    private readonly Svc.ITaskbarManager _taskbarManager;
    private readonly ILogger<TaskbarServiceImpl> _logger;

    public TaskbarServiceImpl(Svc.ITaskbarManager taskbarManager, ILogger<TaskbarServiceImpl> logger)
    {
        _taskbarManager = taskbarManager;
        _logger = logger;
    }

    public override Task<GrpcCommon.TaskbarState> GetTaskbarState(GrpcCommon.Empty request, ServerCallContext context)
    {
        var state = _taskbarManager.GetStateAsync().Result;
        return Task.FromResult(new GrpcCommon.TaskbarState
        {
            IsVisible = state.IsVisible,
            Mode = (GrpcCommon.TaskbarMode)state.Mode,
            Opacity = state.Opacity,
            Color = state.Color,
            AutoHide = state.AutoHide,
            Monitors = { state.Monitors.Select(m => new GrpcCommon.MonitorTaskbarState
            {
                MonitorIndex = m.MonitorIndex,
                DeviceName = m.DeviceName,
                IsVisible = m.IsVisible,
                Mode = (GrpcCommon.TaskbarMode)m.Mode,
                Opacity = m.Opacity
            }) }
        });
    }

    public override Task<GrpcCommon.OperationResult> SetOpacity(GrpcCommon.SetOpacityRequest request, ServerCallContext context)
    {
        var result = _taskbarManager.SetOpacityAsync(request.Opacity, request.MonitorIndex).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.OperationResult> SetMode(GrpcCommon.SetModeRequest request, ServerCallContext context)
    {
        var result = _taskbarManager.SetModeAsync((Svc.TaskbarMode)request.Mode, request.MonitorIndex).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.OperationResult> SetColor(GrpcCommon.SetColorRequest request, ServerCallContext context)
    {
        var result = _taskbarManager.SetColorAsync(request.Color, request.MonitorIndex).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.OperationResult> SetAutoHide(GrpcCommon.SetAutoHideRequest request, ServerCallContext context)
    {
        var result = _taskbarManager.SetAutoHideAsync(request.Enabled, request.MonitorIndex).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.OperationResult> SetVisible(GrpcCommon.SetVisibleRequest request, ServerCallContext context)
    {
        var result = _taskbarManager.SetVisibleAsync(request.Visible).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.OperationResult> MatchDesktopColor(GrpcCommon.MatchDesktopColorRequest request, ServerCallContext context)
    {
        var result = _taskbarManager.MatchDesktopColorAsync(request.MonitorIndex).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override async Task SubscribeTaskbarChanges(GrpcCommon.Empty request, IServerStreamWriter<GrpcCommon.TaskbarChangeEvent> responseStream, ServerCallContext context)
    {
        var tcs = new TaskCompletionSource<bool>();
        
        EventHandler<Svc.TaskbarChangeEventArgs> handler = (sender, args) =>
        {
            var evt = new GrpcCommon.TaskbarChangeEvent
            {
                Type = (GrpcCommon.TaskbarChangeType)args.Type,
                Monitor = new GrpcCommon.MonitorTaskbarState
                {
                    MonitorIndex = args.Monitor.MonitorIndex,
                    DeviceName = args.Monitor.DeviceName,
                    IsVisible = args.Monitor.IsVisible,
                    Mode = (GrpcCommon.TaskbarMode)args.Monitor.Mode,
                    Opacity = args.Monitor.Opacity
                }
            };
            
            _ = responseStream.WriteAsync(evt);
        };
        
        _taskbarManager.TaskbarChanged += handler;
        
        try
        {
            await tcs.Task;
        }
        catch (OperationCanceledException)
        {
            // Client disconnected
        }
        finally
        {
            _taskbarManager.TaskbarChanged -= handler;
        }
    }
}