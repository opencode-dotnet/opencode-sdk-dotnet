using System.Collections.ObjectModel;
using System.Text.Json;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// The read-only view an open model answers for its additional properties, so that a cast cannot reach the serializer's bag.
/// System.Text.Json creates the bag on the first wire member no named property claims, so a body that carries none allocates
/// nothing. The view is made at each look: to keep it would cost every open model more than one look does.
/// </summary>
internal static class OpenMembersView
{
    public static IReadOnlyDictionary<string, JsonElement> Of(Dictionary<string, JsonElement>? bag) =>
        bag is null ? SmallJsonMap.Empty : new ReadOnlyDictionary<string, JsonElement>(bag);
}
