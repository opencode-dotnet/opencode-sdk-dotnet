# 🚀 Getting started

Date: 2026-12-25

Install the package, make your first call, and get an answer from a model: that takes about ten minutes.
The rest of the page is for when you build your own application.

- [📦 Install](#-install)
- [▶️ Your first call](#️-your-first-call)
- [💬 Your first answer](#-your-first-answer)
- [🔌 A client for a server you run](#-a-client-for-a-server-you-run)
- [🧰 More calls](#-more-calls)
- [🧭 How the client is organised](#-how-the-client-is-organised)
- [🧱 Other packages and projects](#-other-packages-and-projects)
- [➡️ Where to go next](#️-where-to-go-next)

## 📦 Install

In a console project for .NET 10 or .NET 11:

```bash
dotnet add package OpenCodeDotNet.Sdk
npm install -g @opencode/cli@2.7.0
```

> **The package id is not the namespace.** You install `OpenCodeDotNet.Sdk` and you write
> `using OpenCode.Sdk;` — nuget.org reserves the `OpenCode.` id prefix for an unrelated owner, so
> the artifact carries a different name than the code inside it.

For dependency injection, a nightly build or a .NET Framework project, see
[other packages and projects](#-other-packages-and-projects).

## ▶️ Your first call

This program starts a private server, creates a session and prints its ID. It needs no model:

```csharp
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

await using var server = await OpenCodeServer.StartAsync();
using var client = server.CreateClient();

var created = await client.Sessions.CreateSessionAsync(new SessionCreateRequest { Title = "Hello from .NET" });
Console.WriteLine($"Session: {created.Session.Id}");
```

```text
Session: ses_d5237a811ffe4bIRbok0N3iAfk
```

The server is a new process, but it uses this machine's opencode configuration and history. Disposing it
stops the process. [Connection modes](connection-modes.md) shows the other ways to reach a server.

## 💬 Your first answer

This program picks a free model of opencode's own provider, sends a prompt and prints the answer while the
model writes it. It gives up after two minutes with an `OperationCanceledException`, and earlier when
the server does not start or loads no plugin.

```csharp
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var token = deadline.Token;

await using var server = await OpenCodeServer.StartAsync(cancellationToken: token);
using var client = server.CreateClient();

// To use your own provider, replace this block with: var model = new ModelRef { Id = "...", ProviderId = "..." };
await client.LanguageModels.WaitForDefaultAsync(cancellationToken: token);
var catalog = await client.LanguageModels.ListModelsAsync(cancellationToken: token);
var model = catalog.Models.FirstOrDefault(static m =>
    m.ProviderId == "opencode" && m.Cost.Count > 0 && m.Cost.All(static c => c.Input <= 0 && c.Output <= 0));
if (model is null)
{
    await Console.Error.WriteLineAsync("No opencode model lists zero input and output rates yet. The server may still be loading plugins: run the program again.");
    return;
}

var created = await client.Sessions.CreateSessionAsync(
    new SessionCreateRequest { Model = new ModelRef { Id = model.Id, ProviderId = model.ProviderId } },
    cancellationToken: token);

// Subscribe before you prompt: the live event stream has no replay.
await using var events = client.Events.SubscribeAsync(cancellationToken: token).GetAsyncEnumerator();
await events.MoveNextAsync();

await client.Sessions.GetSessionClient(created.Session.Id)
    .PromptAsync(new SessionPromptRequest { Text = "In one sentence, what is a typed SDK?" }, cancellationToken: token);

while (await events.MoveNextAsync())
{
    switch (events.Current)
    {
        case SessionTextDelta delta when delta.Data.SessionId == created.Session.Id:
            Console.Write(delta.Data.Delta);
            break;
        case SessionExecutionSucceeded done when done.Data.SessionId == created.Session.Id:
            Console.WriteLine();
            return;
        case SessionExecutionFailed failed when failed.Data.SessionId == created.Session.Id:
            Console.WriteLine($"the turn failed: {failed.Data.Error.Message}");
            return;
        case SessionExecutionInterrupted stopped when stopped.Data.SessionId == created.Session.Id:
            Console.WriteLine($"the turn was interrupted: {stopped.Data.Reason}");
            return;
    }
}
```

- **Subscribe before you prompt.** The live events have no replay: what happens before you listen is gone.
- **The folder.** The session runs in the folder you start the program from. The agent can read that folder's
  files, and what it sends, your prompt included, goes to the model's provider.
- **The model.** Free `opencode/*` models need no login; their list changes, and they have limits.
  [Choosing a model](#choosing-a-model) shows how to use your own provider.
- **Permission requests.** This program answers none, so an agent that asks waits until the time is up.
  [Streaming](streaming.md#-answering-permissions-and-questions) shows how to answer.
- **What the agent may do.** "Change nothing" in a prompt is a request to the model, not a lock.
  [Permission rules](requests.md#session-permissions) are the lock.
- **In an application,** use the longer recipe in [Streaming](streaming.md#️-streaming-an-answer-as-it-arrives). It also finds
  your own prompt among several, and copes with events that a newer server has changed.
  [QuickStart](../../playground/quickstart/README.md) is this program as an app you can run; it also waits for the
  server's start and reports retries.

## 🔌 A client for a server you run

`OpenCodeClient` is the root. It owns its transport, so construct it once and keep it — a singleton
per server is the intended shape, not a per-call object.

```csharp
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
```

```csharp
using var client = new OpenCodeClient(new OpenCodeClientOptions
{
    Endpoint = new Uri("http://127.0.0.1:4096"),
    Password = Environment.GetEnvironmentVariable("OPENCODE_PASSWORD"),
});
```

Set `OpenCodeClientOptions.Endpoint` and choose authentication for your server; the other options
have defaults:

| Member | Type | Meaning |
|---|---|---|
| `Endpoint` | `Uri?` | The server's base address. Required. |
| `Password` | `string?` | The HTTP Basic password. A CLI-started server always requires authentication; it generates and prints `server password <pw>` when you configure none. `null` disables SDK-generated Basic authentication: caller `Authorization` can authenticate ordinary HTTP calls, and client-wide `Headers` also authenticate the shared event feed, which refuses per-call headers. Authenticated terminal upgrades require `Password`. Other values are sent exactly as written. See [request headers](requests.md#-request-headers). |
| `Username` | `string` | The Basic username. Defaults to `opencode` — the only username the pinned server accepts — so leave it alone unless upstream changes. |
| `Location` | `LocationSelector?` | The ambient directory header values, overridable per call; only operations that resolve location from those headers use them. |
| `NetworkTimeout` | `TimeSpan?` | The ordinary call's no-progress window; `null` means 100 seconds. See [call windows](requests.md#️-how-long-a-call-may-wait) for exceptions and per-call overrides. |
| `EventStreamIdleTimeout` | `TimeSpan?` | The live event stream's idle window; `null` means 45 seconds. Keep it above the server's 15-second keepalive; see [reconnection](streaming.md#-a-live-bus-that-reconnects). |
| `Headers` | `IDictionary<string, string>` | Headers every HTTP request and event stream sends, copied when the client is built; a per-call `OpenCodeRequestOptions.Headers` value replaces one by name. Terminal upgrades do not send them. See [request headers](requests.md#-request-headers). |
| `HttpHandler` | `HttpMessageHandler?` | Your HTTP transport, or `null` for the SDK-owned default. See [supplying a handler](connection-modes.md#-supplying-a-handler). |
| `MediaReferences` | `bool` | Defaults to `false`; experimental (`OPENCODE001` opt-in). See [media references](experimental.md#media-references). |

Session creation selects its location from `SessionCreateRequest.Location`; leaving it unset uses
the server's working directory. Session listing filters with `SessionListRequest.Directory` or
`Project`, independently of these headers. See the [location contract](../architecture/client-runtime.md#location)
for ambient and per-call header behavior.

> **🔑 The client reads no environment variables of its own.** `OPENCODE_PASSWORD` above is
> *your* code reading *your* environment — exactly how opencode's own CLI layers it. Options are
> snapshotted at construction, so changing the environment later never reaches a live client. The
> background-service doors that read the environment are listed in the canonical
> [construction contract](../architecture/client-runtime.md#construction-and-transport-ownership).

Options are validated when the client is built: a missing endpoint or a blank or colon-bearing
username throws straight away rather than on the first call.

## 🧰 More calls

### Is the server alive?

```csharp
var info = await client.Server.GetInfoAsync();

Console.WriteLine($"opencode {info.ServerInfo.Version} (pid {info.ServerInfo.Pid})");
```

`GetLocationAsync` and `ReloadLocationsAsync` live directly on the root client. Status lives on `Server`.

### Create a session and send a prompt

A **session** is a durable conversation. Create one, take a handle bound to its id, and post to it:

```csharp
var created = await client.Sessions.CreateSessionAsync(new SessionCreateRequest { Title = "hello from .NET" });
var session = client.Sessions.GetSessionClient(created.Session.Id);

var prompt = await session.PromptAsync(new SessionPromptRequest { Text = "Summarize this repository." });

Console.WriteLine($"queued {prompt.Prompt.Id} in session {created.Session.Id}");
```

`PromptAsync` **queues** the turn and returns the inbox entry it created — the assistant's
answer arrives asynchronously, which is what [streaming](streaming.md) is for. `GenerateTextAsync`
returns text from the existing session context without adding messages to its history; usage
still updates the session totals:

```csharp
var generated = await session.GenerateTextAsync(new SessionGenerateRequest { Prompt = "Name three C# testing libraries." });

Console.WriteLine(generated.Generate.Text);
```

To keep the conversation and still get the answer in a console app, listen on the event bus,
prompt, and read until the session's turn ends; then read its messages. Open the bus first: an
event published before you listen is gone.

```csharp
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
await using var events = client.Events.SubscribeAsync(cancellationToken: deadline.Token).GetAsyncEnumerator();

// server.connected marks admission to the bounded shared feed, not liveness or replay of earlier business events.
await events.MoveNextAsync();

await session.PromptAsync(new SessionPromptRequest { Text = "Summarize this repository." }, cancellationToken: deadline.Token);

while (await events.MoveNextAsync())
{
    if (EndsTurn(events.Current, created.Session.Id))
    {
        break;
    }
}

await foreach (var message in session.EnumerateMessagesAsync(new SessionMessageListRequest { Order = ListOrder.Ascending }, cancellationToken: deadline.Token))
{
    if (message is SessionMessageAssistant assistant)
    {
        foreach (var text in assistant.Content.OfType<SessionMessageAssistantText>())
        {
            Console.WriteLine(text.Text);
        }
    }
}
```

Use the `EndsTurn` and `SessionOf` helpers from [Streaming](streaming.md#-waiting-for-a-turn-to-end)
with this snippet. The server publishes exactly one of the three ending events each time the
session goes from working to idle, and the deadline is yours to set. [Streaming](streaming.md#-waiting-for-a-turn-to-end)
explains the order and why `SessionIdle` is not the event to wait for.

`client.Experimental.WaitForSessionAsync(created.Session.Id)` waits for the same moment in one
call, without the bus. Upstream serves it as an experimental route, so it needs an
[opt-in](experimental.md#opencode001) and may still move.

### Choosing a model

Free `opencode/*` models work out of the box, with no login. Their list changes, and they have
limits: a turn can fail with `provider.free-limit`. What your agent sends, including prompts, goes
to that model's third-party provider.

To connect your own provider, use the CLI's `opencode auth login [<target>]`. The optional target
is an integration ID, name, or well-known provider URL; the command connects that integration,
which the server then picks up. `opencode auth list` lists integrations and credentials.
`client.Providers` and `client.LanguageModels` show what is available, as below.

Leave `Model` unset on the session to let the server choose at turn time. A session
with no model prefers the selected agent's configured model and variant when that model is
available; otherwise it uses the location-default resolver. `client.LanguageModels.GetDefaultAsync()`
reads only the location default, so its result can differ from the model an unset session uses.

To pick one yourself, read the current catalog. `ListModelsAsync` returns only enabled models
available to this server, so filtering on `Enabled` adds nothing:

```csharp
var providers = await client.Providers.ListProvidersAsync();
var models = await client.LanguageModels.ListModelsAsync();
Console.WriteLine($"{providers.Providers.Count} providers, {models.Models.Count} models");

var model = models.Models.FirstOrDefault();
if (model is not null)
{
    var created = await client.Sessions.CreateSessionAsync(new SessionCreateRequest
    {
        Title = "picked a model",
        Model = new ModelRef { ProviderId = model.ProviderId, Id = model.Id },
    });
    Console.WriteLine($"session {created.Session.Id} on {model.ProviderId}/{model.Id}");
}
```

- **`ModelRef.Id` takes `ModelInfo.Id`, never `ModelInfo.ModelId`.** The former is the catalog
  identity; the latter is the provider's own model id. They can differ for an aliased model.
- **Enabled does not mean usable.** A turn can still fail with `provider.quota`, or
  `provider.free-limit` when a free tier's limit is reached. No HTTP route checks an account's
  usability ahead of a turn.
- **Catalogs are observations during asynchronous plugin activation.** A successful status call
  does not make them complete, and the SDK's plugin wait (next point) is bounded, not a wait for
  activation to finish: when your application expects a particular provider or model,
  wait for that identity under a caller-owned cancellation deadline (`GLOSSARY.md`, Plugin activation).
- **No call waits for plugins on the server; give activation a moment at startup.**
  Since opencode 2.4.0 the server never waits for plugin activation: right after startup, or after
  a config or plugin change, listing models, providers, agents or integrations answers with what
  has loaded so far, so a list can be empty or partial. Artifact routes take their session's or
  artifact's location when the request names none.
  Call `client.Plugins.WaitForPluginsAsync()` before listing agents or integrations to give plugins
  a moment to load. A long-lived application can instead refresh a catalog on its matching event,
  such as `EventType.ModelUpdated`, `EventType.ProviderUpdated` or `EventType.PluginUpdated`, as
  opencode's own clients do. An event without a location can concern any location: when one arrives,
  refresh every location you have loaded, as opencode's app does.

  ```csharp
  await client.Plugins.WaitForPluginsAsync();
  ```

  When no plugin has loaded after about five seconds, this wait and `WaitForDefaultAsync` throw an
  `OpenCodeException`, because a catalog read now would be incomplete; opencode's own commands that
  print a catalog stop there too. The server may only be slow: call the wait again, or read the
  catalog without waiting and accept that it can be empty.

  Experimental generation and voice use the global config's location, not the request's;
  a default-model wait on one location does not establish their activation.
  Usage limits, web search queries and voice still return `ServiceUnavailableError` for upstream
  failures. Before anything model-related, call
  `WaitForDefaultAsync`: it first runs the same wait as `WaitForPluginsAsync`, like opencode's CLI
  one-shot commands, listing the location's plugins until non-empty, waiting 25 ms after each empty
  answer for about five seconds, then reads the default model once. When the list is still empty, it
  fails before that read. A failed plugin list is ignored and ends the wait early. Every failure of the default read propagates, including
  `ServiceUnavailableError`, with no further attempt. A non-empty plugin
  list is not a completion barrier: a catalog can still grow after the method returns. On a mocking
  instance built through the protected constructor, it skips the poll and reads once. The bound is
  at most about five seconds of polling plus one read, plus request time: the polling schedule
  limit is checked after answers, not a deadline that interrupts requests. If a later config or
  plugin change starts activation again, call it before the next model call.

  ```csharp
  await client.LanguageModels.WaitForDefaultAsync();
  ```
- **The VCS summary can start empty, per location.** Right after start,
  `client.Vcs.GetVcsAsync()` can return a null `Provider` and null branches until the location's
  git plugin has refreshed. Outside a repository, `Provider` stays null, so do not use a non-null
  provider as a general readiness condition. With a provider set, a null `Branch.Current` can
  mean a detached HEAD or a failed Git call. `VcsBranchUpdated` fires only when the current
  branch changes; it is not a provider-readiness signal.
- **Neither create nor prompt validates the ref.** A wrong provider/catalog-id pair surfaces later
  as a failed turn rather than a typed model error at the call.

The catalog calls above resolve their location the same way the rest of the client does: from the
client's ambient `Location`, or the server's own working directory when you set none. Each request
type carries its own `Location` if you want to read one location's catalog from a client pointed at
another. Creating a session is different: its directory comes from the request body, so
`SessionCreateRequest.Location` is a `LocationPublicRef`, not a `LocationSelector`. See
[per-call location](requests.md#-per-call-location).

And **provider inventory is the machine's ambient opencode configuration**, not something the SDK
or the launcher supplies. With no login, the catalog still holds the free `opencode/*` models.
`OpenCodeServer.StartAsync` starts a fresh process, not a fresh machine; `GetDefaultAsync()` can
legitimately return a null `Default`.

To change an existing session's model, use `SessionClient.SwitchModelAsync` through `client.Sessions.GetSessionClient(id)`; it affects later turns, and an unavailable model is reported only when a turn runs.

### Export a session transcript

`Experimental.GetSessionExportAsync` hands back the session plus every settled message in one `SessionTransferData`,
and `Experimental.ImportSessionAsync` takes that same shape back at a location (answering 409 for an id that
already exists); both need the [`OPENCODE001` opt-in](experimental.md#opencode001):

```csharp
var export = await client.Experimental.GetSessionExportAsync(created.Session.Id, new ExperimentalSessionExportRequest { Sanitize = true });

Console.WriteLine($"{export.SessionExport.Messages.Count} messages from {export.SessionExport.Info.Id}");
```

> **✂️ `Sanitize` redacts by design.** With `Sanitize = true` the server rewrites
> message text to placeholders before it answers — `[redacted:text:<messageId>]` for user text,
> `[redacted:synthetic:<messageId>]` for synthetic text, `[redacted:session-title:<sessionId>]` for
> the title, and the same treatment for the directory. Ids, types, order, and count all survive
> untouched. So a sanitized export is for sharing the *shape* of a conversation, never for
> comparing transcripts: compare ids, not text. Leave `Sanitize` unset or `false` when you want the
> conversation itself. Verified on `@opencode/cli@2.0.2`.

`Experimental` methods take route identifiers explicitly, including session IDs. Import uses
`ExperimentalSessionImportRequest`.

## 🧭 How the client is organised

The root client exposes **27 families** as properties — `Sessions`, `Events`, `Ptys`,
`PersistentPtys`, `Shells`, `Providers`, `LanguageModels`, `Agents`, `Skills`, `Commands`,
`Permissions`, `Credentials`, `Config`, `Projects`, `Worktrees`, `Vcs`, `FileSystem`,
`Forms`, `Integrations`, `McpServers`, `Plugins`, `References`, `Rpc`, `Server`,
`Websearch`, `Debug`, and `Experimental`:

```csharp
var providers = await client.Providers.ListProvidersAsync();
var agents = await client.Agents.ListAgentsAsync();

Console.WriteLine($"{providers.Providers.Count} providers, {agents.Agents.Count} agents");
```

Each area of the API, with its entry point and the guide that covers it:

| Area | Entry point | Guide |
|---|---|---|
| Sessions, messages, prompts | `client.Sessions` | [Requests](requests.md), [Pagination](pagination.md) |
| Durable session event streams | `client.Experimental.ReadSessionLogAsync` | [Streaming](streaming.md) |
| The live event stream | `client.Events` | [Streaming](streaming.md) |
| Terminals and persistent terminals | `client.Ptys`, `client.PersistentPtys` | [Terminals](terminals.md) |
| Shell commands | `client.Shells` | [Requests](requests.md) |
| Files and version control | `client.FileSystem`, `client.Vcs`, `client.Worktrees` | [Requests](requests.md) |
| Permissions and forms | `client.Permissions`, `client.Forms` | [Requests](requests.md) |
| Models and providers | `client.Providers`, `client.LanguageModels`, `client.Credentials` | — |
| Agents, commands, skills, plugins | `client.Agents`, `client.Commands`, `client.Skills`, `client.Plugins` | — |
| MCP servers and integrations | `client.McpServers`, `client.Integrations` | — |
| Application-hosted MCP tools | `client.Experimental.ConnectClientMcp` | [Client-hosted MCP](experimental.md#client-hosted-mcp) |
| Pages on the server's machine for an attached browser | `client.Experimental.ConnectBrowserTunnelAsync` | [Browser tunnel](experimental.md#browser-tunnel) |
| Configuration, projects, references | `client.Config`, `client.Projects`, `client.References` | — |
| Server info and pairing | `client.Server` | [Connection modes](connection-modes.md) |
| Locations | `client.GetLocationAsync`, `client.ReloadLocationsAsync`, `client.Debug` | [Requests](requests.md) |
| Web search | `client.Websearch` | — |
| Plugin RPC, raw or through a typed definition | `client.Rpc` | [Requests](requests.md) |
| Operations upstream marks experimental | `client.Experimental` | [Experimental APIs](experimental.md) |

The terminal connections (`pty.connect`, `experimental.persistentPty.connect`), client-hosted MCP
attachment and the browser tunnel are WebSocket upgrades outside the HTTP pipeline. The hand-written
`PtySession`, `PersistentPtySession`, `ClientMcpConnection` and `BrowserTunnelConnection` types expose
these four connections.
[Client-hosted MCP](experimental.md#client-hosted-mcp)
also provides `CreateClientMcpConnectTokenAsync` for browser tickets through the HTTP pipeline.

Two shapes repeat everywhere, and once you have seen them the rest of the surface reads itself:

- **Collection client → bound handle.** Where the API keys operations by an id, the collection
  client has a `Get*Client(id)` factory and the handle carries the id-keyed operations:
  `client.Sessions.GetSessionClient(id)`, `client.Ptys.GetPtyClient(id)`,
  `client.PersistentPtys.GetPersistentPtyClient(id)`. The handle is a cheap value — take one per
  id, keep it as long as you like.
- **A shared optional tail.** Generated operations and automatic cursor traversals take
  `requestOptions` before `cancellationToken`. Where present, `request` carries the body and query
  and is optional when every member is. `requestOptions` selects per-call behaviour such as
  location and network timeout; [`NoThrow`](errors-and-responses.md#-ask-for-the-failure-as-data-instead)
  is available on one-shot calls but refused by streams and automatic traversals. The token is the
  usual one; name it as `cancellationToken: token` when omitting the options. [Requests](requests.md)
  covers what goes in the request argument, including the members that tell "leave this alone"
  apart from "clear this".

## 🧱 Other packages and projects

The packages target `netstandard2.0`, `net472`, `net10.0`, and `net11.0`, so any project on one of
those works — a .NET Framework project after one language setting, below. A project on an older
.NET, such as `net8.0` or `net9.0`, still installs the `netstandard2.0` asset but gets a build
warning: that runtime is not one the packages are tested on.

For [dependency injection](connection-modes.md#-registering-with-dependency-injection), add the second package:

```bash
dotnet add package OpenCodeDotNet.Sdk.Extensions
```

### Nightly builds (GitHub Packages)

Every code push to `master` publishes a nightly of the next version, `{version}-nightly.{yyyyMMdd}.g{shortSha}`, to GitHub Packages:

```bash
# Add the GitHub Packages source (PAT: classic token with the read:packages scope)
dotnet nuget add source https://nuget.pkg.github.com/opencode-dotnet/index.json \
  --name github-opencode-sdk \
  --username YOUR_GITHUB_USERNAME \
  --password YOUR_GITHUB_PAT \
  --store-password-in-clear-text

# Install the nightly packages
dotnet add package OpenCodeDotNet.Sdk --prerelease --source github-opencode-sdk
dotnet add package OpenCodeDotNet.Sdk.Extensions --prerelease --source github-opencode-sdk
```

To keep the token out of shell history, put the source and its credentials in a `nuget.config` instead:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="github-opencode-sdk" value="https://nuget.pkg.github.com/opencode-dotnet/index.json" />
  </packageSources>
  <packageSourceCredentials>
    <github-opencode-sdk>
      <add key="Username" value="%GITHUB_USERNAME%" />
      <add key="ClearTextPassword" value="%GITHUB_PAT%" />
    </github-opencode-sdk>
  </packageSourceCredentials>
</configuration>
```

> **🔑 GitHub Packages authentication**: GitHub Packages requires a
> [classic Personal Access Token](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/creating-a-personal-access-token)
> with the `read:packages` scope, even for public packages. The NuGet registry does not accept
> fine-grained tokens. Linux and macOS need `--store-password-in-clear-text`, because NuGet cannot
> encrypt stored credentials there. Never commit a real token. Inside GitHub Actions you need no
> PAT: the workflow's own `GITHUB_TOKEN` works as the password.

### .NET Framework projects

`dotnet new console` offers no `net472` framework, so create the project with its default framework
and retarget it. A .NET Framework project also defaults to C# 7.3, which is too old for the SDK:
its public surface uses async streams and `init` accessors, which need C# 9, and the console
template's implicit usings need C# 10. Set both properties in the project file:

```xml
<TargetFramework>net472</TargetFramework>
<LangVersion>10.0</LangVersion>
```

Nothing else is needed — no extra package and no polyfill; the packages' `net472` dependencies
arrive with them. A project without implicit usings can use `9.0`.
The guides' snippets use newer syntax, including collection expressions: set `LangVersion` to
`12.0` to use them. That is a snippet requirement, not the packages' minimum.

## ➡️ Where to go next

| If you want to… | Read |
|---|---|
| Let the SDK start its own server, or wire the client into a `Host` | [Connection modes](connection-modes.md) |
| Shape a request body, clear a server-side value, or scope one call to a directory | [Requests](requests.md) |
| React to what the server is doing, live | [Streaming](streaming.md) |
| Drive a real terminal | [Terminals](terminals.md) |
| Branch on a failure instead of catching it | [Errors and responses](errors-and-responses.md) |
| Walk a long message or session history | [Pagination](pagination.md) |
| See it in small apps you can run | [Playground](../../playground/README.md) |
