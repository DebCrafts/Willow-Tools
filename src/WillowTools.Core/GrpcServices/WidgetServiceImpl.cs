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

    public override Task<GrpcCommon.WidgetList> GetWidgets(GrpcCommon.Empty request, ServerCallContext context)
    {
        var widgets = _widgetHost.GetWidgetsAsync().Result;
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
        return Task.FromResult(response);
    }

    public override Task<GrpcCommon.OperationResult> LoadWidget(GrpcCommon.LoadWidgetRequest request, ServerCallContext context)
    {
        var result = _widgetHost.LoadWidgetAsync(
            request.WidgetId, 
            request.MonitorIndex, 
            request.X, 
            request.Y, 
            request.Width, 
            request.Height, 
            request.Config.ToDictionary(x => x.Key, x => x.Value),
            request.AutoPlace).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.OperationResult> UnloadWidget(GrpcCommon.UnloadWidgetRequest request, ServerCallContext context)
    {
        var result = _widgetHost.UnloadWidgetAsync(request.WidgetId).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.OperationResult> UpdateWidgetConfig(GrpcCommon.UpdateWidgetConfigRequest request, ServerCallContext context)
    {
        var result = _widgetHost.UpdateWidgetConfigAsync(request.WidgetId, request.Config.ToDictionary(x => x.Key, x => x.Value)).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override async Task SubscribeWidgetUpdates(GrpcCommon.Empty request, IServerStreamWriter<GrpcCommon.WidgetUpdateEvent> responseStream, ServerCallContext context)
    {
        var tcs = new TaskCompletionSource<bool>();
        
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
            
            _ = responseStream.WriteAsync(evt);
        };
        
        _widgetHost.WidgetUpdated += handler;
        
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
            _widgetHost.WidgetUpdated -= handler;
        }
    }

    public override Task<GrpcCommon.OperationResult> SetWidgetLocked(GrpcCommon.SetWidgetLockedRequest request, ServerCallContext context)
    {
        var result = _widgetHost.SetWidgetLockedAsync(request.WidgetId, request.Locked).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.OperationResult> ImportRainmeterSkin(GrpcCommon.ImportRainmeterRequest request, ServerCallContext context)
    {
        var result = _widgetHost.ImportRainmeterSkinAsync(request.SkinPath, request.DestinationFolder).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }
}