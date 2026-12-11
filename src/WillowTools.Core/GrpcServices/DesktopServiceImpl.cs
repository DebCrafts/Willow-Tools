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

    public override Task<GrpcCommon.WallpaperList> GetWallpapers(GrpcCommon.Empty request, ServerCallContext context)
    {
        var wallpapers = _wallpaperEngine.GetWallpapersAsync().Result;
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
        return Task.FromResult(response);
    }

    public override Task<GrpcCommon.OperationResult> SetWallpaper(GrpcCommon.SetWallpaperRequest request, ServerCallContext context)
    {
        var result = _wallpaperEngine.SetWallpaperAsync(request.WallpaperId, request.MonitorIndex, request.Properties.ToDictionary(x => x.Key, x => x.Value)).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override Task<GrpcCommon.OperationResult> CloseWallpaper(GrpcCommon.CloseWallpaperRequest request, ServerCallContext context)
    {
        var result = _wallpaperEngine.CloseWallpaperAsync(request.MonitorIndex).Result;
        return Task.FromResult(new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message });
    }

    public override async Task PreviewWallpaper(GrpcCommon.PreviewRequest request, IServerStreamWriter<GrpcCommon.PreviewFrame> responseStream, ServerCallContext context)
    {
        var result = await _wallpaperEngine.PreviewWallpaperAsync(request.WallpaperId, request.Width, request.Height);
        
        if (result.Success)
        {
            await responseStream.WriteAsync(new GrpcCommon.PreviewFrame
            {
                Width = request.Width,
                Height = request.Height,
                ImageData = Google.Protobuf.ByteString.Empty
            });
        }
    }

    public override async Task SubscribeWallpaperChanged(GrpcCommon.Empty request, IServerStreamWriter<GrpcCommon.WallpaperChangedEvent> responseStream, ServerCallContext context)
    {
        var tcs = new TaskCompletionSource<bool>();
        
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
            
            _ = responseStream.WriteAsync(evt);
        };
        
        _wallpaperEngine.WallpaperChanged += handler;
        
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
            _wallpaperEngine.WallpaperChanged -= handler;
        }
    }
}