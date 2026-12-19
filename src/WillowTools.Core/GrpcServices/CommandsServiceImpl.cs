using Grpc.Core;
using Microsoft.Extensions.Logging;
using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.Core.GrpcServices;

public class CommandsServiceImpl : GrpcCommon.Commands.CommandsBase
{
    private readonly ILogger<CommandsServiceImpl> _logger;

    public CommandsServiceImpl(ILogger<CommandsServiceImpl> logger)
    {
        _logger = logger;
    }

    public override Task<GrpcCommon.OperationResult> ForwardCommand(GrpcCommon.ForwardCommandRequest request, ServerCallContext context)
    {
        _logger.LogInformation("Received forwarded command: {Args}", string.Join(" ", request.Args));
        
        // Handle commands like --showApp, --showIcons, etc.
        // For now, just acknowledge
        return Task.FromResult(Svc.OperationResult.Ok("Command received").ToGrpc());
    }

    public override Task<GrpcCommon.OperationResult> ShowApp(GrpcCommon.Empty request, ServerCallContext context)
    {
        // Show the UI window
        return Task.FromResult(Svc.OperationResult.Ok("Show app command received").ToGrpc());
    }

    public override Task<GrpcCommon.OperationResult> ShowIcons(GrpcCommon.Empty request, ServerCallContext context)
    {
        // Show desktop icons
        return Task.FromResult(Svc.OperationResult.Ok("Show icons command received").ToGrpc());
    }

    public override Task<GrpcCommon.OperationResult> SetVolume(GrpcCommon.SetVolumeRequest request, ServerCallContext context)
    {
        // Set system volume
        return Task.FromResult(Svc.OperationResult.Ok($"Volume set to {request.Volume}").ToGrpc());
    }
}