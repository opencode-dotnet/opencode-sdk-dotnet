using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Serialization.SecretMemberPrinting;

/// <summary>
/// A generated model whose member upstream's HTTP recorder redacts, or a curation row marks,
/// prints that member as upstream's own marker (ADR-0028): logging a configuration, a request, or
/// a union holding one never writes the secret. Presence stays visible; everything else prints as
/// the compiler would print it. A union whose known arms carry such a member prints the payload
/// of an arm this pin does not know as the marker too, since it may carry the same secret. A
/// settings record whose open members are provider options prints them as the marker while it
/// holds any, and empty while it holds none.
/// </summary>
public sealed class SecretMemberPrintingTests
{
    private const string Secret = "s3cr3t-client-value";

    private const string Ticket = "tkt-sentinel-m1-display";

    private readonly FixtureLoader _fixtures = new();

    [Test]
    public async Task McpOAuthConfig_Should_Mask_The_Client_Secret()
    {
        var config = new McpOAuthConfig { ClientId = "app", ClientSecret = Secret, Scope = "read" };

        await Assert.That(config.ToString()).IsEqualTo(
            "McpOAuthConfig { ClientId = app, ClientSecret = [REDACTED], Scope = read, CallbackPort = , RedirectUri = , AuthServerMetadataUrl =  }");
    }

    [Test]
    public async Task McpOAuthConfig_Should_Print_An_Absent_Secret_Empty()
    {
        var config = new McpOAuthConfig { ClientId = "app" };

        await Assert.That(config.ToString()).Contains("ClientSecret = ,");
    }

    [Test]
    public async Task The_Union_Arm_Should_Print_The_Masked_Config()
    {
        var oauth = McpRemoteConfigOAuth.FromMcpOAuthConfig(new McpOAuthConfig { ClientSecret = Secret });

        await Assert.That(oauth.ToString()).DoesNotContain(Secret);
        await Assert.That(oauth.ToString()).Contains("ClientSecret = [REDACTED]");
    }

    [Test]
    public async Task A_Curated_Credential_Should_Be_Masked()
    {
        var request = new IntegrationConnectKeyRequest { Key = Secret };

        await Assert.That(request.ToString()).DoesNotContain(Secret);
        await Assert.That(request.ToString()).Contains("Key = [REDACTED]");
    }

    [Test]
    public async Task A_Curated_Header_Map_Should_Be_Masked()
    {
        var remote = new McpRemoteConfig
        {
            Url = "https://mcp.example.test",
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["Authorization"] = "Bearer " + Secret },
        };

