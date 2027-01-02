# 🧪 Experimental APIs

Date: 2026-12-23

Upstream serves some of its API under `/api/experimental/`, and some stable answers have an experimental
part. The SDK exposes both and marks them with .NET's `[Experimental]` attribute, so the compiler tells
you before you depend on them.

Upstream may change or remove an experimental family in any release, and the SDK follows it: from
`1.0.0`, an experimental family may change in any release that moves the protocol pin.

**What "experimental" means here.** The marker says that upstream may change or remove an API in any
release. It is not a statement about quality. Three things carry it:

- **Operations** that upstream serves under `/api/experimental/`.
- **Members under upstream's key `experimental`,** such as `ModelInfo.Experimental` with the speeds and
  promotions of a model, or `ConfigInfo.Experimental`.
- **Events** whose name starts with `experimental.`, such as `ExperimentalJobUpdated`, and events of a family
  that upstream serves under `/api/experimental/` only: artifacts, session assets and persistent terminals. An
  event that opencode stores in the session's log stays unmarked.

A type carries the marker when only such things reach it. When upstream takes one of them out of the
experiment, the SDK release that moves the pin to that upstream release drops the marker.

## Opting in

The first use of an experimental member is a compile **error** that names its diagnostic id:

```text
error OPENCODE001: 'OpenCode.Sdk.ExperimentalClient' is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
```

Suppress the id where you accept it, around the call:

```csharp
#pragma warning disable OPENCODE001 // the experimental wait; upstream may change it
await client.Experimental.WaitForSessionAsync(sessionId, cancellationToken: deadline.Token);
#pragma warning restore OPENCODE001
```

or for the whole project:

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);OPENCODE001</NoWarn>
</PropertyGroup>
```

The diagnostic comes from the compiler, not the target framework: every target the packages ship,
`net472` included, reports it under the C# compiler of the .NET 8 SDK (Visual Studio 17.8) or
later. Older compilers ignore the attribute.

## OPENCODE001

The operations of the `ExperimentalClient` (`client.Experimental`), and the types that only those
operations reach: session stats, import and export, skills, the session wait, the durable session
event stream, session assets, the raw session context and its usage, instruction entries, text,
image, video, speech and decision generation, transcription, automations, background jobs,
machines, machine workers and machine files, push notifications, spaces, feature flags, usage
limits, side threads of a session, media and media references, blobs, artifacts, well-known
integrations, adding, removing, connecting and disconnecting MCP servers, MCP apps, client-hosted
MCP connections and connect tokens, voice models and sessions, file write and file watching, the
v1 migration status, and the config update. It also covers the member `Experimental` of
`ConfigInfo`, `ModelInfo`, `ProviderInfo`, `IntegrationInfo` and `ConnectionCredentialInfo`, and the
events of jobs, spaces, push notifications, artifacts and session assets and `ExperimentalMcpEvent`, also as
values of `EventType`. A model that a stable operation also reaches carries no marker. The client-hosted MCP and browser tunnel types, extension methods and the schema helper carry
the same id, and so does the whole `OpenCodeDotNet.Sdk.Machines` package. The
[streaming guide](streaming.md#-a-single-sessions-log) covers the durable session event stream.

### Media references

Set `MediaReferences = true` when constructing the client to request `media:<hash>` references on
`ListMessagesAsync` (and every `EnumerateMessagesAsync` page), `GetMessageAsync` and `ListInboxAsync`.
The session location's `experimental.media_blob` setting decides whether stored media stays a ref:
such a user file reads as a `PromptAttachment` whose `Kind` is `PromptMediaFileAttachment`, and
`HashFromUri` returns its `Uri`'s 64 lowercase-hex hash, or null for any other value; `GetMediaAsync`
fetches the bytes. For self-contained exports, `InlineMedia = true` omits the automatic capability header:
stored media then comes back inline unless you send that header yourself.

```csharp
#pragma warning disable OPENCODE001 // Accept the experimental media capability.
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

