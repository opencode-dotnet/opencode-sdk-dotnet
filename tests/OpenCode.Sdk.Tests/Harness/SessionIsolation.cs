using System.IO.Abstractions;
using OpenCode.Sdk.Tests.Harness.Abstractions;
using Testably.Abstractions;

namespace OpenCode.Sdk.Tests.Harness;

/// <summary>
/// The isolation every child of the test host inherits unless its own launch sets something else.
/// An owned launch sets <see cref="ServerIsolation"/> over its own run root on top of this. What
/// this layer covers is every child that only inherits: a contender a door spawns, a fixture
/// process, or a server a test starts without a map of its own. Such a server finds opencode's own
/// config, data, state, cache and stored credentials under this session's root, not in the
/// developer's profile, and loads no project configuration from above its location.
/// It is still a defect, because it shares that root with every other server like it and nothing
/// confirmed it honoured the isolation, so the session fails at its end when a database appeared
/// here. HOME and USERPROFILE stay as they are, and so do APPDATA and LOCALAPPDATA: git, the .NET
/// host and NuGet read them too, and the variables set here already move every root the server
/// itself derives from the home. The temp variables stay too: the test host takes its own temp
/// directory from them, and on Linux and macOS the run roots with it. What a provider's own SDK
/// reads from the profile (an AWS shared credentials file, gcloud's application default
/// credentials) and the server's temp root are not moved here; only an owned launch, which takes
/// the whole map, moves them.
/// </summary>
public static class SessionIsolation
{
    /// <summary>The variables the session leaves to the platform rather than to this layer.</summary>
    private static readonly string[] Inherited =
        ["HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TMPDIR", "TMP", "TEMP"];

    private static readonly RealFileSystem FileSystem = new();
    private static readonly HashSet<string> Applied = [with(StringComparer.OrdinalIgnoreCase)];
    private static TestRunRoot? _root;
    private static IsolationBoundary? _boundary;

    /// <summary>Gets the names this layer set on the test host, empty before it is applied.</summary>
    public static IReadOnlyCollection<string> AppliedNames => Applied;

    /// <summary>Gets the session's root, or null before the layer is applied.</summary>
    public static string? Root => _root?.Path;

    /// <summary>Sets the isolation on the test host's own environment, once, for every child it starts.</summary>
    internal static void Apply()
    {
        if (_root is not null)
        {
            return;
        }

        var root = Prepare(FileSystem, out var boundary);
        _root = root;
        _boundary = boundary;
        foreach (var pair in boundary.Environment)
        {
            // An empty value is how the map spells "absent" to a launcher that can only set
            // variables; here the variable can simply stay unset, which the scrub has made sure of.
            if (pair.Value.Length is 0 || Array.Exists(Inherited, name => string.Equals(name, pair.Key, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            _ = Applied.Add(pair.Key);
        }
    }

    /// <summary>Prepares the session boundary and transfers the run root only after preflight succeeds.</summary>
    internal static TestRunRoot Prepare(
        IFileSystem fileSystem,
        out IsolationBoundary boundary,
        IRegistryValueProbe? probeRegistry = null,
        TestRunRootLocation? location = null)
    {
        var root = new TestRunRoot(fileSystem, location);
        try
        {
            boundary = ServerIsolation.For(fileSystem, root.Path, probeRegistry);
            return root;
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    [After(TestSession)]
    public static void No_Server_Should_Have_Run_Without_Its_Own_Isolation()
    {
        if (_boundary?.FindDatabase() is { } database)
        {
            // The root stays: its log directory names the server that wrote here.
            throw new InvalidOperationException(
                "An opencode server opened its database at '" + database + "', under the isolation every child of "
                + "this test session inherits. It was started without ServerIsolation over a run root of its own and "
                + "without the check that it honoured it; give its launch both.");
        }

        _root?.Dispose();
        if (TestRunRoot.DeleteHeld() is { Count: > 0 } held)
        {
            throw new InvalidOperationException(
                "These run roots of the test session cannot be deleted, so something that a test started still uses them: " + string.Join(", ", held));
        }
    }
}
