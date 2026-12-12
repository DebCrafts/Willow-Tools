using Grpc.Core;
using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Core.GrpcServices;

public class ProfileServiceImpl : GrpcCommon.ProfileService.ProfileServiceBase
{
    private readonly Svc.IProfileService _profiles;

    public ProfileServiceImpl(Svc.IProfileService profiles)
    {
        _profiles = profiles;
    }

    public override async Task<GrpcCommon.ProfileList> GetProfiles(GrpcCommon.Empty request, ServerCallContext context)
    {
        var profiles = await _profiles.GetProfilesAsync();
        return new GrpcCommon.ProfileList
        {
            Profiles =
            {
                profiles.Select(profile => new GrpcCommon.ProfileSummary
                {
                    Id = profile.Id,
                    Name = profile.Name,
                    Description = profile.Description,
                    CreatedAt = profile.CreatedAt.ToString("O"),
                    UpdatedAt = profile.UpdatedAt.ToString("O"),
                    IsActive = profile.IsActive,
                    WallpaperCount = profile.WallpaperCount,
                    WidgetCount = profile.WidgetCount,
                    TaskbarMode = profile.TaskbarMode
                })
            }
        };
    }

    public override async Task<GrpcCommon.OperationResult> SaveProfile(GrpcCommon.SaveProfileRequest request, ServerCallContext context)
    {
        var result = await _profiles.SaveProfileAsync(request.Name, request.Description);
        return ToProto(result);
    }

    public override async Task<GrpcCommon.OperationResult> ApplyProfile(GrpcCommon.ApplyProfileRequest request, ServerCallContext context)
    {
        var result = await _profiles.ApplyProfileAsync(request.ProfileId);
        return ToProto(result);
    }

    public override async Task<GrpcCommon.OperationResult> DeleteProfile(GrpcCommon.DeleteProfileRequest request, ServerCallContext context)
    {
        var result = await _profiles.DeleteProfileAsync(request.ProfileId);
        return ToProto(result);
    }

    public override async Task<GrpcCommon.ScheduleModel> GetSchedule(GrpcCommon.Empty request, ServerCallContext context)
    {
        var entries = await _profiles.GetScheduleAsync();
        return new GrpcCommon.ScheduleModel
        {
            Entries =
            {
                entries.Select(entry => new GrpcCommon.ScheduleEntry
                {
                    Id = entry.Id,
                    ProfileId = entry.ProfileId,
                    Time = entry.Time,
                    Days = entry.Days,
                    Enabled = entry.Enabled
                })
            }
        };
    }

    public override async Task<GrpcCommon.OperationResult> UpdateSchedule(GrpcCommon.ScheduleModel request, ServerCallContext context)
    {
        var entries = request.Entries
            .Select(entry => new Svc.ProfileScheduleEntry
            {
                Id = entry.Id,
                ProfileId = entry.ProfileId,
                Time = entry.Time,
                Days = entry.Days,
                Enabled = entry.Enabled
            })
            .ToList();
        var result = await _profiles.UpdateScheduleAsync(entries);
        return ToProto(result);
    }

    private static GrpcCommon.OperationResult ToProto(Svc.OperationResult result)
    {
        return new GrpcCommon.OperationResult { Success = result.Success, Message = result.Message };
    }
}
