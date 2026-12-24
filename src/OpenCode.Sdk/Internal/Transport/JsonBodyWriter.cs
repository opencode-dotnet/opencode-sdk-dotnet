#if !NETSTANDARD2_0
using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace OpenCode.Sdk.Internal;

/// <summary>Serializes a request body into an array rented from a pool, with a writer one caller reuses at a time.</summary>
/// <remarks>
/// The writer options match what <see cref="JsonSerializer.SerializeToUtf8Bytes(object?, JsonTypeInfo)"/> uses, so the
/// bytes are the same. Knowledge source: System.Text.Json 10.0.13, JsonSerializerOptions.GetWriterOptions, decompiled.
/// </remarks>
internal sealed class JsonBodyWriter
{
    private const int DefaultMaxDepth = 64;
    private const int InitialBytes = 256;

    private readonly PooledBufferWriter _sink;
    private readonly Utf8JsonWriter _writer;

    private JsonBodyWriter(JsonSerializerOptions options, PooledBufferWriter sink, Utf8JsonWriter writer)
    {
        Options = options;
        _sink = sink;
        _writer = writer;
    }

    public JsonSerializerOptions Options { get; }

    /// <summary>Creates a writer that's never disposed: it holds no unmanaged resource, and each use resets it.</summary>
    public static JsonBodyWriter Create(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var sink = new PooledBufferWriter();
        var writer = new Utf8JsonWriter(sink, new JsonWriterOptions
        {
            Encoder = options.Encoder,
            Indented = options.WriteIndented,
            IndentCharacter = options.IndentCharacter,
            IndentSize = options.IndentSize,
            MaxDepth = options.MaxDepth == 0 ? DefaultMaxDepth : options.MaxDepth,
            NewLine = options.NewLine,
            SkipValidation = true,
        });
        return new JsonBodyWriter(options, sink, writer);
    }

    public PooledJsonContent Write(object? body, JsonTypeInfo typeInfo, ArrayPool<byte> pool)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(pool);

        _sink.Begin(pool, InitialBytes);
        try
        {
            _writer.Reset(_sink);
#if !NET
            typeInfo = LongStringJsonConverter.ForRequest(typeInfo);
#endif
            JsonSerializer.Serialize(_writer, body, typeInfo);
            var written = _sink.Take();
            return new PooledJsonContent(pool, written.Array!, written.Count); // The writer always holds the array it rented.
        }
        catch
        {
            _sink.Abandon();
            throw;
        }
    }
}
#endif
