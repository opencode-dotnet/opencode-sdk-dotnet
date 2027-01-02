# 📝 Requests

Date: 2026-12-25

Every operation that sends anything takes one request record. They are plain immutable records you
fill with an object initializer — with one twist worth knowing before you write your first `PATCH`:
some members can say *"leave this alone"* and *"clear this"* as two different things.

- [🧱 The request record](#-the-request-record)
- [🔀 Absent, null, and set](#-absent-null-and-set)
- [🔎 Reading a member back](#-reading-a-member-back)
- [🔗 Query members](#-query-members)
- [📍 Per-call location](#-per-call-location)
- [📨 Request headers](#-request-headers)
- [🔌 Calling a plugin's RPC](#-calling-a-plugins-rpc)
- [💾 Models in your own JSON](#-models-in-your-own-json)
- [🧾 Members the schema does not explain](#-members-the-schema-does-not-explain)

## 🧱 The request record

A request is a `sealed record` with `init`-only members. Required members are C# `required`, so the
compiler refuses an initializer that omits one; everything else you leave out:

```csharp
var created = await client.Sessions.CreateSessionAsync(new SessionCreateRequest
{
    Title = "Fix the build",
    Model = new ModelRef { Id = "claude-sonnet-4-5", ProviderId = "anthropic" },
});
```

When every member is optional, the request itself is optional — `await session.UpdateAsync()` sends `{}`. Records are values, so `with` gives you a variation
without touching the original.

## 🔀 Absent, null, and set

A member the API document declares **both optional and nullable** is typed `Optional<T?>` instead
of `T?`, because for those members the server can tell three things apart:

| You write | Wire | Means |
|---|---|---|
| nothing | the member is not written at all | leave whatever the server has |
| `Title = null` or `Title = Optional<string?>.Null` | `"title": null` | send an explicit null |
| `Title = "Revised title"` | `"title": "Revised title"` | set this value |

Setting a value needs no ceremony — an implicit conversion takes the plain value, so `Title =
"Revised title"` is what you write. `default` is the absent state, which is why an unassigned member is
absent for free.

A collection expression is the exception: C# does not let one target an `Optional` collection
member, so `Permissions = [rule]` fails with CS9174. Build the collection first, and the implicit
conversion takes it from there:

```csharp
await client.Sessions.CreateSessionAsync(new SessionCreateRequest
{
    Permissions = new List<PermissionRule> { rule },
});
```

The session update request illustrates the three wire states:

```csharp
var session = client.Sessions.GetSessionClient("ses_1");
await session.UpdateAsync(new SessionUpdateRequest { Title = "Revised title" });
await session.UpdateAsync(new SessionUpdateRequest()); // {}
await session.UpdateAsync(new SessionUpdateRequest { Title = Optional<string?>.Null }); // {"title":null}
```

The operation returns 204; use `GetAsync` to observe the resulting session. What an explicit
null does is the server's decision. The SDK preserves the wire distinction and does not promise
that null always clears a value.

The experimental config update follows the same three states. `ExperimentalConfigUpdateRequest.Shell`
is an `Optional<string?>`: leave it out to keep the stored shell, assign `null` or
`Optional<string?>.Null` to remove it from the highest-precedence global configuration document,
and assign a path to set it there. Every member of the request is
optional, so `UpdateConfigAsync()` and `UpdateConfigAsync(null)` send an empty JSON object, `{}`,
which keeps the stored shell. A `null` request used to throw `ArgumentNullException`. The 204
response has no read-back body.

`Shell = default` now omits `shell` and keeps the stored shell, where it used to clear it. To clear
the shell, write `null`, `Optional<string?>.Null` or a `string?` variable that holds null.

The rule is keyed on the schema, not on the direction of one call: a schema a request body reaches
carries the wrapper everywhere it is used. A response-only property is untouched and stays an
ordinary `string?`, `ModelRef?`, and so on. For example, `ToolFileContent.Name` is an ordinary
`string?`:

```csharp
var name = content is ToolFileContent file ? file.Name : null;
```

## 🔎 Reading a member back

`Optional<T?>` has two members. `IsSet` is false only for the absent state, and `Value` is the
carried value — `null` both when the member is absent and when it carries an explicit null:

```csharp
var request = new SessionUpdateRequest { Title = Optional<string?>.Null };

Console.WriteLine(request.Title switch
{
    { IsSet: false } => "absent",
    { Value: null } => "explicit null",
    { Value: var title } => title,
});
```

Equality follows the same three states: `default` does not equal `Optional<string?>.Null`, and two
members carrying the same value are equal. To go back to absent, assign `default`.

## 🏷️ Enum values

The API's string enums (`VcsMode`, `PermissionEffect`, `SessionInboxDelivery` and the rest) are
value types, not C# `enum`s. A server newer than the SDK can send a value this SDK does not know, so
reading it never fails and writing it back keeps it as it was. The pinned values are static
properties, which you set and compare with `==`:

```csharp
var diff = await client.Vcs.GetDiffAsync(new VcsDiffRequest { Mode = VcsMode.Committed });

if (info.Mode == AgentInfoMode.Primary) { /* … */ }
```

A static property cannot be a `case` label or a pattern, so each enum also carries its wire
spellings as constants in a nested `Values` class, and `Value` returns a value's spelling. Match
`Value` against them with `switch` or a property pattern. A value a newer server sends matches none
of them, and `IsKnown` tells you so:

```csharp
switch (mode.Value)
{
    case VcsMode.Values.Committed: /* … */ break;
    case VcsMode.Values.Branch: /* … */ break;
    default: Console.WriteLine($"a mode this SDK does not know: {mode}"); break;
}

if (rule is { Effect.Value: PermissionEffect.Values.Allow }) { /* … */ }
```

## 🔗 Query members

Some operations put their inputs in the query string rather than the body, and the request record
carries those members instead. They are ordinary nullable members — a query member that is null is
simply not written, and the server's own default applies. This export example needs the
[`OPENCODE001` opt-in](experimental.md#opencode001):

```csharp
var export = await client.Experimental.GetSessionExportAsync("ses_1", new ExperimentalSessionExportRequest
{
    Sanitize = true,
});
```

Boolean query members are `bool?`. `true` writes the query text `true`, `false` writes `false`, and
`null` writes nothing; the wire still carries text, not a JSON boolean.

A request record can carry both at once — the body members serialize, the query members go into the
URL, and the initializer does not distinguish them. `PluginCheckRequest.Target` is a body
member and its `Location` is a query member:

```csharp
var check = await client.Plugins.CheckPluginUpdatesAsync(new PluginCheckRequest
{
    Target = "eslint",
    Location = new LocationSelector { Directory = "/repo/service" },
});
```

## 📍 Per-call location

The directory a call addresses reaches the server through two different channels, and
which one an operation reads is the document's decision, not yours to pick.

`OpenCodeRequestOptions.Location` is the per-call override of the ambient
`x-opencode-directory` header. It merges over
`OpenCodeClientOptions.Location` by directory — a set directory wins, an unset one inherits — and
only operations that resolve location from those headers read it:

```csharp
var scoped = await client.Plugins.ListPluginsAsync(requestOptions: new OpenCodeRequestOptions
{
    Location = new LocationSelector { Directory = "/repo/service" },
});
```

Most request records also carry a `Location` member of their own, for the operations whose document
declares a location **query** parameter. That one is part of the request, rides the URL, and is
independent of the headers above:

```csharp
var plugins = await client.Plugins.ListPluginsAsync(new PluginListRequest
{
    Location = new LocationSelector { Directory = "/repo/service" },
});
```

Creating a session is the third channel. The directory a new session works in is part of what
you create, so `SessionCreateRequest.Location` is a body member of a different type,
`LocationPublicRef`, whose `Directory` is required. The ambient and per-call headers do not choose
it. Without one the session starts in the server's own working directory. A child session, created
with `ParentId`, takes its parent's directory and ignores `Location`:

```csharp
var created = await client.Sessions.CreateSessionAsync(new SessionCreateRequest
{
    Location = new LocationPublicRef { Directory = "/repo/service" },
});
```

Calls on that session afterwards address the session's own directory.

The options object also carries [`NoThrow`](errors-and-responses.md#-ask-for-the-failure-as-data-instead),
so one per-call argument selects both it and the header override.

## 📨 Request headers

Set a client-wide header on `OpenCodeClientOptions.Headers`, or replace it for one call with
`OpenCodeRequestOptions.Headers`. Client headers are copied at construction; call headers are
copied at the call's start (each cursor page starts its own call). `client.Events.SubscribeAsync`
refuses per-call headers: its one shared connection carries only the client-wide ones.

```csharp
var options = new OpenCodeClientOptions { Endpoint = new Uri("http://localhost:4096") };
options.Headers.Add("X-Trace", "client");
using var client = new OpenCodeClient(options);
var info = await client.Server.GetInfoAsync(new OpenCodeRequestOptions
{
    Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["X-Trace"] = "call" },
});
```

Per-call headers win over SDK authentication, location and operation-declared headers, which win
over client-wide headers, which win over the SDK's `User-Agent`. Construction refuses client-wide
`Authorization` with a non-null `Password`, or `x-opencode-directory` with a non-null `Location`.
Content headers replace the body's headers and are dropped without a body. These headers reach
HTTP calls and streams, not terminal WebSocket upgrades or background-service info probes, so an
`Authorization` header does not authenticate terminals: use `Password` for a client that opens them.
Header values containing NUL (U+0000), CR, LF or any character above U+007F are refused with
`ArgumentException`.

One exception is the automatic media capability: with `MediaReferences` enabled, the SDK
replaces `X-OpenCode-Capabilities` after per-call headers on `ListMessagesAsync` (each page included),
`GetMessageAsync` and `ListInboxAsync`. See [media references](experimental.md#media-references)
for the per-call `InlineMedia` opt-out.

## ⏱️ How long a call may wait

A call fails with `OpenCodeTransportException` when the network makes no progress for a while:
no response headers, or no new bytes of the body. That window is 100 seconds by default. Change it
for the whole client, or for one call. `client.Experimental.GenerateSpeechAsync` uses the ordinary
window for response headers and each buffered read of the audio. On the durable session event stream
a per-call `NetworkTimeout` overrides the client value only while opening it; once open, it stays open until
you stop reading, the server ends it, or it fails. Automatic cursor traversals apply the window separately to every page request,
not to the whole walk. The event bus refuses a per-call `NetworkTimeout`, including
`Timeout.InfiniteTimeSpan`: it has windows of its own, set apart from this one, and
[reconnects](streaming.md) instead:

```csharp
using var client = new OpenCodeClient(new OpenCodeClientOptions
{
    Endpoint = new Uri("http://localhost:4096"),
    NetworkTimeout = TimeSpan.FromSeconds(30),
});

var sessions = await client.Sessions.ListSessionsAsync(requestOptions: new OpenCodeRequestOptions
{
    NetworkTimeout = TimeSpan.FromSeconds(5),
});
```

These calls answer only when work ends, so they wait with no window at all and your
cancellation token is their deadline:

- `client.Experimental.WaitForSessionAsync`, which waits for a session to go idle;
- `session.RunShellCommandAsync`, which waits for the shell command to exit;
- `session.RunCommandAsync`, which waits for the command to finish its work;
- `session.GenerateTextAsync` and `client.Experimental.GenerateTextAsync`, which wait for the whole
  text generation;
- `client.Experimental.GenerateImagesAsync` and `client.Experimental.GenerateDecisionsAsync`, which
  wait for image and decision generation;
- `client.Experimental.TranscribeAudioAsync`, which waits for the transcript;
- `client.Rpc.CallAsync`, which waits for the plugin's method to return.

The client-wide value does not reach them; a per-call value does:

```csharp
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10));
var result = await session.RunShellCommandAsync(new SessionShellRequest { Command = "dotnet test" }, cancellationToken: deadline.Token);
```

A shell command keeps running on the server when your call gives up, so retrying a failed
`RunShellCommandAsync` runs the command twice.

Both members take a value above zero and at most `int.MaxValue` milliseconds, or
`Timeout.InfiniteTimeSpan` for no window; anything else is refused when you set it.

## 🔌 Calling a plugin's RPC

A plugin can register an RPC, a method surface under an RPC id, and publish events.
`client.Rpc.CallAsync(rpcId, method, request)` is the raw call with JSON in and out. A definition
declares the plugin's methods once with your own types, as opencode's own client binds one. This
example is opencode's own goal plugin: `opencode.goal`, method `get`.

```csharp
using System.Text.Json.Serialization;

public sealed record GoalQuery([property: JsonPropertyName("sessionID")] string SessionId);

public sealed record GoalState
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("objective")]
    public required string Objective { get; init; }

    [JsonPropertyName("status")]
    public required string Status { get; init; }
}

public sealed record GoalChanged
{
    [JsonPropertyName("sessionID")]
    public required string SessionId { get; init; }

    [JsonPropertyName("goal")]
    public GoalState? Goal { get; init; }
}
```

The JSON metadata comes from a source-generated context, so the definition works under native AOT
and on .NET Framework:

```csharp
using System.Text.Json.Serialization;

[JsonSerializable(typeof(GoalQuery))]
[JsonSerializable(typeof(GoalState))]
[JsonSerializable(typeof(GoalChanged))]
internal sealed partial class GoalJson : JsonSerializerContext;

public static class GoalRpc
{
    public static readonly RpcDefinition Definition = new("opencode.goal");

    public static readonly RpcMethod<GoalQuery, GoalState> Get =
        Definition.Method("get", GoalJson.Default.GoalQuery, GoalJson.Default.GoalState);

    public static readonly RpcEventDefinition<GoalChanged> Changed =
        Definition.Event("changed", GoalJson.Default.GoalChanged);
}
```

```csharp
GoalState? goal = await client.Rpc.CallAsync(GoalRpc.Get, new GoalQuery(sessionId), cancellationToken: cancellationToken);
Console.WriteLine(goal is null ? "no goal" : $"{goal.Status}: {goal.Objective}");
```

`location` selects the location whose plugin answers, through the `location[directory]` query;
without it the server's default applies. The input goes through your metadata, so a null input is
sent as JSON null, as opencode's own client sends it. The result is null when the plugin returns
null or nothing, as the goal plugin does for a session without a goal. Your metadata decides whether
null is accepted: a value-type output refuses it unless its converter accepts null. The call waits
for the plugin's method like the raw call (see "How long a call may wait" above). `NoThrow` is refused.

A failure the RPC registry or the plugin reports throws `OpenCodeRpcException`, an
`OpenCodeApiException`, so an existing catch still sees it. `ErrorType` is `rpc.unavailable`,
`rpc.method_not_found`, `rpc.invalid_input`, `rpc.invalid_output`, `rpc.internal`, or the plugin's own
declared error type. `ErrorData` carries a declared error's data as a `JsonElement` that you read with
`Deserialize` and your context. An output that does not match your type throws
`OpenCodeTransportException`:

```csharp
try
{
    _ = await client.Rpc.CallAsync(GoalRpc.Get, new GoalQuery(sessionId), cancellationToken: cancellationToken);
}
catch (OpenCodeRpcException failure) when (failure.ErrorType == "rpc.unavailable")
{
    Console.WriteLine("The goal plugin is not loaded at this location.");
}
```

To call a definition by name, wrap it in a class of your own:

```csharp
public sealed class GoalClient(OpenCodeClient client)
{
    public Task<GoalState?> GetAsync(string sessionId, CancellationToken cancellationToken = default) =>
        client.Rpc.CallAsync(GoalRpc.Get, new GoalQuery(sessionId), cancellationToken: cancellationToken);
}
```

### 📨 A definition's events

A plugin's events arrive on the live event stream as `EventRpc`.
`client.Events.SubscribeAsync(GoalRpc.Changed, ...)` yields only that event with typed data:

```csharp
await foreach (var changed in client.Events.SubscribeAsync(GoalRpc.Changed, cancellationToken))
{
    Console.WriteLine($"{changed.Data.SessionId}: {changed.Data.Goal?.Status ?? "no goal"} ({changed.Event.Location.Directory})");
}
```

This is a subscription on the client's [shared feed](streaming.md#-the-live-event-stream) like any
other. It selects its own event type, so unrelated events never fill its 4,096-event queue; a
consumer slower than its own events can still overflow it. It skips `server.connected`: to refresh
after a gap, read the markers on a second subscription and read the goal again with `GoalRpc.Get` on
each later marker
([A live bus that reconnects](streaming.md#-a-live-bus-that-reconnects)). Connection state coalesces,
so watching it can miss a reconnect.

Data that does not match your type, or that your metadata reads as null, throws
`OpenCodeTransportException` and ends the loop. Cancelling the token throws
`OperationCanceledException`. There is no callback form: run the loop in a task of your own.

## 💾 Models in your own JSON

**Newer than version 2.2.2:** with that version, use a [nightly build](getting-started.md#nightly-builds-github-packages).

The SDK's models work in a source-generated JSON context of your own, also under native AOT and on
.NET Framework. Put them into your types and name those in the context; there is nothing to register:

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCode.Sdk.Models;

internal sealed record StoredSession(string Id, IReadOnlyList<ISessionMessageInfo> Messages);

[JsonSerializable(typeof(StoredSession))]
internal sealed partial class StoreJson : JsonSerializerContext;

internal static class SessionStore
{
    public static string Save(StoredSession session) => JsonSerializer.Serialize(session, StoreJson.Default.StoredSession);

    public static StoredSession? Load(string json) => JsonSerializer.Deserialize(json, StoreJson.Default.StoredSession);
}
```

A message or an enum value that this SDK does not know keeps its content, so you can store it and read
it back.

**On .NET 10 and earlier and on .NET Framework, a context with `ConfigInfo`, `ModelInfo`, `ProviderInfo`,
`IntegrationInfo` or `ConnectionCredentialInfo` does not build** until you act: the code that .NET generates for it
names their [experimental](experimental.md) members, and the compiler reports `OPENCODE001` there. Reference the
package `System.Text.Json` 11, whose generator prevents that, or
[opt in](experimental.md#opting-in) for the project. On .NET 11 it builds as it is.

In a model that your context reads itself, open JSON is a plain `Dictionary` behind
`IReadOnlyDictionary<string, JsonElement>`, such as the `Metadata` of a `SessionInfo`. Inside a union, such as a
message, and in all that the SDK returns, nobody can change these maps.

**What you store is opencode's own JSON, and it can change** with the opencode version that an SDK
release pins. A new required member makes an older text unreadable. For data that has to outlive an
upgrade, store the values that you need in a type of your own. A property naming policy of your context
changes the names in your types, and the models keep opencode's. Leave `DictionaryKeyPolicy` unset: it
would also rename the keys that a model holds as data, such as those in `Metadata`. In a type of your own
use a nullable member instead of `Optional<T>`, which works only as a member of the SDK's requests.

## 🧾 Members the schema does not explain

Most generated members say no more than "Gets the action value", because the pinned API document
describes no more. Some members need more than their types to use correctly. Where a rule below
comes from upstream's implementation at the pin (`v2.7.0`) rather than from the pinned contract,
it says so.

### Session model

`SessionInfo.Model` is the model recorded on the session, not a report of what ran. As upstream
implements it at the pin, a session you create with `CreateSessionAsync` records
`SessionCreateRequest.Model`. Without one it records none, even when its agent configures one, so a
null `Model` is normal: the server picks the model at each turn, as
[Choosing a model](getting-started.md#choosing-a-model) describes.

A new subagent session records the model the call names, else its agent's, else its parent's,
when one of them is set. If the parent's model has the `persistent` variant, whatever its provider,
the subagent tool drops that variant when inheriting the model. A Code Mode `agent()` child
keeps it. A command that runs as a subagent records the command's model, else its agent's (the
command's agent, or the parent's agent when the command names none), else the parent's. A new
child session an automation creates records the model the automation names, else its subagent's,
else the model of the session that created the automation. Neither drops the `persistent` variant. A fork
or an import copies the recorded model, and `SwitchModelAsync` sets it later.
To see which model ran, read `SessionMessageAssistant.Model` on each assistant message that
`EnumerateMessagesAsync` yields.

### Provider chunk timeout

`ProviderSettings.ChunkTimeout` and `ConfigProviderSettings.ChunkTimeout` set how long the server
waits for data from the model provider; `false` disables the limit. They are the server's timers
toward the provider. Neither is the SDK's connection-pool idle timeout or a network timeout of an
SDK call. As upstream implements it at the pin, an HTTP model request waits up to 900,000 ms
(15 minutes) between response chunks when the setting is unset. A session turn sent to a model
whose transport is `websocket` uses the same setting as the socket's idle timeout, and falls back
to 30 minutes when it is unset.

### Session permissions

For model tool calls, see [answering permissions and questions](streaming.md#-answering-permissions-and-questions)
for a complete event-bus recipe.

A session's permission rules travel in `Permissions` on `SessionCreateRequest` and
`SessionUpdateRequest`. An update **replaces the whole ruleset**, so send every rule the session
should keep:

```csharp
var session = client.Sessions.GetSessionClient("ses_1");
await session.UpdateAsync(new SessionUpdateRequest
{
    Permissions = new List<PermissionRule>
    {
        new() { Action = "deploy", Resource = "*", Effect = PermissionEffect.Ask },
        new() { Action = "deploy", Resource = "staging/*", Effect = PermissionEffect.Allow },
    },
});
```

`CreatePermissionAsync` asks the server to evaluate an action against those rules. It answers at
once with the resulting `Effect`; `Ask` means the server recorded a pending request, which
`ListRequestsAsync` lists and `ReplyToPermissionAsync` answers with a `Decision` of `Once`,
`Always`, or `Reject`:

```csharp
var asked = await session.CreatePermissionAsync(new SessionPermissionCreateRequest
{
    Action = "deploy",
    Resources = ["prod/api"],
});

if (asked.Permission.Effect == PermissionEffect.Ask)
{
    await session.ReplyToPermissionAsync(asked.Permission.Id, new SessionPermissionReplyRequest
    {
        Decision = PermissionReply.Once,
    });
}
```

Listing permission requests or forms for a directory boots that location, including its plugins.

How the server evaluates, as upstream implements it at the pin:

- `Action` and `Resource` are wildcard patterns — `*` matches any run of characters, `?` one
  character — and the **last** matching rule wins. An `Allow` for `artifact_publish` or `handoff` must name
  that action explicitly. A rule with an absolute path also covers a file that a `read` or `edit` request
  names relative to the session's directory; the request's `Resources` keep the relative path. When no rule matches, the rule evaluator yields
  `Ask`; saved grants and permission hooks can still change the final effect, and for unattended
  work an otherwise-`Ask` result is allowed only when the unattended rules allow every resource,
  and denied otherwise.
- The session's rules come after its agent's rules, so a session rule overrides an agent rule for
  the same match. A `Deny` from those rules wins over any saved grant.
- A side thread refuses `edit`, and every subagent but `explore`, whatever the rules say. Its shell
  commands follow the session's rules, so they can still change files.
- Managed policy can deny a tool call, require approval even if a rule allows it, or prevent the
  server from saving or using a grant. A required approval is denied when nobody is present.
- Offer `Always` only when the pending request has a nonempty `Save` list. The server saves a
  project grant for those resources. If `Save` is missing or empty, `Always` still allows this
  request and the reply event still says `Always`, but the server saves no grant and does not
  reevaluate other requests.
- `Reject` also rejects other pending requests in the same session with the same `Source?.MessageId`.
  Two missing message IDs match. Requests from a different message remain pending.

### Session environment

`SetEnvironmentAsync` replaces all variables of the session. Variables that you leave out are gone. On
Windows include `SystemRoot`, or PowerShell may not start.

### Worktree paths

`WorktreeCreateRequest.Directory` is the **parent** directory and `Name` the child: the server
joins them to choose the destination, and the response's `Worktree.Directory` reports the canonical
directory the project's worktree strategy created. `ProjectId` comes
from resolving a location:

```csharp
var location = await client.GetLocationAsync(new LocationRequest
{
    Location = new LocationSelector { Directory = "/repo" },
});

var created = await client.Worktrees.CreateWorktreeAsync(new WorktreeCreateRequest
{
    ProjectId = location.ResolvedLocation.Project.Id,
    Directory = "/work/trees", // the parent
    Name = "feature-x",        // the child
});

Console.WriteLine(created.Worktree.Directory); // /work/trees/feature-x
```

Upstream fills the gaps itself at the pin: an unset `Directory` uses the project's configured
worktree directory, or else a folder under the server's data directory; an unset `Name` gets a
generated name; and when the path already exists, the server tries the name with `-2` through
`-10` appended before it refuses with 400 "Worktree destination already exists: <path>". Removing a
worktree has its own pitfalls — see
[when a worktree remove is refused](errors-and-responses.md#when-a-worktree-remove-is-refused).

### File-system entry paths

`ListEntriesAsync` returns paths relative to the location, even when you list a subdirectory.
It uses the location's native separators. `FindEntriesAsync` joins segments with `/`; it ranks
file and directory paths by fuzzy match, and the HTTP API has no search in file contents. Both
append a native separator to directory entries (`/`, or `\` on Windows). Remove that final
separator only for directories: a backslash can be part of a Unix filename. These formats
come from upstream's implementation at the pin.

### Timestamps

The time members whose XML states a unit are milliseconds since the Unix epoch. Other timestamp
members are also epoch milliseconds as upstream's writers produce them at the pin: event `Created`,
`ProjectTime` members, integration attempt `Created` and `Expires`, `CredentialOAuth.Expires`,
`SessionStepStartedData.Started`, and `SessionRetryScheduledData.At`. Each keeps its generated type
(`double` or `long`, as the schema declares). A `CredentialOAuth.Expires` value of `0` means
no expiry time is recorded. It does not tell you whether the credential is usable.

`VoiceWebSocketTransport.ExpiresAt` is in **seconds** since the Unix epoch. At the pin, upstream
computes seconds for Gemini and direct WebSocket connections, and passes on the value of OpenAI and
xAI, which is in seconds too.
`PersistentPtyHandoff.ExpiresAt` is milliseconds since the Unix epoch, as upstream's daemon writes
it at the pin.

### Shell timeout

`ShellCreateRequest.Timeout` is in **milliseconds**. Leave it unset, or send `0`, for no timeout;
when it runs out, the server stops the command. That is upstream's implementation at the pin —
the pinned schema declares only a non-negative integer:

```csharp
var shell = await client.Shells.CreateShellAsync(new ShellCreateRequest
{
    Command = "dotnet test",
    Timeout = 600_000, // ten minutes, in milliseconds
});
```

The shell **tool** has different rules. In an ordinary session, a foreground command moves to
the background when its wait expires. A positive timeout on a nonpersistent background command
stops it.

In Code Mode, a nonpersistent command stops on timeout and the tool call fails. An omitted
timeout means ten minutes, and `0` means none. There is no maximum.

A shell tool call marked persistent runs in the background without a timeout in both ordinary
sessions and Code Mode. Automations cannot start a
persistent shell.

An automation can also set a **run** timeout as a duration such as `"10 minutes"`. For a code
action (`AutomationCodeActionInput`) it limits the program, independently of any shell timer.
For a fixed shell action (`AutomationShellActionInput`) it includes launch time and stops the
command on expiry. Neither action has a run limit by default.

### Plugin GUI files

`GetGuiAsync` with `Include = PluginGuiRequestInclude.Files` also returns the files of the plugin's
`Directory` that its GUI loads, as UTF-8 text sorted by path. Each `PluginGuiFile.Path` is relative
to `Directory` and uses `/` on every platform. As upstream implements it at the pin, the server keeps
`plugin.toml`, `.js`, `.jsx`, `.ts`, `.tsx`, `.json`, `.html`, `.css` and `.wgsl` files, and `.svg`
files under `icons/` at most two folders deep. It skips type declarations (`.d.ts`), folders whose
name starts with `.`, `node_modules` and `target`, links that lead outside `Directory`, files that
are not valid UTF-8, and files it cannot read. It reads folders at most 15 levels below `Directory`
and does not report the deeper ones it skips.

The server returns no files when the folder exceeds a limit: 512 files, 2 MiB in one file, or
16 MiB in total. `FilesError` then names the limit, for example
`plugin folder exceeds 512 file limit`. A plugin whose directory no longer exists returns an
empty list.

With `Include`, `Revision` covers the files too. Check `FilesError` first: the server reports an
exceeded limit whatever revision you sent, and that response's `Revision` does not cover any files.
Otherwise, when `Files` is set, it holds the current files; an empty list is a valid set. Keep that set with its
`Revision`, and send the revision back in a later request: when nothing changed, the bundle comes
back with that revision and `Files` null, so keep the files you have. The SDK treats the revision as
opaque text:

```csharp
// Use the ID of an active plugin that has a GUI.
var request = new PluginGuiRequest { Id = "acme.gui", Include = PluginGuiRequestInclude.Files };
IReadOnlyList<PluginGuiFile>? files = null;
string? revision = null;

// Run this whenever you need the files; it downloads them only when they changed.
var gui = (await client.Plugins.GetGuiAsync(request with { Revision = revision })).Gui;
if (gui.FilesError is { } error)
{
    Console.WriteLine(error); // The folder exceeds a limit, and no files came back.
}
else if (gui.Files is { } current)
{
    (files, revision) = (current, gui.Revision);
}
```

---

Next: [errors and responses](errors-and-responses.md) for what comes back, or
[pagination](pagination.md) for the two operations that answer in pages.
