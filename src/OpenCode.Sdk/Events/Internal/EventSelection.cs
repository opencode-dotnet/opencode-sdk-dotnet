using System.Collections.Frozen;
using System.Text.Json;
using OpenCode.Sdk.Models;

namespace OpenCode.Sdk.Internal;

/// <summary>The owned, ordinal selection captured when the public door is called.</summary>
internal sealed class EventSelection
{
    private readonly FrozenSet<string>? _types;

    private EventSelection(FrozenSet<string>? types) => _types = types;

    public static EventSelection Capture(IReadOnlyList<EventType>? types, string parameterName = "request") =>
        new(types is null || types.Count == 0 ? null : types.Select(value => CaptureValue(value, parameterName)).ToFrozenSet(StringComparer.Ordinal));

    public bool Includes(string type) =>
        _types is null || string.Equals(type, StreamReconnect.ConnectedEventType, StringComparison.Ordinal) || _types.Contains(type);

    /// <summary>The same answer for the type still in the frame.</summary>
    public bool Includes(ref Utf8JsonReader type)
    {
        if (_types is null || type.ValueTextEquals(StreamReconnect.ConnectedEventType))
        {
            return true;
        }

        foreach (var wanted in _types.Items)
        {
            if (type.ValueTextEquals(wanted))
            {
                return true;
            }
        }

        return false;
    }

    private static string CaptureValue(EventType value, string parameterName) => value.Equals(default)
        ? throw new ArgumentException("A default EventType has no wire value.", parameterName)
        : value.ToString();
}
