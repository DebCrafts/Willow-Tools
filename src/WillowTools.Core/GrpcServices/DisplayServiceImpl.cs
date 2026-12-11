using Grpc.Core;
using Microsoft.Extensions.Logging;
using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Core.GrpcServices;

public class DisplayServiceImpl : GrpcCommon.DisplayService.DisplayServiceBase
{
    private readonly Svc.IDisplayManager _displayManager;
    private readonly ILogger<DisplayServiceImpl> _logger;

    public DisplayServiceImpl(Svc.IDisplayManager displayManager, ILogger<DisplayServiceImpl> logger)
    {
        _displayManager = displayManager;
        _logger = logger;
    }

    public override Task<GrpcCommon.DisplayList> GetScreens(GrpcCommon.Empty request, ServerCallContext context)
    {
        var monitors = _displayManager.GetMonitorsAsync().Result;
        var response = new GrpcCommon.DisplayList();
        response.Monitors.AddRange(monitors.Select(m => new GrpcCommon.DisplayMonitor
        {
            DeviceName = m.DeviceName,
            FriendlyName = m.FriendlyName,
            Index = m.Index,
            IsPrimary = m.IsPrimary,
            X = m.X,
            Y = m.Y,
            Width = m.Width,
            Height = m.Height,
            DpiScale = m.DpiScale,
            RefreshRate = m.RefreshRate,
            IsEnabled = m.IsEnabled
        }));
        return Task.FromResult(response);
    }

    public override Task<GrpcCommon.VirtualScreenBounds> GetVirtualScreenBounds(GrpcCommon.Empty request, ServerCallContext context)
    {
        var bounds = _displayManager.GetVirtualScreenBoundsAsync().Result;
        return Task.FromResult(new GrpcCommon.VirtualScreenBounds
        {
            X = bounds.X,
            Y = bounds.Y,
            Width = bounds.Width,
            Height = bounds.Height
        });
    }

    public override async Task SubscribeDisplayChanged(GrpcCommon.Empty request, IServerStreamWriter<GrpcCommon.DisplayChangedEvent> responseStream, ServerCallContext context)
    {
        var tcs = new TaskCompletionSource<bool>();
        
        EventHandler<Svc.DisplayChangedEventArgs> handler = (sender, args) =>
        {
            var evt = new GrpcCommon.DisplayChangedEvent
            {
                Monitor = new GrpcCommon.DisplayMonitor
                {
                    DeviceName = args.Monitor.DeviceName,
                    FriendlyName = args.Monitor.FriendlyName,
                    Index = args.Monitor.Index,
                    IsPrimary = args.Monitor.IsPrimary,
                    X = args.Monitor.X,
                    Y = args.Monitor.Y,
                    Width = args.Monitor.Width,
                    Height = args.Monitor.Height,
                    DpiScale = args.Monitor.DpiScale,
                    RefreshRate = args.Monitor.RefreshRate,
                    IsEnabled = args.Monitor.IsEnabled
                },
                ChangeType = (GrpcCommon.DisplayChangeType)args.ChangeType
            };
            
            _ = responseStream.WriteAsync(evt);
        };
        
        _displayManager.DisplayChanged += handler;
        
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
            _displayManager.DisplayChanged -= handler;
        }
    }
}