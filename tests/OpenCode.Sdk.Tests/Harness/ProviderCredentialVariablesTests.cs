using System.Text;
using Testably.Abstractions;
using Testably.Abstractions.Testing;
using Testably.Abstractions.Testing.Initializer;

using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Harness;

public sealed class ProviderCredentialVariablesTests
{
    private const string EnvMethod = "type: \"env\"";
    private const string Names = "names:";
    private const string ComputedRead = "process.env[";

    private static readonly RealFileSystem FileSystem = new();

    [Test]
    public async Task ParseCatalogAsync_Should_Collect_Every_Env_Name_And_Skip_Anything_Else(CancellationToken cancellationToken)
    {
        const string catalog = """
            {
              "one": { "id": "one", "env": ["ONE_API_KEY", "ONE_REGION"] },
              "two": { "id": "two", "env": ["one_api_key", 3, ""] },
              "three": { "id": "three" },
              "four": { "id": "four", "env": "NOT_AN_ARRAY" },
              "five": ["not", "a", "provider"]
            }
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(catalog));

        var names = await ProviderCredentialVariables.ParseCatalogAsync(stream, cancellationToken);

        string[] expected = ["ONE_API_KEY", "ONE_REGION"];
        await Assert.That(names.OrderBy(static name => name, StringComparer.Ordinal)).IsEquivalentTo(expected, CollectionOrdering.Matching);
        await Assert.That(names).Contains("One_Api_Key", StringComparer.OrdinalIgnoreCase);
    }

    [Test]
    public async Task ParseSource_Should_Name_Every_Spelled_Or_Read_Variable_But_The_Terminal_Shell_And_Proxy()
    {
        const string source = """
            method: { type: "env", names: ["EXA_API_KEY"] },
            auth: AuthOptions.bearer(input, ["TOGETHER_API_KEY", "TOGETHER_AI_API_KEY"]),
            const project = process.env.GCP_PROJECT ?? process.env["GCLOUD_PROJECT"]
            const shell = process.env.SHELL ?? process.env.ComSpec
            const term = process.env.TERM_PROGRAM
            const proxy = process.env.HTTPS_PROXY ?? "NO_PROXY"
            const label = "not a name"
            """;

        var names = ProviderCredentialVariables.ParseSource(source).Distinct(StringComparer.Ordinal).OrderBy(static name => name, StringComparer.Ordinal);

        string[] expected = ["EXA_API_KEY", "GCLOUD_PROJECT", "GCP_PROJECT", "TOGETHER_AI_API_KEY", "TOGETHER_API_KEY"];
        await Assert.That(names).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    /// <summary>
    /// The names each kind of read takes at the pin: the catalog's, an env method a plugin
    /// declares, a key an auth helper takes, a direct read, a credential switch, and what the
    /// Google auth library, the Azure CLI and the Claude program read whether or not the source spells it.
    /// </summary>
    [Test]
    public async Task FromPinnedSourceAsync_Should_Name_Every_Kind_Of_Credential_The_Pin_Reads(CancellationToken cancellationToken)
    {
        var credentials = await ProviderCredentialVariables.FromPinnedSourceAsync(FileSystem, cancellationToken);

        await Assert.That(credentials.Unavailable).IsNull();
        foreach (var name in new[]
                 {
                     "ANTHROPIC_API_KEY", "OPENAI_API_KEY", "AWS_SECRET_ACCESS_KEY",
                     "SNOWFLAKE_CORTEX_TOKEN", "EXA_API_KEY", "FIRECRAWL_API_KEY", "PARALLEL_API_KEY", "TAVILY_API_KEY", "TINYFISH_API_KEY",
                     "CF_AIG_TOKEN", "VERCEL_OIDC_TOKEN", "CLOUDFLARE_WORKERS_AI_TOKEN",
                     "BIFROST_API_KEY", "BIFROST_BASE_URL", "KONG_API_KEY", "KONG_BASE_URL",
                     "LITELLM_API_KEY", "LITELLM_PROXY_API_KEY", "LITELLM_BASE_URL", "LITELLM_PROXY_URL",
                     "PORTKEY_API_KEY", "PORTKEY_BASE_URL",
                     "GOOGLE_VERTEX_API_KEY", "MODAL_PROXY_TOKEN", "AICORE_SERVICE_KEY",
                     "GOOGLE_VERTEX_PROJECT", "GOOGLE_CLOUD_PROJECT", "GCP_PROJECT", "GCLOUD_PROJECT",
                     "GOOGLE_APPLICATION_CREDENTIALS", "CLOUDSDK_CONFIG", "AZURE_CONFIG_DIR",
                     "CLAUDE_CONFIG_DIR", "CLAUDE_CODE_OAUTH_TOKEN", "ANTHROPIC_AUTH_TOKEN",
                 })
        {
            await Assert.That(credentials.Names).Contains(name);
        }

        foreach (var name in new[] { "TERM", "SHELL", "COMSPEC", "PATH", "HOME" })
        {
            await Assert.That(credentials.Names).DoesNotContain(name);
        }
    }

    /// <summary>
    /// Fails when the pin gains an env method the scrub would not remove, read with a parser of
    /// its own rather than the scan's. A method whose names are not a literal list is computed;
    /// the catalog supplies its own names, and web search and the four gateways supply literals
    /// the scan reads. A new one fails here until it is reviewed. A method's names are the property that
    /// follows its type, so a method whose next property is anything else fails here rather than
    /// letting the parser read some later, unrelated list.
    /// </summary>
    [Test]
    public async Task FromPinnedSourceAsync_Should_Cover_Every_Env_Method_The_Pinned_Source_Declares(CancellationToken cancellationToken)
    {
        var credentials = await ProviderCredentialVariables.FromPinnedSourceAsync(FileSystem, cancellationToken);
        var declared = new SortedSet<string>(StringComparer.Ordinal);
        var computed = new List<string>();
        var unpaired = new List<string>();
        foreach (var file in ProviderCredentialVariables.PinnedSourceFiles(FileSystem))
        {
            var source = await ProviderCredentialVariables.ReadSourceAsync(FileSystem, file, cancellationToken);
            var methods = ReadEnvMethods(source);
            declared.UnionWith(methods.Declared);
            computed.AddRange(Enumerable.Repeat(FileSystem.Path.GetFileName(file), methods.Computed));
            unpaired.AddRange(Enumerable.Repeat(FileSystem.Path.GetFileName(file), methods.Unpaired));
        }

        string[] expectedComputed = ["models-dev.ts", "provider.ts", "bifrost.ts", "kong.ts", "litellm.ts", "portkey.ts"];
        await Assert.That(unpaired).IsEmpty();
        // Only membership and cardinality matter, not order.
        await Assert.That(computed).IsEquivalentTo(expectedComputed, CollectionOrdering.Any).Because(string.Join(", ", computed));
        await Assert.That(declared).Contains("SNOWFLAKE_CORTEX_PAT");
        await Assert.That(declared.Where(name => !credentials.Names.Contains(name))).IsEmpty();
    }

    [Test]
    public async Task ReadEnvMethods_Should_Read_The_Literal_Names_That_Follow_A_Method()
    {
        const string source = """
            methods: [{ type: "env", names: ["ONE_API_KEY", "ONE_REGION"] }, { type: "env", names: catalog.env }]
            """;

        var methods = ReadEnvMethods(source);

        string[] expected = ["ONE_API_KEY", "ONE_REGION"];
        // Dictionary/set membership is the contract; enumeration order is not.
        await Assert.That(methods.Declared).IsEquivalentTo(expected, CollectionOrdering.Any);
        await Assert.That(methods.Computed).IsEqualTo(1);
        await Assert.That(methods.Unpaired).IsEqualTo(0);
    }

    [Test]
    public async Task ReadEnvMethods_Should_Count_A_Method_Without_Names_As_Unpaired()
    {
        const string source = """
            methods: [{ type: "env" }]
            """;

        var methods = ReadEnvMethods(source);

        await Assert.That(methods.Unpaired).IsEqualTo(1);
        await Assert.That(methods.Declared).IsEmpty();
    }

    /// <summary>A line comment between the type and the names does not unpair them, and a spread is computed.</summary>
    [Test]
    public async Task ReadEnvMethods_Should_Read_Past_A_Comment_And_Count_A_Spread_As_Computed()
    {
        const string source = """
            method: {
              type: "env",
              // Every listed variable is treated as a key.
              names: [...provider.environment],
            }
            """;

        var methods = ReadEnvMethods(source);

        await Assert.That(methods.Computed).IsEqualTo(1);
        await Assert.That(methods.Unpaired).IsEqualTo(0);
        await Assert.That(methods.Declared).IsEmpty();
    }

    /// <summary>A names list further on belongs to something else, and is not read as the method's.</summary>
    [Test]
    public async Task ReadEnvMethods_Should_Not_Read_A_Later_Unrelated_Names_List()
    {
        const string source = """
            methods: [{ type: "env", label: "Key" }], other: { names: ["UNRELATED"] }
            """;

        var methods = ReadEnvMethods(source);

        await Assert.That(methods.Unpaired).IsEqualTo(1);
        await Assert.That(methods.Declared).IsEmpty();
    }

    /// <summary>
    /// Every name the scan leaves to the environment is one no provider declares a credential
    /// under, so the hand-kept exceptions can never hide one.
    /// </summary>
    [Test]
    public async Task IsNotCredential_Should_Never_Name_A_Catalog_Credential(CancellationToken cancellationToken)
    {
        var checkout = FileSystem.Path.Combine(new PinnedServerCommand(FileSystem).RepositoryRoot, "external", "opencode");
        using var stream = FileSystem.File.OpenRead(FileSystem.Path.Combine(checkout, "packages", "core", "src", "models-dev", "snapshot.txt"));
        var catalog = await ProviderCredentialVariables.ParseCatalogAsync(stream, cancellationToken);

        await Assert.That(catalog.Where(ProviderCredentialVariables.IsNotCredential)).IsEmpty();
    }

    /// <summary>
    /// A provider reads Windows' roaming profile root to find its stores, so the pinned source
    /// names <c>APPDATA</c>; it is a profile root, not a credential, and stays in the test host,
    /// while the isolation map moves it into the run root for every owned server.
    /// </summary>
    [Test]
    public async Task FromPinnedSourceAsync_Should_Leave_The_Windows_Profile_Root_To_The_Environment(CancellationToken cancellationToken)
    {
        var credentials = await ProviderCredentialVariables.FromPinnedSourceAsync(FileSystem, cancellationToken);

        await Assert.That(credentials.Unavailable).IsNull();
        await Assert.That(credentials.Names).DoesNotContain("APPDATA", StringComparer.OrdinalIgnoreCase);
        await Assert.That(ProviderCredentialVariables.IsNotCredential("appdata")).IsTrue();
    }

    /// <summary>
    /// The scan sees a literal index and a member read; an index computed at run time names
    /// nothing it can see. Bedrock walks the AWS chain and the gateways use literal URL variables
    /// (LiteLLM walks a list). The other gateway and discovery reads walk the provider's configured
    /// env list, which the isolated test documents do not supply. Check each file, index and count.
    /// </summary>
    [Test]
    public async Task PinnedSourceFiles_Should_Read_A_Computed_Variable_Name_Only_Where_It_Is_Covered(CancellationToken cancellationToken)
    {
        var computed = new List<string>();
        foreach (var file in ProviderCredentialVariables.PinnedSourceFiles(FileSystem))
        {
            var source = await ProviderCredentialVariables.ReadSourceAsync(FileSystem, file, cancellationToken);
            for (var read = source.IndexOf(ComputedRead, StringComparison.Ordinal);
                 read >= 0;
                 read = source.IndexOf(ComputedRead, read + 1, StringComparison.Ordinal))
            {
                if (source.AsSpan(read + ComputedRead.Length).TrimStart() is not ['"', ..])
                {
                    var expression = source.AsSpan(read);
                    var end = expression.IndexOf(']');
                    computed.Add(FileSystem.Path.GetFileName(file) + ": " + expression[..(end + 1)].ToString());
                }
            }
        }

        string[] expected =
        [
            "amazon-bedrock.ts: process.env[name]",
            .. Enumerable.Repeat("bifrost.ts: process.env[baseURLEnv]", 3),
            "bifrost.ts: process.env[name]",
            "discovery.ts: process.env[name]",
            .. Enumerable.Repeat("kong.ts: process.env[baseURLEnv]", 3),
            "kong.ts: process.env[name]",
            .. Enumerable.Repeat("litellm.ts: process.env[name]", 2),
            .. Enumerable.Repeat("portkey.ts: process.env[baseURLEnv]", 2),
            "portkey.ts: process.env[name]",
        ];
        computed.Sort(StringComparer.Ordinal);
        await Assert.That(computed).IsEquivalentTo(expected, CollectionOrdering.Matching).Because(string.Join(", ", computed));
    }

    [Test]
    public async Task FromPinnedSourceAsync_Should_Say_Why_When_The_Checkout_Is_Missing(CancellationToken cancellationToken)
    {
        var fileSystem = new MockFileSystem();
        var repositoryRoot = new PinnedServerCommand(FileSystem).RepositoryRoot;
        _ = fileSystem.Directory.CreateDirectory(AppContext.BaseDirectory);
        _ = fileSystem.Initialize().With(new FileDescription(fileSystem.Path.Combine(repositoryRoot, "OpenCode.slnx"), string.Empty));

        var credentials = await ProviderCredentialVariables.FromPinnedSourceAsync(fileSystem, cancellationToken);

        await Assert.That(credentials.Unavailable).Contains("git submodule update --init external/opencode");
        await Assert.That(credentials.Names).Contains("GOOGLE_APPLICATION_CREDENTIALS");
    }

    /// <summary>
    /// What an auth tool reads stands on its own: a later pin whose source no longer spells one of
    /// those names still scrubs it, because the tool reads it whatever the source says.
    /// </summary>
    [Test]
    public async Task FromPinnedSourceAsync_Should_Name_What_An_Auth_Tool_Reads_When_The_Source_Spells_Nothing(CancellationToken cancellationToken)
    {
        var fileSystem = new MockFileSystem();
        var repositoryRoot = new PinnedServerCommand(FileSystem).RepositoryRoot;
        var checkout = fileSystem.Path.Combine(repositoryRoot, "external", "opencode");
        _ = fileSystem.Directory.CreateDirectory(AppContext.BaseDirectory);
        _ = fileSystem.Directory.CreateDirectory(fileSystem.Path.Combine(checkout, "packages", "core", "src", "plugin"));
        _ = fileSystem.Directory.CreateDirectory(fileSystem.Path.Combine(checkout, "packages", "ai", "src", "providers"));
        _ = fileSystem.Initialize().With(new FileDescription(fileSystem.Path.Combine(repositoryRoot, "OpenCode.slnx"), string.Empty));
        _ = fileSystem.Initialize().With(new FileDescription(
            fileSystem.Path.Combine(checkout, "packages", "core", "src", "models-dev", "snapshot.txt"), "{}"));

        var credentials = await ProviderCredentialVariables.FromPinnedSourceAsync(fileSystem, cancellationToken);

        string[] expected = ["GOOGLE_APPLICATION_CREDENTIALS", "CLOUDSDK_CONFIG", "AZURE_CONFIG_DIR",
            "CLAUDE_CONFIG_DIR", "CLAUDE_CODE_OAUTH_TOKEN", "ANTHROPIC_AUTH_TOKEN"];
        await Assert.That(credentials.Unavailable).IsNull();
        // Dictionary/set membership is the contract; enumeration order is not.
        await Assert.That(credentials.Names).IsEquivalentTo(expected, CollectionOrdering.Any);
    }

    [Test]
    [Arguments("AWS_PROFILE", true)]
    [Arguments("aws_web_identity_token_file", true)]
    [Arguments("AWSOME", false)]
    public async Task IsAwsChain_Should_Match_The_Prefix_In_Any_Case(string name, bool expected)
    {
        ArgumentNullException.ThrowIfNull(name);

        await Assert.That(ProviderCredentialVariables.IsAwsChain(name)).IsEqualTo(expected);
    }

    /// <summary>
    /// Reads the env methods one source declares, with a parser of the guard's own rather than the
    /// scan's. A method's names are the property that follows its type, past any line comment: a
    /// literal list is read, a spread or any other value is computed, and a method whose next
    /// property is not its names is unpaired.
    /// </summary>
    private static EnvMethodDeclarations ReadEnvMethods(string source)
    {
        var names = new List<string>();
        var computed = 0;
        var unpaired = 0;
        for (var method = source.IndexOf(EnvMethod, StringComparison.Ordinal);
             method >= 0;
             method = source.IndexOf(EnvMethod, method + 1, StringComparison.Ordinal))
        {
            var next = source.AsSpan(method + EnvMethod.Length).TrimStart();
            if (next is not [',', ..] || !SkipLineComments(next[1..]).StartsWith(Names.AsSpan(), StringComparison.Ordinal))
            {
                unpaired++;
                continue;
            }

            var list = SkipLineComments(next[1..])[Names.Length..].TrimStart();
            if (list is not ['[', ..] || list[..list.IndexOf(']')].Contains("...".AsSpan(), StringComparison.Ordinal)
                || list[1..].TrimStart() is not ['"', ..])
            {
                computed++;
                continue;
            }

            foreach (var entry in list[1..list.IndexOf(']')].ToString().Split(','))
            {
                if (entry.Trim().Trim('"') is { Length: > 0 } name)
                {
                    names.Add(name);
                }
            }
        }

        return new EnvMethodDeclarations(names, computed, unpaired);
    }

    /// <summary>Skips the whitespace and the line comments that may stand between two properties.</summary>
    private static ReadOnlySpan<char> SkipLineComments(ReadOnlySpan<char> source)
    {
        var rest = source.TrimStart();
        while (rest.StartsWith("//".AsSpan(), StringComparison.Ordinal))
        {
            var end = rest.IndexOf('\n');
            rest = end < 0 ? [] : rest[(end + 1)..].TrimStart();
        }

        return rest;
    }

    /// <summary>The env methods of one source: their literal names, and how many are computed or unpaired.</summary>
    private sealed record EnvMethodDeclarations(IReadOnlyList<string> Declared, int Computed, int Unpaired);
}
