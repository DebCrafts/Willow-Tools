using WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Grpc.Client;

internal static class OperationResultExtensions
{
    public static OperationResult ToOperationResult(this GrpcCommon.OperationResult result)
    {
        return new OperationResult
        {
            Success = result.Success,
            Message = result.Message
        };
    }
}
