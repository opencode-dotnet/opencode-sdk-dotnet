namespace OpenCode.Sdk.Internal;

/// <summary>The refusal of an environment variable without a value, shared by every option that takes an environment.</summary>
internal static class UnsetEnvironmentValue
{
    /// <summary>Refuses an entry whose value is null; the message names the variable.</summary>
    /// <param name="entry">The caller's entry.</param>
    /// <param name="optionsType">The options type that carries the environment.</param>
    /// <param name="paramName">The public parameter the options came in.</param>
    /// <exception cref="ArgumentException">The value is null.</exception>
    public static void Refuse(KeyValuePair<string, string> entry, string optionsType, string paramName)
    {
        if (entry.Value is null)
        {
            throw new ArgumentException($"{optionsType}.Environment variable '{entry.Key}' has no value.", paramName);
        }
    }
}