using var client = new OpenCodeClient(new OpenCodeClientOptions
{
    Endpoint = new Uri("http://localhost:4096"),
    MediaReferences = true,
});
var session = client.Sessions.GetSessionClient("ses_example");
var message = await session.GetMessageAsync("msg_example");
if (message.Message is SessionMessageUser { Files: { } files })
{
    foreach (var file in files)
    {
        if (file.Kind == PromptAttachmentKind.PromptMediaFileAttachment
            && MediaReference.HashFromUri(file.PromptMediaFileAttachment.Uri) is { } hash)
        {
            var blob = await client.Experimental.GetMediaAsync(hash);
            Console.WriteLine($"Referenced attachment: {blob.Content.Length} bytes");
        }
    }
}
var export = await session.GetMessageAsync("msg_example",
    requestOptions: new OpenCodeRequestOptions { InlineMedia = true });
#pragma warning restore OPENCODE001
```

### Client-hosted MCP

Your application opens a WebSocket and serves tools over it: your application is the MCP server,
and opencode is the MCP client. This is separate from configuring an MCP server through
`client.McpServers`. First declare the arguments and their source-generated JSON context:

```csharp
using System.Text.Json.Serialization;

public sealed record LookupArguments
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}

[JsonSerializable(typeof(LookupArguments))]
internal sealed partial class LookupJsonContext : JsonSerializerContext
{
}
```

Then define a tool and keep the connection alive for as long as the application serves it:

```csharp
using System.Text.Json;
using OpenCode.Sdk;

#pragma warning disable OPENCODE001 // accept the experimental client-hosted MCP contract
var lookup = new ClientMcpTool
{
    Name = "lookup",
    Description = "Look up an item by id",
    InputSchema = ClientMcpSchema.FromType(LookupJsonContext.Default.LookupArguments),
    Handler = (args, ctx) =>
    {
        var input = args.Deserialize(LookupJsonContext.Default.LookupArguments)!;
        return Task.FromResult(new ClientMcpToolResult
        {
            Content = [ClientMcpContent.FromText($"Item {input.Id}, session {ctx.SessionId}")]
        });
    }
};

await using var connection = client.Experimental.ConnectClientMcp(new ClientMcpOptions
{
    Name = "catalog",
    Tools = [lookup]
});
await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
#pragma warning restore OPENCODE001
```

`ConnectClientMcp` returns immediately, not after upgrade or tool registration. There is no public
ready task or connection-state API.

**A prompt that you send right after it can run without your tools, and nothing reports that.** The
server connects, asks for the tools and takes them over a little later, and sends no event for it. On one
machine it took 45 to 490 ms. When the first prompt needs a tool, wait until a session lists it:

```csharp
#pragma warning disable OPENCODE001 // accept the experimental context usage
// This session may use nothing but the tools of "catalog", so it lists them by name.
var probe = (await client.Sessions.CreateSessionAsync(new SessionCreateRequest
{
    Title = "Waiting for tools",
    Location = new LocationPublicRef { Directory = worktree },
    Permissions = new[]
    {
        new PermissionRule { Action = "*", Resource = "*", Effect = PermissionEffect.Deny },
        new PermissionRule { Action = "catalog_*", Resource = "*", Effect = PermissionEffect.Allow },
    },
}, cancellationToken: cancellationToken)).Session.Id;
using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
limit.CancelAfter(TimeSpan.FromSeconds(10));
try
{
    while (!(await client.Experimental.GetSessionContextUsageAsync(probe, cancellationToken: limit.Token))
        .SessionContextUsage.Prompt.Tools.Any(tool => tool.Label == "catalog_lookup"))
    {
        await Task.Delay(TimeSpan.FromMilliseconds(250), limit.Token);
    }
}
finally
{
    await client.Sessions.GetSessionClient(probe).RemoveAsync(cancellationToken: CancellationToken.None);
}
#pragma warning restore OPENCODE001
```

If the limit passes, the connection has failed: the server may be unreachable, or it refused the name.
Do not look for the tool in your own session. In Code Mode, which is the default, the model gets one tool
`execute` for all of yours, and their names are not in that list.

The server refuses a client name with characters other than
letters, digits, `_` and `-`, and replaces those characters in a tool name with `_`; the SDK adds no
name validator. A tool is exposed as `<client name>_<tool name>`. Tools retain
declaration order, and the first duplicate name answers a call.

`ClientMcpSchema.FromType` exports an independently owned object-root schema from object or
dictionary metadata, retaining nested nullability; it rejects other roots. It needs no new
dependency or reflection fallback. A manual `InputSchema` is also accepted: the responder starts
with `type: "object"` and then merges your fields, so a supplied `type` overrides that default.
Neither path validates handler arguments. Missing or null arguments become `{}`; other JSON values
arrive unchanged. `ctx.SessionId` is set only when the caller supplied string session metadata.

Return ordered content parts through `ClientMcpToolResult.Content`. `ClientMcpContent.FromText`
creates text; `ClientMcpContent.FromImage(base64Data, mimeType)` passes an image's base64 data and MIME
type without decoding or uploading it. Set `IsError = true` for a tool failure. A handler exception
becomes a text result containing its message with `IsError = true`.

Handlers may overlap. Disconnecting or disposing the connection neither cancels nor waits for them;
your application owns their lifetime and cancellation. The SDK observes their eventual completion,
but never sends a late reply through a replacement socket or replays an executed call. Do not mutate
the supplied collections while connected; manual schemas are cloned at connection admission.
`await using` stops retries and closes only this socket with code 1000, awaiting SDK-owned I/O cleanup,
not application work. The root client does not dispose the connection for you.

Peer closes and ordinary transport failures reconnect after 500 ms, doubling to a 10-second cap.
Only `notifications/initialized` resets that delay, not opening the socket or answering `initialize`.
Initial socket-factory or setup errors throw synchronously. A later retry-factory error is rethrown
from its timer callback, stops retrying and can terminate the process if uncaught.

Without `Url`, the connection uses the root endpoint and merges `Location` over the root's directory.
An explicit `Url` is a base URL: its path and query are retained, and the SDK appends
`api/experimental/client-mcp`, sets `name`, and replaces `location[directory]` only when
`Location.Directory` is supplied. It maps `http`/`ws` to `ws` and `https`/`wss` to `wss`.
Handshake `Headers` override the root Authorization default. A `WebSocketFactory` must return a
fresh, unconnected socket on each attempt; the SDK owns each returned socket. It is also the place for a
[certificate check](connection-modes.md#-supplying-a-handler) on .NET 9 and earlier.

**Credential destination:** an explicit `Url` receives the root credential unless
an `Authorization` entry in `Headers` overrides it. Select only a destination you intend to trust
with that credential. Client-wide and per-request HTTP header sets do not become handshake headers.

### Browser handoff

Ordinary .NET connections use Authorization headers and need no ticket. For a browser, mint a
short-lived ticket through `client.Experimental.CreateClientMcpConnectTokenAsync`. Supply the
client name and location explicitly; `endpoint` below is the root client's base endpoint:

```csharp
using OpenCode.Sdk;

