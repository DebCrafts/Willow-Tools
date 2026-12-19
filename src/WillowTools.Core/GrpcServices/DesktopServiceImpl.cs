using System.Threading.Channels;
using Grpc.Core;
using Microsoft.Extensions.Logging;
using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Core.GrpcServices;

public class DesktopServiceImpl : GrpcCommon.DesktopService.DesktopServiceBase
{
    private readonly Svc.IWallpaperEngine _wallpaperEngine;
    private readonly ILogger<DesktopServiceImpl> _logger;

    public DesktopServiceImpl(Svc.IWallpaperEngine wallpaperEngine, ILogger<DesktopServiceImpl> logger)
    {
        _wallpaperEngine = wallpaperEngine;
        _logger = logger;
    }

    public override async Task<GrpcCommon.WallpaperList> GetWallpapers(GrpcCommon.Empty request, ServerCallContext context)
    {
        var wallpapers = await _wallpaperEngine.GetWallpapersAsync().ConfigureAwait(false);
        var response = new GrpcCommon.WallpaperList();
        response.Wallpapers.AddRange(wallpapers.Select(w => new GrpcCommon.WallpaperInfo
        {
            Id = w.Id,
            Name = w.Name,
            Path = w.Path,
            Type = (GrpcCommon.WallpaperType)w.Type,
            MonitorIndex = w.MonitorIndex,
            IsActive = w.IsActive,
            ThumbnailPath = w.ThumbnailPath ?? "",
            Properties = { new Dictionary<string, string>(w.Properties) }
        }));
        return response;
    }

    public override async Task<GrpcCommon.OperationResult> SetWallpaper(GrpcCommon.SetWallpaperRequest request, ServerCallContext context)
    {
        var result = await _wallpaperEngine
            .SetWallpaperAsync(request.WallpaperId, request.MonitorIndex, request.Properties.ToDictionary(x => x.Key, x => x.Value))
            .ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> UpdateWallpaperSettings(GrpcCommon.UpdateWallpaperSettingsRequest request, ServerCallContext context)
    {
        var result = await _wallpaperEngine
            .UpdateWallpaperSettingsAsync(request.WallpaperId, request.MonitorIndex, request.Properties.ToDictionary(x => x.Key, x => x.Value))
            .ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> CloseWallpaper(GrpcCommon.CloseWallpaperRequest request, ServerCallContext context)
    {
        var result = await _wallpaperEngine.CloseWallpaperAsync(request.MonitorIndex).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task<GrpcCommon.OperationResult> DeleteWallpaper(GrpcCommon.DeleteWallpaperRequest request, ServerCallContext context)
    {
        var result = await _wallpaperEngine.DeleteWallpaperAsync(request.WallpaperId).ConfigureAwait(false);
        return result.ToGrpc();
    }

    public override async Task SubscribeWallpaperChanged(GrpcCommon.Empty request, IServerStreamWriter<GrpcCommon.WallpaperChangedEvent> responseStream, ServerCallContext context)
    {
        var cancellationToken = context.CancellationToken;
        var channel = Channel.CreateUnbounded<GrpcCommon.WallpaperChangedEvent>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        EventHandler<Svc.WallpaperChangedEventArgs> handler = (sender, args) =>
        {
            var evt = new GrpcCommon.WallpaperChangedEvent
            {
                Wallpaper = new GrpcCommon.WallpaperInfo
                {
                    Id = args.Wallpaper.Id,
                    Name = args.Wallpaper.Name,
                    Path = args.Wallpaper.Path,
                    Type = (GrpcCommon.WallpaperType)args.Wallpaper.Type,
                    MonitorIndex = args.MonitorIndex,
                    IsActive = args.Wallpaper.IsActive,
                    ThumbnailPath = args.Wallpaper.ThumbnailPath ?? "",
                    Properties = { new Dictionary<string, string>(args.Wallpaper.Properties) }
                },
                MonitorIndex = args.MonitorIndex,
                Reason = (GrpcCommon.WallpaperChangeReason)args.Reason
            };

            channel.Writer.TryWrite(evt);
        };

        _wallpaperEngine.WallpaperChanged += handler;

        try
        {
            await ServerStreamPump.PumpAsync(channel.Reader, responseStream, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _wallpaperEngine.WallpaperChanged -= handler;
            channel.Writer.TryComplete();
        }
    }
}
