using System.IO;
using System.Threading.Channels;
using Grpc.Core;

namespace WillowTools.Core.GrpcServices;

/// <summary>
/// Drains a per-subscriber event channel into a server stream. Writes are
/// awaited one at a time so concurrent events cannot race on the stream, and
/// the loop ends as soon as the client disconnects.
/// </summary>
internal static class ServerStreamPump
{
    public static async Task PumpAsync<T>(
        ChannelReader<T> reader,
        IServerStreamWriter<T> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                while (reader.TryRead(out var item))
                {
                    await writer.WriteAsync(item).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Client disconnected.
        }
        catch (Exception ex) when (ex is IOException or RpcException or InvalidOperationException or ObjectDisposedException)
        {
            // Stream was closed or the client went away while writing.
        }
    }
}