#pragma warning disable OPENCODE001 // accept the experimental browser connect-token contract
var name = "catalog";
var location = new LocationSelector { Directory = worktree };
var minted = await client.Experimental.CreateClientMcpConnectTokenAsync(
    new ExperimentalMcpClientTokenRequest { Name = name, Location = location },
    cancellationToken: cancellationToken);
var expiresIn = TimeSpan.FromSeconds(minted.ConnectToken.ExpiresIn);
var attachUrl = new UriBuilder(endpoint)
{
    Query = "ticket=" + Uri.EscapeDataString(minted.ConnectToken.Ticket)
}.Uri;
#pragma warning restore OPENCODE001
```

`minted.ConnectToken.Ticket` is the credential, `ExpiresIn` is its lifetime in seconds (60 by
default), and `minted.Location` is the resolved location. Keep the ticket out of logs. Printing
`minted` or `minted.ConnectToken` (their `ToString()`) shows `Ticket = [REDACTED]`; only the display
changes, and `minted.ConnectToken.Ticket` still holds the credential. Use
`attachUrl` as `ClientMcpOptions.Url` with the same `Name`, `Location` and your tools. For a browser's
native WebSocket, append `api/experimental/client-mcp` beneath that base path, map to `ws`/`wss`,
and include `name`, `location[directory]` and `ticket` in the final upgrade query.

The ticket is single-use and scoped to the name and resolved directory/workspace on the server that
minted it. Token creation always uses the root HTTP endpoint and credentials; it does not follow
the attachment `Url`. A ticket minted on server A does not authorize an attachment to server B.
The token door supplies its required request-header sentinel internally; there is no public header
argument. Attach and reconnect never mint or refresh tickets automatically: a consumed or expired
ticket cannot authorize a later retry. The explicit-`Url` credential warning above still applies
to a .NET attachment using a ticket.

### Browser tunnel

**Newer than version 2.2.2:** with that version, use a [nightly build](getting-started.md#nightly-builds-github-packages).

An application that shows a browser can attach it to a session, and the agent of that session can then use
it. When the opencode server runs on another machine, that browser cannot reach a page on the server's
`localhost`. The tunnel closes this gap: the server makes the network connection on its side, and your
application gets it as a `Stream`.

A released server has the fast form of the tunnel, one WebSocket for everything, switched off. The SDK then
makes one RPC call for each step instead, which is slower. Switch the fast form on in the server's own configuration:

```json
{ "experimental": { "browser_stream_tunnel": true } }
```

Your application attaches its browser with a plugin RPC call, and keeps that call running. The server's
`control` event says when the browser is attached:

```csharp
using System.Text.Json.Serialization;
using OpenCode.Sdk;

