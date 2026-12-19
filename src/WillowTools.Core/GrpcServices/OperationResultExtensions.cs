using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Core.GrpcServices;

internal static class OperationResultExtensions
{
    public static GrpcCommon.OperationResult ToGrpc(this Svc.OperationResult result)
    {
        return new GrpcCommon.OperationResult
        {
            Success = result.Success,
            Message = result.Message
        };
    }
}
