using System.Threading.Channels;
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

    public override async Task<GrpcCommon.DisplayList> GetScreens(GrpcCommon.Empty request, ServerCallContext context)
    {
        var monitors = await _displayManager.GetMonitorsAsync().ConfigureAwait(false);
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
        return response;
    }

    public override async Task<GrpcCommon.VirtualScreenBounds> GetVirtualScreenBounds(GrpcCommon.Empty request, ServerCallContext context)
    {
        var bounds = await _displayManager.GetVirtualScreenBoundsAsync().ConfigureAwait(false);
        return new GrpcCommon.VirtualScreenBounds
        {
            X = bounds.X,
            Y = bounds.Y,
            Width = bounds.Width,
            Height = bounds.Height
        };
    }

    public override async Task SubscribeDisplayChanged(GrpcCommon.Empty request, IServerStreamWriter<GrpcCommon.DisplayChangedEvent> responseStream, ServerCallContext context)
    {
        var cancellationToken = context.CancellationToken;
        var channel = Channel.CreateUnbounded<GrpcCommon.DisplayChangedEvent>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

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

            channel.Writer.TryWrite(evt);
        };

        _displayManager.DisplayChanged += handler;

        try
        {
            await ServerStreamPump.PumpAsync(channel.Reader, responseStream, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _displayManager.DisplayChanged -= handler;
            channel.Writer.TryComplete();
        }
    }
}