public sealed record AttachBrowser(
    [property: JsonPropertyName("sessionID")] string SessionId,
    [property: JsonPropertyName("connectionID")] string ConnectionId,
    [property: JsonPropertyName("version")] int Version);

public sealed record BrowserControl(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("connectionID")] string ConnectionId);

[JsonSerializable(typeof(AttachBrowser))]
[JsonSerializable(typeof(BrowserControl))]
[JsonSerializable(typeof(string))]
internal sealed partial class BrowserJsonContext : JsonSerializerContext
{
}

public static class BrowserPlugin
{
    private static readonly RpcDefinition Definition = new("experimental.browser");

    public static RpcMethod<AttachBrowser, string> Attach { get; } = Definition.Method(
        "attach", BrowserJsonContext.Default.AttachBrowser, BrowserJsonContext.Default.String);

    public static RpcEventDefinition<BrowserControl> Control { get; } = Definition.Event(
        "control", BrowserJsonContext.Default.BrowserControl);
}
```

Subscribe to `BrowserPlugin.Control`, call `BrowserPlugin.Attach` with version `4` and a connection ID of
your own, and wait for the event with `Type` `attached` and that ID. Then open the tunnel. `CreateHandler`
gives you an `HttpClient` that works through it:

```csharp
using System.Net.Http;
using OpenCode.Sdk;

#pragma warning disable OPENCODE001 // accept the experimental browser tunnel
using var client = new OpenCodeClient(new OpenCodeClientOptions { Endpoint = new Uri("http://devbox:4096") });
await using var tunnel = await client.Experimental.ConnectBrowserTunnelAsync(new BrowserTunnelOptions
{
    SessionId = "ses_example",
    ConnectionId = "my-browser",
});
using var http = new HttpClient(tunnel.CreateHandler());
Console.WriteLine(await http.GetStringAsync("http://localhost:3000/"));
#pragma warning restore OPENCODE001
```

- **Disposing the tunnel also detaches the browser from its session,** unless a newer tunnel of the same
  browser took its place.
- **Without the fast form** three things differ. Disposing the tunnel closes its streams but leaves the browser
  attached. `tunnel.Completion` does not notice that another browser took over or the session was deleted, but your
  next call and a read that already waits fail.
  And canceling a write while it runs breaks its stream.
- `tunnel.Completion` fails with the reason when the tunnel ends by itself, for example when another browser
  takes over the session. It ends well after `DisposeAsync`.
- Opening makes one attempt, and the server has 15 seconds for the ticket and 15 for the upgrade. After a failure, attach the browser again and open a new tunnel.
- `BrowserTunnelOptions.WebSocketFactory` supplies the socket of the fast form, for example for a
  [certificate check](connection-modes.md#-supplying-a-handler). Without the fast form there is no socket: the tunnel
  runs over ordinary calls and uses your `HttpHandler`.
- A stream is asynchronous only, and disposing it early drops the connection. Call `CompleteWritesAsync`
  first when everything you wrote has to arrive.
- `localhost` works without further permission, except for protected ports such as the opencode server's own. By default
  the server refuses addresses in private networks. Your application can allow one for its attached browser
  with the plugin's `tunnel.grant`.
- For anything other than HTTP, `OpenStreamAsync` gives you the connection itself.
- `CreateHandler` follows redirects through the tunnel too, never uses a proxy, and keeps cookies to itself. On .NET 5
  and later you can set up a `SocketsHttpHandler` of your own with `OpenStreamAsync` as its `ConnectCallback`.
- **On .NET 10 and later the handler opens no port.** On .NET Framework, and on .NET 9 and earlier, it opens one on
  `127.0.0.1` for each host and port that you ask for. **While it is open, every program and every user of that machine can
  reach that one host and port through it.** It closes when the handler is disposed, so dispose the `HttpClient` or the
  handler when you are done. Disposing only the tunnel leaves the port open, but it leads nowhere then.

### An application as a machine

An application can join an opencode server as a *machine* and lend its files to every session there. The agent then
reads `archive:/2026/report.md` as it reads any other file, and the content comes from your application: from a
folder, a database, or any other store. The connection goes out from your application, is encrypted, and needs no server
password.

This is in a package of its own, `OpenCodeDotNet.Sdk.Machines`, because it brings a cryptography library.
**The package is not published yet.** Until then this section describes what is on `master`.

The server needs `"experimental": { "machines": true }` in its own configuration. It is off by default.

Whoever manages the server adds the machine and passes on the join string. It works once, for five minutes:

```csharp
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

