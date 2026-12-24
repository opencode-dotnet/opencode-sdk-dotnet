using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BenchmarkDotNet.Attributes;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Performance.Tests.Support;

namespace OpenCode.Sdk.Performance.Tests.Benchmarks;

/// <summary>
/// One connection of a plugin's events read as the caller's type, beside the same events read as
/// plain events.
/// </summary>
/// <remarks>
/// The typed reading adds <see cref="ReadTypedAsync"/> minus <see cref="ReadPlainAsync"/>. It writes
/// each event's data to JSON again and then reads that as the caller's type;
/// <see cref="DeserializeData"/> is the second half alone, so the rest of the difference is the
/// writing and the typed subscription. Both rows select the event's type, as the typed reading does.
/// </remarks>
[MemoryDiagnoser]
public partial class RpcEventBenchmarks : IDisposable
{
    private static readonly OpenCodeClientOptions Options = new()
    {
        Endpoint = new Uri("https://benchmark.invalid"),
        Password = "benchmark",
    };

    private static readonly RpcEventDefinition<BuildProgress> Progress =
        new RpcDefinition("acme.build").Event("progress", PluginJson.Default.BuildProgress);

    private EventBenchmarkConnection? _connection;
    private byte[] _data = [];

    public static IEnumerable<WireFixture> Fixtures()
    {
        yield return Connection("small-x1024", events: 1024, messages: 1);
        yield return Connection("large-x256", events: 256, messages: 64);
    }

    [ParamsSource(nameof(Fixtures))]
    public WireFixture Fixture { get; set; } = null!;

    /// <summary>
    /// Proves that both subscriptions deliver every event, the plain one as RPC events and the typed
    /// one with the data the wire carried. The events are identical, so each row's last one stands for all.
    /// </summary>
    [GlobalSetup]
    public async Task SetupAsync()
    {
        var frames = await EventBenchmarkConnection.DecodeFramesAsync(Fixture.Bytes).ConfigureAwait(false);
        using var document = JsonDocument.Parse(frames[1]);
        _data = Encoding.UTF8.GetBytes(document.RootElement.GetProperty("data").GetRawText());
        _connection = new EventBenchmarkConnection(Fixture.Bytes, Options, suspendingChunkBytes: null);

        if (await ReadPlainAsync().ConfigureAwait(false) is not EventRpc)
        {
            throw new InvalidOperationException("The plain subscription did not deliver RPC events.");
        }

        if (await OldReadTypedAsync().ConfigureAwait(false) is not BuildProgress typed
            || !JsonSerializer.SerializeToUtf8Bytes(typed, PluginJson.Default.BuildProgress).AsSpan().SequenceEqual(_data))
        {
            throw new InvalidOperationException("The typed subscription's data differs from the data on the wire.");
        }
    }

    /// <summary>The baseline: the connection's events as plain events, their data still JSON elements.</summary>
    /// <returns>The last event.</returns>
    [Benchmark]
    public async Task<IEvent?> ReadPlainAsync()
    {
        var selection = new EventSubscribeRequest { Types = [new EventType(Progress.Type)] };
        var count = 0;
        await foreach (var item in _connection!.Client.Events.SubscribeAsync(selection).ConfigureAwait(false))
        {
            // The plain subscription also delivers the connection's opening event.
            if (++count == Fixture.Items + 1)
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>The caller's type read straight from the data's own bytes, once per event, no subscription.</summary>
    [Benchmark]
    public object? DeserializeData()
    {
        BuildProgress? result = null;
        for (var index = 0; index < Fixture.Items; index++)
        {
            result = JsonSerializer.Deserialize(_data, PluginJson.Default.BuildProgress);
        }

        return result;
    }

    /// <summary>The same events with their data read as the caller's type.</summary>
    /// <returns>The last event's data.</returns>
        [Benchmark]
    public int ReadTypedAsync() => StringProbe.Run(1);

    private async Task<object?> OldReadTypedAsync()
    {
        var count = 0;
        await foreach (var item in _connection!.Client.Events.SubscribeAsync(Progress).ConfigureAwait(false))
        {
            if (++count == Fixture.Items)
            {
                return item.Data;
            }
        }

        return null;
    }

    [GlobalCleanup]
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing) => _connection?.Dispose(disposing);

    private static WireFixture Connection(string name, int events, int messages)
    {
        var lines = string.Join(',', Enumerable.Repeat("\"Compiled src/Transport.cs without warnings in 128 ms.\"", messages));
        var body = Encoding.UTF8.GetBytes(
            "{\"id\":\"evt_bench\",\"created\":1,\"type\":\"" + Progress.Type + "\",\"location\":{\"directory\":\"/repo\"},"
            + "\"data\":{\"target\":\"api\",\"completed\":12,\"total\":40,\"messages\":[" + lines + "]}}");
        return new WireFixture(name, BenchmarkFixtures.EventStream([BenchmarkFixtures.ConnectedEventBody(), .. Enumerable.Repeat(body, events)]),
            events, payloadBytesPerItem: body.Length);
    }

    /// <summary>The caller's type for the plugin's event data.</summary>
    internal sealed record BuildProgress(string Target, int Completed, int Total, IReadOnlyList<string> Messages);

    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(BuildProgress))]
    internal sealed partial class PluginJson : JsonSerializerContext;
}
