using System.Collections;
using System.Text.Json;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// The members of a small JSON object in the order they came. Nobody can change it, and with one or two entries it takes about a
/// third of a dictionary's memory.
/// </summary>
internal sealed class SmallJsonMap(KeyValuePair<string, JsonElement>[] entries) : IReadOnlyDictionary<string, JsonElement>
{
    /// <summary>Up to this many entries a search through all of them is no slower than a hash.</summary>
    public const int MaxCount = 8;

    public static SmallJsonMap Empty { get; } = new([]);

    public ReadOnlySpan<KeyValuePair<string, JsonElement>> Entries => entries;

    public int Count => entries.Length;

    public IEnumerable<string> Keys => entries.Select(static entry => entry.Key);

    public IEnumerable<JsonElement> Values => entries.Select(static entry => entry.Value);

    public JsonElement this[string key] =>
        TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"The given key '{key}' was not present in the dictionary.");

    public bool ContainsKey(string key) => TryGetValue(key, out _);

    public bool TryGetValue(string key, out JsonElement value)
    {
        ArgumentNullException.ThrowIfNull(key);
        for (var index = 0; index < entries.Length; index++)
        {
            if (string.Equals(entries[index].Key, key, StringComparison.Ordinal))
            {
                value = entries[index].Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    public IEnumerator<KeyValuePair<string, JsonElement>> GetEnumerator() => entries.AsEnumerable().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