#pragma warning disable OPENCODE001 // accept the experimental machine contract
var added = await client.Experimental.AddMachineAsync(new ExperimentalMachineAddRequest
{
    Name = "archive",
    Reach = [new MachineReach { Url = "http://127.0.0.1:4096" }]
});
var joinString = added.MachineAdd.Join;
#pragma warning restore OPENCODE001
```

The application needs only that string. `Pairing` is what connects it the next time:

```csharp
using Microsoft.Extensions.FileProviders;
using OpenCode.Sdk.Machines;

static async Task ServeAsync(string joinString, IFileProvider provider, Func<string, Task> saveSecretAsync, CancellationToken cancellationToken)
{
#pragma warning disable OPENCODE001 // accept the experimental machine contract
    await using var machine = await OpenCodeMachine.JoinAsync(
        joinString, new MachineOptions { Files = MachineFiles.From(provider) }, cancellationToken);
    await saveSecretAsync(machine.Pairing.Secret);
    await machine.Completion;
#pragma warning restore OPENCODE001
}
```

Later starts use `OpenCodeMachine.ConnectAsync(new MachinePairing(secret), options)`. **The join string and the pairing
are secrets:** whoever has one can connect in the machine's place. When `JoinAsync` fails, the join string can be
spent already. When it is refused again, ask for a new one, made with `Replace = true`. `Completion` fails when the
connection ends without you. The SDK does not connect again by itself, and the server never says why it closed, also not
for a machine that was removed.

`MachineFiles.From` takes any `IFileProvider`, such as `PhysicalFileProvider`, and only reads. For another store, or to
let the agent change files, derive from `MachineFiles`. Three methods read, and five more change something. Each of those
five refuses until you override it:

```csharp
using OpenCode.Sdk.Machines;

#pragma warning disable OPENCODE001 // accept the experimental machine contract
sealed class FolderFiles(string root) : MachineFiles
{
    private readonly string _root = Path.GetFullPath(root + Path.DirectorySeparatorChar);

    public override ValueTask<MachineFileInfo?> GetInfoAsync(string path, CancellationToken cancellationToken)
    {
        var file = new FileInfo(Resolve(path));
        return new(file.Exists ? new MachineFileInfo { Size = file.Length, LastModified = file.LastWriteTimeUtc }
            : Directory.Exists(file.FullName) ? new MachineFileInfo { IsDirectory = true } : null);
    }

    public override async IAsyncEnumerable<MachineFileItem> ListAsync(string path, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (var entry in new DirectoryInfo(Resolve(path)).EnumerateFileSystemInfos())
        {
            yield return new MachineFileItem { Name = entry.Name, IsDirectory = entry is DirectoryInfo };
        }
    }

    public override ValueTask<Stream> OpenReadAsync(string path, long offset, CancellationToken cancellationToken)
    {
        var stream = File.OpenRead(Resolve(path));
        stream.Position = offset;
        return new(stream);
    }

