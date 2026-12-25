using System.Runtime.CompilerServices;
using System.Text.Json;
using OpenCode.Sdk.Models;

namespace OpenCode.Sdk.Internal;

internal sealed class RpcEventReader(EventsClient client)
{
    private const int InitialBytes = 4096;

    public async IAsyncEnumerable<RpcEventPayload<TData>> ReadAsync<TData>(
        RpcEventDefinition<TData> rpcEvent, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // One buffer serves every event: its data is written there again and read as the caller's type.
        var buffer = new PooledBufferWriter();
        var writer = new Utf8JsonWriter(buffer);
        await using var writerDisposal = writer.ConfigureAwait(false);
        // Selecting the type keeps unrelated events out of this subscription's queue. The feed still
        // admits server.connected, so the check below skips it.
        var selection = new EventSubscribeRequest { Types = [new EventType(rpcEvent.Type)] };
        await foreach (var item in client.SubscribeAsync(selection, null, cancellationToken).ConfigureAwait(false))
        {
            if (item is not EventRpc rpc || !string.Equals(rpc.Type, rpcEvent.Type, StringComparison.Ordinal))
            {
                continue;
            }

            TData data;
            buffer.Begin(ResponseBufferingPolicy.DefaultPool, InitialBytes);
            try
            {
                writer.Reset(buffer);
                JsonSerializer.Serialize(writer, rpc.Data, OpenCodeJsonContext.Default.IReadOnlyDictionaryStringJsonElement);
                data = Read(buffer.Written, rpcEvent);
            }
            finally
            {
                buffer.Abandon();
            }

            yield return new RpcEventPayload<TData> { Event = rpc, Data = data };
        }
    }

    private static TData Read<TData>(ReadOnlySpan<byte> utf8Data, RpcEventDefinition<TData> rpcEvent)
    {
        try
        {
            return JsonSerializer.Deserialize(utf8Data, rpcEvent.Data) ?? throw new JsonException("The event data read as null.");
        }
        catch (JsonException exception)
        {
            throw new OpenCodeTransportException("The data of RPC event '" + rpcEvent.Type + "' does not match its data type.", exception);
        }
    }
}
