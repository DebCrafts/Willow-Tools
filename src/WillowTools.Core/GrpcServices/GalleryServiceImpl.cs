using Grpc.Core;
using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Core.GrpcServices;

public class GalleryServiceImpl : GrpcCommon.GalleryService.GalleryServiceBase
{
    private readonly Svc.IGalleryService _gallery;

    public GalleryServiceImpl(Svc.IGalleryService gallery)
    {
        _gallery = gallery;
    }

    public override async Task<GrpcCommon.GalleryCatalog> GetGallery(GrpcCommon.Empty request, ServerCallContext context)
    {
        var items = await _gallery.GetItemsAsync();
        return new GrpcCommon.GalleryCatalog
        {
            Source = "curated",
            Items =
            {
                items.Select(item => new GrpcCommon.GalleryItem
                {
                    Id = item.Id,
                    Kind = item.Kind,
                    Name = item.Name,
                    Author = item.Author,
                    Description = item.Description,
                    Type = item.Type,
                    Accent = item.Accent,
                    Installed = item.Installed,
                    DownloadUrl = item.DownloadUrl
                })
            }
        };
    }

    public override async Task<GrpcCommon.OperationResult> InstallItem(GrpcCommon.InstallGalleryItemRequest request, ServerCallContext context)
    {
        var result = await _gallery.InstallAsync(request.ItemId);
        return new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message };
    }
}
