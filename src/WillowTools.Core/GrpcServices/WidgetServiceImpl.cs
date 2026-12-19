using System.Threading.Channels;
using Grpc.Core;
using Microsoft.Extensions.Logging;
using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Core.GrpcServices;

public class WidgetServiceImpl : GrpcCommon.WidgetService.WidgetServiceBase
{
    private readonly Svc.IWidgetHostService _widgetHost;
    private readonly ILogger<WidgetServiceImpl> _logger;

    public WidgetServiceImpl(Svc.IWidgetHostService widgetHost, ILogger<WidgetServiceImpl> logger)
    {
        _widgetHost = widgetHost;
        _logger = logger;
    }

    public override async Task<GrpcCommon.WidgetList> GetWidgets(GrpcCommon.Empty request, ServerCallContext context)
    {
        var widgets = await _widgetHost.GetWidgetsAsync().ConfigureAwait(false);
        var response = new GrpcCommon.WidgetList();
        response.Widgets.AddRange(widgets.Select(w => new GrpcCommon.WidgetInfo
        {
            Id = w.Id,
            Name = w.Name,
            Type = w.Type,
            Path = w.Path,
            MonitorIndex = w.MonitorIndex,
            X = w.X,
            Y = w.Y,
            Width = w.Width,
            Height = w.Height,
            Opacity = w.Opacity,
            ClickThrough = w.ClickThrough,
            Locked = w.Locked,
            Layer = w.Layer,
            IsActive = w.IsActive,
            Config = { new Dictionary<string, string>(w.Config) }
        }));
        return response;
    }

    public override async Task<GrpcCommon.OperationResult> LoadWidget(GrpcCommon.LoadWidgetRequest request, ServerCallContext context)
    {
        var result = await _widgetHost.LoadWidgetAsync(
            request.WidgetId,
            request.MonitorIndex,
            request.X,
            request.Y,
            request.Width,
            request.Height,
            request.Config.ToDictionary(x => x.Key, x => x.Value),
            request.AutoPlace).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> UnloadWidget(GrpcCommon.UnloadWidgetRequest request, ServerCallContext context)
    {
        var result = await _widgetHost.UnloadWidgetAsync(request.WidgetId).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> DeleteWidget(GrpcCommon.DeleteWidgetRequest request, ServerCallContext context)
    {
        var result = await _widgetHost.DeleteWidgetAsync(request.WidgetId).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> UpdateWidgetConfig(GrpcCommon.UpdateWidgetConfigRequest request, ServerCallContext context)
    {
        var result = await _widgetHost.UpdateWidgetConfigAsync(
            request.WidgetId,
            request.Config.ToDictionary(x => x.Key, x => x.Value)).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task SubscribeWidgetUpdates(GrpcCommon.Empty request, IServerStreamWriter<GrpcCommon.WidgetUpdateEvent> responseStream, ServerCallContext context)
    {
        var cancellationToken = context.CancellationToken;
        var channel = Channel.CreateUnbounded<GrpcCommon.WidgetUpdateEvent>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        EventHandler<Svc.WidgetUpdateEventArgs> handler = (sender, args) =>
        {
            var evt = new GrpcCommon.WidgetUpdateEvent
            {
                WidgetId = args.WidgetId,
                Type = (GrpcCommon.WidgetUpdateType)args.Type
            };

            if (args.Widget != null)
            {
                evt.Widget = new GrpcCommon.WidgetInfo
                {
                    Id = args.Widget.Id,
                    Name = args.Widget.Name,
                    Type = args.Widget.Type,
                    Path = args.Widget.Path,
                    MonitorIndex = args.Widget.MonitorIndex,
                    X = args.Widget.X,
                    Y = args.Widget.Y,
                    Width = args.Widget.Width,
                    Height = args.Widget.Height,
                    Opacity = args.Widget.Opacity,
                    ClickThrough = args.Widget.ClickThrough,
                    Locked = args.Widget.Locked,
                    Layer = args.Widget.Layer,
                    IsActive = args.Widget.IsActive,
                    Config = { new Dictionary<string, string>(args.Widget.Config) }
                };
            }

            channel.Writer.TryWrite(evt);
        };

        _widgetHost.WidgetUpdated += handler;

        try
        {
            await ServerStreamPump.PumpAsync(channel.Reader, responseStream, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _widgetHost.WidgetUpdated -= handler;
            channel.Writer.TryComplete();
        }
    }

    public override async Task<GrpcCommon.OperationResult> SetWidgetLocked(GrpcCommon.SetWidgetLockedRequest request, ServerCallContext context)
    {
        var result = await _widgetHost.SetWidgetLockedAsync(request.WidgetId, request.Locked).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> ImportRainmeterSkin(GrpcCommon.ImportRainmeterRequest request, ServerCallContext context)
    {
        var result = await _widgetHost.ImportRainmeterSkinAsync(request.SkinPath, request.DestinationFolder).ConfigureAwait(false);
        return result.ToGrpc();
    }
}