        await Assert.That(remote.ToString()).DoesNotContain(Secret);
        await Assert.That(remote.ToString()).Contains("Headers = [REDACTED]");
    }

    [Test]
    public async Task A_Credential_Key_Should_Be_Masked()
    {
        var key = new CredentialKey { Key = Secret };

        await Assert.That(key.ToString()).DoesNotContain(Secret);
        await Assert.That(key.ToString()).Contains("Key = [REDACTED]");
    }

    [Test]
    public async Task ProviderTls_Should_Mask_The_Certificate_Key_And_Passphrase()
    {
        var tls = new ProviderTls { Cert = Secret + "-cert", Key = Secret + "-key", Passphrase = Secret + "-passphrase" };

        var printed = tls.ToString();

        await Assert.That(printed).IsEqualTo("ProviderTls { Cert = [REDACTED], Key = [REDACTED], Passphrase = [REDACTED] }");
        await Assert.That(printed).DoesNotContain(tls.Cert);
        await Assert.That(printed).DoesNotContain(tls.Key);
        await Assert.That(printed).DoesNotContain(tls.Passphrase);
    }

    [Test]
    public async Task ProviderSettings_Should_Mask_Its_Tls_Members()
    {
        var settings = Deserialize("Serialization.provider-settings-tls.json", OpenCodeJsonContext.Default.ProviderSettings);
        var printed = settings.ToString();

        await Assert.That(printed).IsEqualTo(
            "ProviderSettings { Timeout = , HeaderTimeout = , ChunkTimeout = , Compaction = , Cache = , Transport = , Encoding = , Tls = ProviderTls { Cert = [REDACTED], Key = [REDACTED], Passphrase = [REDACTED] }, AdditionalProperties =  }");
        await Assert.That(printed).DoesNotContain(Secret);
    }

    [Test]
    public async Task ConfigProviderSettings_Should_Mask_Its_Tls_Members()
    {
        var settings = Deserialize("Serialization.provider-settings-tls.json", OpenCodeJsonContext.Default.ConfigProviderSettings);
        var printed = settings.ToString();

        await Assert.That(printed).IsEqualTo(
            "ConfigProviderSettings { Timeout = , HeaderTimeout = , ChunkTimeout = , Compaction = , Cache = , Transport = , Encoding = , Tls = ProviderTls { Cert = [REDACTED], Key = [REDACTED], Passphrase = [REDACTED] }, AdditionalProperties =  }");
        await Assert.That(printed).DoesNotContain(Secret);
    }

    [Test]
    public async Task Credential_OAuth_Tokens_Should_Be_Masked()
    {
        var oauth = new CredentialOAuth { MethodId = "device", Access = Secret, Refresh = Secret + "-refresh", Expires = 1 };

        await Assert.That(oauth.ToString()).DoesNotContain(Secret);
        await Assert.That(oauth.ToString()).Contains("Refresh = [REDACTED], Access = [REDACTED]");
        await Assert.That(oauth.ToString()).Contains("MethodId = device");
    }

    [Test]
    public async Task A_Credential_Entry_Should_Print_Its_Value_Masked()
    {
        var entry = new CredentialEntry
        {
            Id = "cred_1",
            IntegrationId = "openai",
            Label = "work",
            Active = true,
            Value = new CredentialKey { Key = Secret },
        };

        await Assert.That(entry.ToString()).DoesNotContain(Secret);
        await Assert.That(entry.ToString()).Contains("Key = [REDACTED]");
    }

    [Test]
    public async Task A_Curated_Config_Provider_Header_Map_Should_Be_Masked()
    {
        var provider = new ConfigProvider
        {
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["Authorization"] = "Bearer " + Secret },
        };

        await Assert.That(provider.ToString()).Contains("Headers = [REDACTED]");
    }

    [Test]
    public async Task A_Curated_Session_Environment_Map_Should_Be_Masked()
    {
        var request = new SessionEnvironmentRequest
        {
            Variables = new Dictionary<string, string>(StringComparer.Ordinal) { ["OPENAI_API_KEY"] = Secret },
        };

        await Assert.That(request.ToString()).IsEqualTo("SessionEnvironmentRequest { Variables = [REDACTED] }");
    }

    [Test]
    public async Task ConfigAgentRequest_Should_Mask_The_Header_Map()
    {
        var request = new ConfigAgentRequest
        {
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["Authorization"] = "Bearer " + Secret + "-agent-header" },
        };

        await Assert.That(request.ToString()).IsEqualTo("ConfigAgentRequest { Headers = [REDACTED], Body =  }");
    }

    [Test]
    public async Task ConfigFormatterEntry_Should_Mask_The_Environment_Map()
    {
        var entry = new ConfigFormatterEntry
        {
            Disabled = false,
            Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["FORMATTER_TOKEN"] = Secret + "-formatter-env" },
        };

        await Assert.That(entry.ToString()).IsEqualTo(
            "ConfigFormatterEntry { Disabled = False, Command = , Environment = [REDACTED], Extensions =  }");
    }

    [Test]
    public async Task ConfigLspServer_Should_Mask_The_Env_Map()
    {
        const string value = Secret + "-lsp-env";
        var server = new ConfigLspServer
        {
            Command = ["gopls"],
            Disabled = false,
            Env = new Dictionary<string, string>(StringComparer.Ordinal) { ["GOPLS_TOKEN"] = value },
        };

        await Assert.That(server.ToString()).StartsWith("ConfigLspServer { Command = ");
        await Assert.That(server.ToString()).EndsWith(", Extensions = , Disabled = False, Env = [REDACTED], Initialization =  }");
        await Assert.That(server.ToString()).DoesNotContain(value);
    }

    [Test]
    public async Task ConfigModel_Should_Mask_The_Header_Map()
    {
        var model = new ConfigModel
        {
            Name = "gpu",
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["X-Api-Key"] = Secret + "-config-model-header" },
        };

        await Assert.That(model.ToString()).IsEqualTo(
            "ConfigModel { ModelId = , Type = , Family = , Name = gpu, ReleaseDate = , Compatibility = , Package = , Realtime = , Settings = , Headers = [REDACTED], Body = , Capabilities = , Variants = , Cost = , Disabled = , Limit =  }");
    }

    [Test]
    public async Task ConfigModelVariants_Should_Mask_The_Header_Map()
    {
        var variant = new ConfigModelVariants
        {
            Id = "high",
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["X-Api-Key"] = Secret + "-config-variant-header" },
        };

        await Assert.That(variant.ToString()).IsEqualTo("ConfigModelVariants { Id = high, Settings = , Headers = [REDACTED], Body =  }");
    }

    [Test]
    public async Task ModelInfo_Should_Mask_The_Header_Map()
    {
        const string value = Secret + "-model-header";
        var model = new ModelInfo
        {
            Id = "acme/gpu",
            ModelId = "gpu",
            ProviderId = "acme",
            Name = "GPU",
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["X-Api-Key"] = value },
            Capabilities = new ModelCapabilities { Tools = true, Input = ["text"], Output = ["text"] },
            Variants = [],
            Time = new ModelInfoTime { Released = 1767000000000 },
            Cost = [],
            Status = ModelInfoStatus.Active,
            Enabled = true,
            Limit = new ModelInfoLimit { Context = 128000, Output = 8192 },
        };

        await Assert.That(model.ToString()).StartsWith(
            "ModelInfo { Id = acme/gpu, ModelId = gpu, ProviderId = acme, Canonical = , Type = , Family = , Name = GPU, Compatibility = , Package = , Realtime = , Settings = , Headers = [REDACTED], Body = , Capabilities = ModelCapabilities { ");
        await Assert.That(model.ToString()).DoesNotContain(value);
    }

    [Test]
    public async Task ModelVariant_Should_Mask_The_Header_Map()
    {
        var variant = new ModelVariant
        {
            Id = "high",
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["X-Api-Key"] = Secret + "-model-variant-header" },
        };

        await Assert.That(variant.ToString()).IsEqualTo("ModelVariant { Id = high, Settings = , Headers = [REDACTED], Body =  }");
    }

    [Test]
    public async Task McpLocalConfig_Should_Mask_The_Environment_Map()
    {
        const string value = Secret + "-mcp-local-env";
        var config = new McpLocalConfig
        {
            Command = ["mcp-server"],
            Cwd = "/srv/tools",
            Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["MCP_TOKEN"] = value },
        };

        await Assert.That(config.ToString()).StartsWith("McpLocalConfig { Type = local, Command = ");
        await Assert.That(config.ToString()).EndsWith(
            ", Cwd = /srv/tools, Environment = [REDACTED], Disabled = , Codemode = , Timeout = , Protocol = , Pool =  }");
        await Assert.That(config.ToString()).DoesNotContain(value);
    }

    [Test]
    public async Task PersistentPtyCreateRequest_Should_Mask_The_Env_Map()
    {
        const string value = Secret + "-persistent-pty-env";
        var request = new PersistentPtyCreateRequest
        {
            Command = "bash",
            Args = ["-l"],
            Title = "build",
            Env = new Dictionary<string, string>(StringComparer.Ordinal) { ["DEPLOY_TOKEN"] = value },
        };

        await Assert.That(request.ToString()).StartsWith("PersistentPtyCreateRequest { Command = bash, Args = ");
        await Assert.That(request.ToString()).EndsWith(", Cwd = , Title = build, Env = [REDACTED], Size =  }");
        await Assert.That(request.ToString()).DoesNotContain(value);
    }

    [Test]
    public async Task ProviderInfo_Should_Mask_The_Header_Map()
    {
        var provider = new ProviderInfo
        {
            Id = "acme",
            Name = "Acme",
            Activation = ProviderInfoActivation.Enabled,
            Package = "@acme/provider",
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["Authorization"] = "Bearer " + Secret + "-provider-header" },
        };

        await Assert.That(provider.ToString()).IsEqualTo(
            "ProviderInfo { Id = acme, Canonical = , IntegrationId = , Name = Acme, Activation = enabled, Package = @acme/provider, Compatibility = , Settings = , Headers = [REDACTED], Body = , Experimental =  }");
    }

    [Test]
    public async Task PtyCreateRequest_Should_Mask_The_Env_Map()
    {
        var request = new PtyCreateRequest
        {
            Command = "bash",
            Title = "shell",
            Env = new Dictionary<string, string>(StringComparer.Ordinal) { ["DEPLOY_TOKEN"] = Secret + "-pty-env" },
        };

        await Assert.That(request.ToString()).IsEqualTo(
            "PtyCreateRequest { Command = bash, Args = , Cwd = , Title = shell, Env = [REDACTED], Location =  }");
    }

    /// <summary>The settings open members have their own test below; this one holds a populated header map.</summary>
    [Test]
    public async Task ProviderRequestOptions_Should_Mask_The_Header_Map()
    {
        const string value = Secret + "-provider-request-header";
        var options = new ProviderRequestOptions
        {
            Settings = new ProviderSettings(),
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["Authorization"] = "Bearer " + value },
            Body = new Dictionary<string, JsonElement>(StringComparer.Ordinal),
        };

        await Assert.That(options.ToString()).StartsWith(
            "ProviderRequestOptions { Settings = ProviderSettings { Timeout = , HeaderTimeout = , ChunkTimeout = , Compaction = , Cache = , Transport = , Encoding = , Tls = , AdditionalProperties =  }, Headers = [REDACTED], Body = ");
        await Assert.That(options.ToString()).DoesNotContain(value);
    }

    /// <summary>The relay callback URL can carry the relay's delivery token; the device's other members stay visible.</summary>
    [Test]
    public async Task ExperimentalPushDeviceRegisterRequest_Should_Mask_The_Callback_Url()
    {
        var request = new ExperimentalPushDeviceRegisterRequest
        {
            CallbackUrl = "https://relay.example.test/push/" + Secret + "-callback",
            ExpiresAt = 1766000000000,
            PublicKey = "device-public-key",
            Platform = PushPlatform.Ios,
            Name = "phone",
        };

        await Assert.That(request.ToString()).IsEqualTo(
            "ExperimentalPushDeviceRegisterRequest { CallbackUrl = [REDACTED], ExpiresAt = 1766000000000, PublicKey = device-public-key, Platform = ios, Name = phone, Settings =  }");
    }

    /// <summary>An unused join string is itself a credential; the invite's name and expiry stay visible.</summary>
    [Test]
    public async Task MachineInvite_Should_Mask_The_Join_String()
    {
        var invite = new MachineInvite
        {
            Name = "gpu",
            Join = Secret + "-join",
            Expires = 1767000000000,
            Reach = [new MachineReach { Url = "https://gpu.example.test" }],
        };

        var printed = invite.ToString();

        await Assert.That(printed).StartsWith("MachineInvite { Name = gpu, Join = [REDACTED], Expires = 1767000000000, Reach = ");
        await Assert.That(printed).DoesNotContain(Secret);
    }

    /// <summary>A pairing code redeems a session token without any other credential; its expiry stays visible.</summary>
    [Test]
    public async Task PairingCode_Should_Mask_The_Code_And_Show_Its_Expiry()
    {
        var code = new PairingCode { Code = Secret + "-pairing", ExpiresIn = 300 };

        await Assert.That(code.ToString()).IsEqualTo("PairingCode { Code = [REDACTED], ExpiresIn = 300 }");
    }

    [Test]
    public async Task PairingSession_Should_Mask_The_Session_Token()
    {
        var session = new PairingSession { Token = Secret + "-session" };

        await Assert.That(session.ToString()).IsEqualTo("PairingSession { Token = [REDACTED] }");
    }

    [Test]
    public async Task VoiceWebSocketTransport_Should_Mask_The_Token_And_Show_The_Url()
    {
        var transport = new VoiceWebSocketTransport
        {
            Url = "wss://voice.example.test/session",
            Token = Secret + "-voice",
            ExpiresAt = 1768000000000,
        };

        await Assert.That(transport.ToString()).IsEqualTo(
            "VoiceWebSocketTransport { Type = websocket, Url = wss://voice.example.test/session, Token = [REDACTED], ExpiresAt = 1768000000000 }");
    }

    [Test]
    public async Task UnknownCredentialValue_Should_Print_Its_Marker_With_The_Payload_Masked()
    {
        var value = Deserialize("Serialization.unknown-credential-value.json", OpenCodeJsonContext.Default.ICredentialValue);

        await Assert.That(value).IsTypeOf<UnknownCredentialValue>();
        await Assert.That(value.ToString()).IsEqualTo("UnknownCredentialValue { Type = jwt, Payload = [REDACTED] }");
    }

    [Test]
    public async Task UnknownMcpServerConfig_Should_Print_Its_Marker_With_The_Payload_Masked()
    {
        var value = Deserialize("Serialization.unknown-mcp.json", OpenCodeJsonContext.Default.IMcpServerConfig);

        await Assert.That(value).IsTypeOf<UnknownMcpServerConfig>();
        await Assert.That(value.ToString()).IsEqualTo("UnknownMcpServerConfig { Type = sse, Payload = [REDACTED] }");
    }

    /// <summary>A config entry reaches masked members through the document it holds (MCP servers, providers, agents, formatters, and LSP servers).</summary>
    [Test]
    public async Task UnknownConfigEntry_Should_Print_Its_Marker_With_The_Payload_Masked()
    {
        var value = Deserialize("Serialization.unknown-config-entry.json", OpenCodeJsonContext.Default.IConfigEntry);

        await Assert.That(value).IsTypeOf<UnknownConfigEntry>();
        await Assert.That(value.ToString()).IsEqualTo("UnknownConfigEntry { Type = remote, Payload = [REDACTED] }");
    }

    /// <summary>
    /// A voice transport this pin does not know may carry a token as the WebSocket arm does; the
    /// payload still reads back and goes back on the wire.
    /// </summary>
    [Test]
    public async Task UnknownVoiceTransport_Should_Print_Its_Marker_With_The_Payload_Masked()
    {
        const string token = Secret + "-future-voice";
        const string json = $$$"""{"type":"webtransport","session":{"token":"{{{token}}}"}}""";
        var value = JsonSerializer.Deserialize(json, OpenCodeJsonContext.Default.IVoiceTransport)!;

        await Assert.That(value).IsTypeOf<UnknownVoiceTransport>();
        await Assert.That(value.ToString()).IsEqualTo("UnknownVoiceTransport { Type = webtransport, Payload = [REDACTED] }");
        await Assert.That(((UnknownVoiceTransport)value).Payload.GetProperty("session").GetProperty("token").GetString()).IsEqualTo(token);
        using var expected = JsonDocument.Parse(json);
        using var written = JsonDocument.Parse(JsonSerializer.Serialize(value, OpenCodeJsonContext.Default.IVoiceTransport));
        await Assert.That(written.RootElement).IsEqualTo(expected.RootElement, EqualityComparer<JsonElement>.Create(JsonElement.DeepEquals));
    }

    [Test]
    public async Task McpRemoteConfigOAuth_Should_Print_An_Unknown_Token_Masked()
    {
        using var document = JsonDocument.Parse(_fixtures.LoadJson("Serialization.unknown-mcp-oauth-token.json"));

        var oauth = McpRemoteConfigOAuth.FromUnknown(document.RootElement);

        await Assert.That(oauth.ToString()).IsEqualTo("McpRemoteConfigOAuth { Kind = Unknown, Unknown = [REDACTED] }");
    }

    [Test]
    public async Task ConfigInfoFormatter_Should_Print_An_Unknown_Token_Masked()
    {
        using var document = JsonDocument.Parse(_fixtures.LoadJson("Serialization.unknown-mcp-oauth-token.json"));

        var formatter = ConfigInfoFormatter.FromUnknown(document.RootElement);

        await Assert.That(formatter.ToString()).IsEqualTo("ConfigInfoFormatter { Kind = Unknown, Unknown = [REDACTED] }");
        await Assert.That(formatter.Unknown).IsEqualTo(document.RootElement, EqualityComparer<JsonElement>.Create(JsonElement.DeepEquals));
    }

    [Test]
    public async Task ConfigInfoLsp_Should_Print_An_Unknown_Token_Masked()
    {
        using var document = JsonDocument.Parse(_fixtures.LoadJson("Serialization.unknown-mcp-oauth-token.json"));

        var lsp = ConfigInfoLsp.FromUnknown(document.RootElement);

        await Assert.That(lsp.ToString()).IsEqualTo("ConfigInfoLsp { Kind = Unknown, Unknown = [REDACTED] }");
        await Assert.That(lsp.Unknown).IsEqualTo(document.RootElement, EqualityComparer<JsonElement>.Create(JsonElement.DeepEquals));
    }

    [Test]
    public async Task ConfigLspEntry_Should_Print_An_Unknown_Token_Masked()
    {
        using var document = JsonDocument.Parse(_fixtures.LoadJson("Serialization.unknown-mcp-oauth-token.json"));

        var entry = ConfigLspEntry.FromUnknown(document.RootElement);

        await Assert.That(entry.ToString()).IsEqualTo("ConfigLspEntry { Kind = Unknown, Unknown = [REDACTED] }");
        await Assert.That(entry.Unknown).IsEqualTo(document.RootElement, EqualityComparer<JsonElement>.Create(JsonElement.DeepEquals));
    }

    [Test]
    public async Task A_Credential_Entry_Should_Not_Print_The_Payload_Of_An_Unknown_Value()
    {
        var value = (UnknownCredentialValue)Deserialize("Serialization.unknown-credential-value.json", OpenCodeJsonContext.Default.ICredentialValue);
        var entry = new CredentialEntry { Id = "cred_1", IntegrationId = "vault", Label = "work", Active = true, Value = value };

        await Assert.That(entry.ToString()).DoesNotContain(value.Payload.GetProperty("token").GetString()!);
        await Assert.That(entry.ToString()).Contains("Value = UnknownCredentialValue { Type = jwt, Payload = [REDACTED] }");
    }

    /// <summary>Masking is the printed form only: the carrier still writes back the document it preserved.</summary>
    [Test]
    public async Task UnknownCredentialValue_Should_Still_Serialize_Its_Payload()
    {
        var json = _fixtures.LoadJson("Serialization.unknown-credential-value.json");
        var value = JsonSerializer.Deserialize(json, OpenCodeJsonContext.Default.ICredentialValue)!;

        using var expected = JsonDocument.Parse(json);
        using var actual = JsonDocument.Parse(JsonSerializer.Serialize(value, OpenCodeJsonContext.Default.ICredentialValue));
        await Assert.That(actual.RootElement).IsEqualTo(expected.RootElement, EqualityComparer<JsonElement>.Create(JsonElement.DeepEquals))
            .Because($"expected JSON: {expected.RootElement.GetRawText()}; actual JSON: {actual.RootElement.GetRawText()}");
    }

    /// <summary>No known MCP status arm carries a secret, so its unknown carrier keeps the compiler's print, payload included.</summary>
    [Test]
    public async Task UnknownMcpStatus_Should_Still_Print_Its_Payload()
    {
        var value = (UnknownMcpStatus)Deserialize("Serialization.unknown-mcp-status.json", OpenCodeJsonContext.Default.IMcpStatus);

        await Assert.That(value.ToString()).IsEqualTo($"UnknownMcpStatus {{ Status = throttled, Payload = {value.Payload.GetRawText()} }}");
    }

    /// <summary>The members provider settings leave open are AI SDK provider options, the API key among them.</summary>
    [Test]
    public async Task ProviderSettings_Should_Mask_Open_Members_That_Carry_An_Api_Key()
    {
        var settings = JsonSerializer.Deserialize($$"""{"apiKey":"{{Secret}}"}""", OpenCodeJsonContext.Default.ProviderSettings)!;

        await Assert.That(settings.ToString()).IsEqualTo(
            "ProviderSettings { Timeout = , HeaderTimeout = , ChunkTimeout = , Compaction = , Cache = , Transport = , Encoding = , Tls = , AdditionalProperties = [REDACTED] }");
    }

    [Test]
    public async Task ProviderSettings_Should_Print_An_Empty_Open_Bag_Empty()
    {
        var settings = new ProviderSettings();

        await Assert.That(settings.ToString()).IsEqualTo(
            "ProviderSettings { Timeout = , HeaderTimeout = , ChunkTimeout = , Compaction = , Cache = , Transport = , Encoding = , Tls = , AdditionalProperties =  }");
    }

    /// <summary>Masking is the printed form only: the open members still go back on the wire.</summary>
    [Test]
    public async Task ProviderSettings_Should_Still_Serialize_Its_Open_Members()
    {
        using var key = JsonDocument.Parse($"\"{Secret}\"");
        var settings = new ProviderSettings
        {
            AdditionalProperties = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["apiKey"] = key.RootElement.Clone() },
        };

        using var written = JsonDocument.Parse(JsonSerializer.Serialize(settings, OpenCodeJsonContext.Default.ProviderSettings));

        await Assert.That(written.RootElement.GetProperty("apiKey").GetString()).IsEqualTo(Secret);
    }

    [Test]
    public async Task A_Provider_Request_Should_Print_Its_Settings_Open_Members_Masked()
    {
        var options = new ProviderRequestOptions
        {
            Settings = JsonSerializer.Deserialize($$"""{"apiKey":"{{Secret}}"}""", OpenCodeJsonContext.Default.ProviderSettings)!,
            Headers = new Dictionary<string, string>(StringComparer.Ordinal),
            Body = new Dictionary<string, JsonElement>(StringComparer.Ordinal),
        };

        await Assert.That(options.ToString()).DoesNotContain(Secret);
        await Assert.That(options.ToString()).Contains("AdditionalProperties = [REDACTED]");
    }

    [Test]
    public async Task ConfigProviderSettings_Should_Mask_Open_Members()
    {
        var settings = JsonSerializer.Deserialize($$"""{"bearerToken":"{{Secret}}"}""", OpenCodeJsonContext.Default.ConfigProviderSettings)!;

        await Assert.That(settings.ToString()).IsEqualTo(
            "ConfigProviderSettings { Timeout = , HeaderTimeout = , ChunkTimeout = , Compaction = , Cache = , Transport = , Encoding = , Tls = , AdditionalProperties = [REDACTED] }");
    }

    [Test]
    public async Task ModelSettings_Should_Mask_Open_Members()
    {
        var settings = JsonSerializer.Deserialize($$"""{"apiKey":"{{Secret}}"}""", OpenCodeJsonContext.Default.ModelSettings)!;

        await Assert.That(settings.ToString()).IsEqualTo("ModelSettings { Compaction = , Cache = , Encoding = , AdditionalProperties = [REDACTED] }");
    }

    [Test]
    public async Task ConfigModelSettings_Should_Mask_Open_Members()
    {
        var settings = JsonSerializer.Deserialize($$"""{"apiKey":"{{Secret}}"}""", OpenCodeJsonContext.Default.ConfigModelSettings)!;

        await Assert.That(settings.ToString()).IsEqualTo("ConfigModelSettings { Compaction = , Cache = , Encoding = , AdditionalProperties = [REDACTED] }");
        await Assert.That(new ConfigModelSettings().ToString()).IsEqualTo("ConfigModelSettings { Compaction = , Cache = , Encoding = , AdditionalProperties =  }");
    }

    /// <summary>A selected variant's open members merge over the provider's options, a credential among them.</summary>
    [Test]
    public async Task ConfigModelVariantSettings_Should_Mask_Open_Members()
    {
        const string key = Secret + "-config-variant";
        var settings = JsonSerializer.Deserialize($$"""{"apiKey":"{{key}}"}""", OpenCodeJsonContext.Default.ConfigModelVariantSettings)!;

        await Assert.That(settings.AdditionalProperties["apiKey"].GetString()).IsEqualTo(key);
        await Assert.That(settings.ToString()).IsEqualTo("ConfigModelVariantSettings { Compaction = , Encoding = , AdditionalProperties = [REDACTED] }");
        await Assert.That(new ConfigModelVariantSettings().ToString()).IsEqualTo("ConfigModelVariantSettings { Compaction = , Encoding = , AdditionalProperties =  }");
    }

    [Test]
    public async Task ModelVariantSettings_Should_Mask_Open_Members()
    {
        const string key = Secret + "-model-variant";
        var settings = JsonSerializer.Deserialize($$"""{"apiKey":"{{key}}"}""", OpenCodeJsonContext.Default.ModelVariantSettings)!;

        await Assert.That(settings.AdditionalProperties["apiKey"].GetString()).IsEqualTo(key);
        await Assert.That(settings.ToString()).IsEqualTo("ModelVariantSettings { Compaction = , Encoding = , AdditionalProperties = [REDACTED] }");
        await Assert.That(new ModelVariantSettings().ToString()).IsEqualTo("ModelVariantSettings { Compaction = , Encoding = , AdditionalProperties =  }");
    }

    [Test]
    [Arguments(false, null)]
    [Arguments(true, RecordPrinter.Redacted)]
    public async Task RedactEntries_Should_Mark_Only_A_Collection_Holding_An_Entry(bool holdsEntry, string? expected)
    {
        var entries = new Dictionary<string, int>(StringComparer.Ordinal);
        if (holdsEntry)
        {
            entries["apiKey"] = 1;
        }

        await Assert.That(RecordPrinter.RedactEntries(entries)).IsEqualTo(expected);
        await Assert.That(RecordPrinter.RedactEntries<int>(null)).IsNull();
    }

    /// <summary>
    /// A connect ticket authorizes one connection without the usual credentials. The token shape is
    /// shared by the PTY, persistent-PTY and client-MCP connects, but each ticket is scoped to the
    /// connect that minted it. Its expiry stays visible.
    /// </summary>
    [Test]
    public async Task PtyTicketConnectToken_Should_Mask_The_Ticket_And_Show_Its_Expiry()
    {
        await Assert.That(ConnectToken().ToString()).IsEqualTo("PtyTicketConnectToken { Ticket = [REDACTED], ExpiresIn = 60 }");
    }

    /// <summary>The handoff ticket admits a replacement service to the live terminals until its expiry, which stays visible.</summary>
    [Test]
    public async Task PersistentPtyHandoff_Should_Mask_The_Ticket_And_Show_Its_Expiry()
    {
        await Assert.That(Handoff().ToString()).IsEqualTo(
            "PersistentPtyHandoff { Directory = /work/repo, InstanceId = inst_1, Ticket = [REDACTED], ExpiresAt = 1765000000000 }");
    }

    [Test]
    public async Task A_Pty_Connect_Token_Response_Should_Print_The_Ticket_Masked()
    {
        var response = new PtyConnectTokenResponse { Status = 200, ConnectToken = ConnectToken(), Location = new LocationPublicRef { Directory = "/work/repo" } };

        await Assert.That(response.ToString()).IsEqualTo(
            "PtyConnectTokenResponse { Status = 200, IsError = False, Error = , ConnectToken = PtyTicketConnectToken { Ticket = [REDACTED], ExpiresIn = 60 }, Location = LocationPublicRef { Directory = /work/repo } }");
    }

    [Test]
    public async Task A_Persistent_Pty_Connect_Token_Response_Should_Print_The_Ticket_Masked()
    {
        var response = new PersistentPtyConnectTokenResponse { Status = 200, ConnectToken = ConnectToken() };

        await Assert.That(response.ToString()).IsEqualTo(
            "PersistentPtyConnectTokenResponse { Status = 200, IsError = False, Error = , ConnectToken = PtyTicketConnectToken { Ticket = [REDACTED], ExpiresIn = 60 } }");
    }

    [Test]
    public async Task A_Client_Mcp_Token_Response_Should_Print_The_Ticket_Masked()
    {
        var response = new ExperimentalMcpClientTokenResponse
        {
            Status = 200,
            ConnectToken = ConnectToken(),
            Location = new LocationPublicRef { Directory = "/work/repo" },
        };

        await Assert.That(response.ToString()).IsEqualTo(
            "ExperimentalMcpClientTokenResponse { Status = 200, IsError = False, Error = , ConnectToken = PtyTicketConnectToken { Ticket = [REDACTED], ExpiresIn = 60 }, Location = LocationPublicRef { Directory = /work/repo } }");
    }

    [Test]
    public async Task A_Persistent_Pty_Handoff_Response_Should_Print_The_Ticket_Masked()
    {
        var response = new PersistentPtyHandoffResponse { Status = 200, Handoff = Handoff() };

        await Assert.That(response.ToString()).IsEqualTo(
            "PersistentPtyHandoffResponse { Status = 200, IsError = False, Error = , Handoff = PersistentPtyHandoff { Directory = /work/repo, InstanceId = inst_1, Ticket = [REDACTED], ExpiresAt = 1765000000000 } }");
    }

    /// <summary>Masking is the printed form only: the ticket reads back and goes back on the wire unchanged.</summary>
    [Test]
    public async Task PtyTicketConnectToken_Should_Keep_The_Ticket_On_The_Wire()
    {
        var json = WireBodyData.PersistentPtyConnectTokenBody;
        var token = JsonSerializer.Deserialize(json, OpenCodeJsonContext.Default.PtyTicketConnectToken)!;

        await Assert.That(token.Ticket).IsEqualTo("tkt_p1");
        await AssertSameJson(json, JsonSerializer.Serialize(token, OpenCodeJsonContext.Default.PtyTicketConnectToken));
    }

    /// <summary>Masking is the printed form only: the handoff ticket reads back and goes back on the wire unchanged.</summary>
    [Test]
    public async Task PersistentPtyHandoff_Should_Keep_The_Ticket_On_The_Wire()
    {
        var json = _fixtures.LoadJson("Serialization.known-persistent-pty-handoff.json");
        var handoff = JsonSerializer.Deserialize(json, OpenCodeJsonContext.Default.PersistentPtyHandoff)!;

        await Assert.That(handoff.Ticket).IsEqualTo("hnd_1");
        await AssertSameJson(json, JsonSerializer.Serialize(handoff, OpenCodeJsonContext.Default.PersistentPtyHandoff));
    }

    private static PtyTicketConnectToken ConnectToken() => new() { Ticket = Ticket, ExpiresIn = 60 };

    private static PersistentPtyHandoff Handoff() =>
        new() { Directory = "/work/repo", InstanceId = "inst_1", Ticket = Ticket, ExpiresAt = 1765000000000 };

    private static async Task AssertSameJson(string expectedJson, string actualJson)
    {
        using var expected = JsonDocument.Parse(expectedJson);
        using var actual = JsonDocument.Parse(actualJson);
        await Assert.That(actual.RootElement).IsEqualTo(expected.RootElement, EqualityComparer<JsonElement>.Create(JsonElement.DeepEquals))
            .Because($"expected JSON: {expectedJson}; actual JSON: {actualJson}");
    }

    private T Deserialize<T>(string fixture, JsonTypeInfo<T> typeInfo) =>
        JsonSerializer.Deserialize(_fixtures.LoadJson(fixture), typeInfo)
        ?? throw new InvalidOperationException($"Fixture '{fixture}' materialized null.");
}
