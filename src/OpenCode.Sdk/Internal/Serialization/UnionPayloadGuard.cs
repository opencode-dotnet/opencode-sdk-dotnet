using System.Text.Json;

namespace OpenCode.Sdk.Internal;

/// <summary>Prevents a hand-constructed unknown carrier from replaying a payload with different markers.</summary>
internal sealed class UnionPayloadGuard
{
    private readonly JsonValueKind _falseToken = JsonValueKind.False;
    private readonly JsonValueKind _stringToken = JsonValueKind.String;
    private readonly JsonValueKind _trueToken = JsonValueKind.True;

    public static UnionPayloadGuard Instance { get; } = new();

    private UnionPayloadGuard()
    {
    }

    public void RequireString(JsonElement payload, string propertyName, string expected)
    {
        if (payload.ValueKind is not JsonValueKind.Object
            || !TryGetFirst(payload, propertyName, out var marker)
            || marker.ValueKind != _stringToken
            || !marker.ValueEquals(expected))
        {
            throw Mismatch(propertyName, nameof(payload));
        }
    }

    public void RequireBoolean(JsonElement payload, string propertyName, bool expected)
    {
        if (payload.ValueKind is not JsonValueKind.Object
            || !TryGetFirst(payload, propertyName, out var marker)
            || marker.ValueKind != (expected ? _trueToken : _falseToken))
        {
            throw Mismatch(propertyName, nameof(payload));
        }
    }

    /// <summary>Finds the marker that the union readers take, the first one; <see cref="JsonElement.TryGetProperty(string, out JsonElement)"/> finds the last.</summary>
    private static bool TryGetFirst(JsonElement payload, string propertyName, out JsonElement marker)
    {
        foreach (var property in payload.EnumerateObject())
        {
            if (!property.NameEquals(propertyName))
            {
                continue;
            }

            marker = property.Value;
            return true;
        }

        marker = default;
        return false;
    }

    private static ArgumentException Mismatch(string propertyName, string parameterName) =>
        new($"The payload must contain a '{propertyName}' marker that agrees with the constructor marker.", parameterName);
}
