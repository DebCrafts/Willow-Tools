using System.Threading.Channels;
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

    public override async Task<GrpcCommon.TaskbarState> GetTaskbarState(GrpcCommon.Empty request, ServerCallContext context)
    {
        var state = await _taskbarManager.GetStateAsync().ConfigureAwait(false);
        return new GrpcCommon.TaskbarState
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
        };
    }

    public override async Task<GrpcCommon.OperationResult> SetOpacity(GrpcCommon.SetOpacityRequest request, ServerCallContext context)
    {
        var result = await _taskbarManager.SetOpacityAsync(request.Opacity, request.MonitorIndex).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> SetMode(GrpcCommon.SetModeRequest request, ServerCallContext context)
    {
        var result = await _taskbarManager.SetModeAsync((Svc.TaskbarMode)request.Mode, request.MonitorIndex).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> SetColor(GrpcCommon.SetColorRequest request, ServerCallContext context)
    {
        var result = await _taskbarManager.SetColorAsync(request.Color, request.MonitorIndex).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> SetAutoHide(GrpcCommon.SetAutoHideRequest request, ServerCallContext context)
    {
        var result = await _taskbarManager.SetAutoHideAsync(request.Enabled, request.MonitorIndex).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> SetVisible(GrpcCommon.SetVisibleRequest request, ServerCallContext context)
    {
        var result = await _taskbarManager.SetVisibleAsync(request.Visible).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> MatchDesktopColor(GrpcCommon.MatchDesktopColorRequest request, ServerCallContext context)
    {
        var result = await _taskbarManager.MatchDesktopColorAsync(request.MonitorIndex).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task SubscribeTaskbarChanges(GrpcCommon.Empty request, IServerStreamWriter<GrpcCommon.TaskbarChangeEvent> responseStream, ServerCallContext context)
    {
        var cancellationToken = context.CancellationToken;
        var channel = Channel.CreateUnbounded<GrpcCommon.TaskbarChangeEvent>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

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

            channel.Writer.TryWrite(evt);
        };

        _taskbarManager.TaskbarChanged += handler;

        try
        {
            await ServerStreamPump.PumpAsync(channel.Reader, responseStream, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _taskbarManager.TaskbarChanged -= handler;
            channel.Writer.TryComplete();
        }
    }
}