    public override async ValueTask WriteAsync(string path, Stream content, CancellationToken cancellationToken)
    {
        var target = Resolve(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await using var file = File.Create(target);
        await content.CopyToAsync(file, cancellationToken);
    }

    // The path comes from the server as it is. ".." must not lead out of the folder.
    private string Resolve(string path)
    {
        var full = Path.GetFullPath(Path.Combine(_root, path.TrimStart('/', '\\')));
        return full.StartsWith(_root, StringComparison.Ordinal) || full + Path.DirectorySeparatorChar == _root
            ? full
            : throw new UnauthorizedAccessException("The path is outside the folder.");
    }
}
#pragma warning restore OPENCODE001
```

- **Your class decides what a path may touch.** opencode asks its user for permission, but it sends your application no
  limits, and it passes paths on as they are, `..` included.
- **What the check above covers:** `..`, drive letters, and a folder whose name only starts the same, such as `/data` and
  `/database`. An absolute path counts as one below the folder. **What it does not cover:** a symbolic link, a junction, a
  hard link or a mount inside the folder can lead out of it, for reading and for writing. On Windows, `NUL`, `CON` and
  `COM1`, also with an extension, are devices and not files, and `note.txt:hidden` is a hidden part of `note.txt`. If other people can put files or
  links into the folder, check these too. Give the class one folder of its own, never a drive or `/`.
- **The class above allows only writing.** Appending, deleting, moving and creating folders stay refused.
- **To refuse one path, throw.** `FileNotFoundException` and `DirectoryNotFoundException` mean that the path does not
  exist; every other exception means that the call failed, and its message goes to the server. Messages of .NET itself
  often name the full path on your disk. The agent sees that the call failed, but often not your reason.
- **`DeleteAsync` gets folders too, and deletes everything in them.** `MoveAsync` replaces a file that is already at the
  destination; when the destination is a folder, the source goes into it.
- **Calls overlap.** The agent can read several files at once.
- **Do not wait for the machine's `DisposeAsync` in one of these methods.** It would wait for its own end, for ever.
- **opencode also asks for files that nobody named:** with each read it looks for `AGENTS.md` and `CLAUDE.md` in the
  folders above.
- The machine runs no commands. The shell tool gets the answer that this machine only lends files.

**When the connection breaks,** a change that has started goes on until it is done, and `Completion` waits for it. Only
`DisposeAsync` interrupts it. What your store can look like afterwards:

| The connection broke | Your store |
|---|---|
| before a write had arrived completely | Unchanged. Your method was not called |
| after it had arrived, before the answer was out | What your method left, usually the change. The agent saw an error either way |
| during the copy of a large file to the machine | The target is unchanged. A file `.opencode-copy-….tmp` beside it can stay |
| while opencode stored a generated video | Half a video: opencode writes it in pieces to its final place |

`DisposeAsync` during a change leaves what your method leaves when it is canceled. The class above would leave half a file,
because it writes to the final place directly.

A large copy to your application needs `WriteAsync`, `AppendAsync`, `MoveAsync` and `DeleteAsync` together; a copy from it
only reads. `WriteAsync` alone is enough for what the agent writes itself. **The agent's tools that copy and move a file
do not work between your application and another machine:** at the pin (`v2.7.0`), opencode connects the two machines
directly for that. This package refuses such a connection, and the agent gets an error.

### Machine files

`CreateMachineFileTicketAsync` returns, on success, `response.MachineFileTicket.Url`: a
server-relative read URL for one exact path. When the server has a password, that URL carries a
ticket in its query string. The same ticket, sent as `ExperimentalMachineFileReadRequest.Ticket`,
authorizes `ReadMachineFileAsync` for that path without the usual credentials. Exclude the ticket
from HTTP logs and traces. Printing the response or `response.MachineFileTicket` (their
`ToString()`) shows `Url = [REDACTED]` and keeps `Expires` visible; only the display changes, and
`response.MachineFileTicket.Url` retains the original URL, which contains a ticket only when the
server requires one. Printing `ExperimentalMachineFileReadRequest` shows `Ticket = [REDACTED]` when
a ticket is present and leaves the slot empty otherwise.

## OPENCODE002

The persistent-PTY family (`client.PersistentPtys`): the collection and handle clients, the
WebSocket connect door with its session, options and frames, and the types only it uses.
`OpenCodeServer.ShutdownPersistentPtyAsync`, which discovers the background service and shuts its
persistent terminals down, carries the same id, and so do the events `PersistentPtyAdded`,
`PersistentPtyUpdated` and `PersistentPtyRemoved`. The
[terminals guide](terminals.md#-persistent-ptys) covers how it works.
