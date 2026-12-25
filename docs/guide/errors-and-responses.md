# 🧱 Errors and responses

Date: 2026-12-23

Every one-shot call of a client family answers with a **response envelope** that carries the same four members no
matter which operation produced it, and every failure is either a typed API error you can branch on
or a transport failure you cannot. A typed plugin RPC call returns its decoded output instead
([Calling a plugin's RPC](requests.md#-calling-a-plugins-rpc)). Nothing is stringly typed, and
nothing is swallowed.

- [🧩 What every response contains](#-what-every-response-contains)
- [💥 Calls throw by default](#-calls-throw-by-default)
- [🤝 Ask for the failure as data instead](#-ask-for-the-failure-as-data-instead)
- [🏷️ The typed error family](#️-the-typed-error-family)
- [🔍 Guarded payload accessors](#-guarded-payload-accessors)
- [🔌 Transport failures are a different plane](#-transport-failures-are-a-different-plane)
- [🚀 When a local-server door fails](#-when-a-local-server-door-fails)

## 🧩 What every response contains

Every response type derives from `OpenCodeResponse`:

| Member | Type | Meaning |
|---|---|---|
| `Status` | `int` | The HTTP status the server answered with. |
| `IsError` | `bool` | Whether this response is a failure. The guard for everything below. |
| `Error` | `IOpenCodeError?` | The typed error payload, when the server sent one the SDK could type. |
| `RawBody` | `string?` | The exact response body, retained on failures — including when typed parsing did not succeed. A response's `ToString()` leaves it out, because a server can echo request data into an error body; read the property when you need it. |

On top of the spine each response adds its own payload members: `SessionResponse.Session`,
`SessionListResponse.Sessions` and `.Cursor`, `ServerInfoResponse.ServerInfo`, and so on.

## 💥 Calls throw by default

Nothing is silent. A declared API failure throws `OpenCodeApiException`, which carries the same
three facts as the spine:

```csharp
try
{
    var session = await client.Sessions.GetSessionClient("ses_missing").GetAsync();

    Console.WriteLine(session.Session.Title);
}
catch (OpenCodeApiException failure)
{
    Console.WriteLine($"HTTP {failure.Status}: {failure.Error?.Tag ?? "<untyped>"}");
    Console.WriteLine(failure.RawBody);
}
```

`OpenCodeApiException.Status`, `.Error`, and `.RawBody` mean exactly what their spine counterparts
mean — including `RawBody`, so an error you could not type is still fully inspectable.
`OpenCodeApiException.Message`'s status sentence includes the server's own message before any 401
hint: a top-level string `message` wins over `data.message`, as opencode's own client chooses it.
The subtype `OpenCodeRpcException` carries the RPC failure's own message instead.
An empty selected string adds nothing. The whole family descends from `OpenCodeException`, so one
`catch` covers everything the SDK throws on purpose:

```text
OpenCodeException
├── OpenCodeApiException          declared API failure (has Status / Error / RawBody)
│   └── OpenCodeRpcException      a typed plugin RPC call's failure (adds ErrorType and the error's data)
├── OpenCodeTransportException    the call never produced a usable response
│   └── OpenCodeStreamFailureException   a stream ended with a declared failure frame
├── OpenCodeEventSubscriberOverflowException   a shared-feed subscription exceeded its queue bound
└── OpenCodeServerException       a local-server door failed, or an explicit server the resolver could not reach, authenticate with, or read
```

Subscriber overflow ends that subscription, unlike physical-attempt failures that the feed retries.
See [subscriber-overflow recovery](streaming.md#-recovering-after-subscriber-overflow).

## 🤝 Ask for the failure as data instead

When a 404 is a normal answer rather than an accident, pass `OpenCodeRequestOptions.NoThrow` and
branch on the envelope:

```csharp
var response = await client.Sessions
    .GetSessionClient("ses_missing")
    .GetAsync(OpenCodeRequestOptions.NoThrow);

if (response.IsError)
{
    Console.WriteLine($"HTTP {response.Status}: {response.Error?.Tag ?? "<untyped>"}");
    return;
}

Console.WriteLine(response.Session.Title);
```

`NoThrow` is a **per-call** decision — the static `OpenCodeRequestOptions.NoThrow` is a ready-made
instance, and `new OpenCodeRequestOptions { ErrorBehavior = ErrorBehavior.NoThrow }` is the same
thing spelled out. There is deliberately no client-level switch: whether a failure is exceptional
depends on the call, not on the client.

Five limits worth internalising:

- **`NoThrow` covers declared API errors only.** It never suppresses a transport failure.
- **Streams and automatic cursor traversals refuse `NoThrow` at the call, before enumeration.**
  They take `requestOptions`, but have no response envelope to carry an error. Other streams and
  automatic traversals throw API errors; the shared event bus reports ordinary attempt failures
  on connection state while retrying. See [streaming](streaming.md#-stream-error-channels) and [pagination](pagination.md).
- **`Plugins.WaitForPluginsAsync` and `LanguageModels.WaitForDefaultAsync` refuse `NoThrow` at the call,**
  because they decide on each plugin-list answer whether to keep waiting.
- **`Sessions.GetTotalCostAsync` refuses `NoThrow` at the call,** because it returns a number, not an envelope.
- **The typed plugin RPC call refuses `NoThrow` at the call,** because it returns the output,
  not an envelope. See [Calling a plugin's RPC](requests.md#-calling-a-plugins-rpc).

`OpenCodeRequestOptions` also carries `Location`, the per-call directory override, which merges over
the client's ambient location member by member — a set member wins, an unset one inherits.
Other streams apply it on every connection attempt and traversals on every page request. The shared
event bus accepts but ignores per-call Location and sends only the ambient client snapshot. The server may
ignore it on a route that resolves location from a session or needs no location.

## 🏷️ The typed error family

`Error` is `IOpenCodeError`, whose only common member is `Tag` — the wire discriminator. Concrete
error types add their own data, so `switch` on the type:

```csharp
switch (response.Error)
{
    case SessionNotFoundError notFound:
        Console.WriteLine($"no session {notFound.SessionId}");
        break;
    case UnauthorizedError unauthorized:
        Console.WriteLine($"credential rejected: {unauthorized.Message}");
        break;
    case WorktreeError worktree:
        Console.WriteLine($"worktree refused: {worktree.Data.Message} (force required: {worktree.Data.ForceRequired == true})");
        break;
    case UnknownOpenCodeError unknown:
        Console.WriteLine($"unknown error {unknown.Tag}: {unknown.Payload.GetRawText()}");
        break;
    case null:
        Console.WriteLine("the failure carried no typed error");
        break;
    default:
        Console.WriteLine(response.Error.Tag);
        break;
}
```

There are 41 declared error types plus `UnknownOpenCodeError` — `SessionNotFoundError`, `MessageNotFoundError`,
`PtyNotFoundError`, `AgentNotFoundError`, `ProviderNotFoundError`, `InvalidRequestError`,
`InvalidCursorError`, `ConflictError`, `ForbiddenError`, `UnauthorizedError`, `SessionBusyError`,
`ServiceUnavailableError`, and friends — each with the members its own failure actually carries
(`SessionNotFoundError.SessionId`, `InvalidRequestError.Field` and `.Kind`,
`ServiceUnavailableError.Service`).

### One discriminator, two payload shapes

Every typed error upstream declares carries its discriminator in a `_tag` property, and `Tag`
reads it. The payload around it comes in two shapes, and the SDK represents both faithfully rather
than flattening them:

- **Flat** — the common one. The error's data sits beside `_tag`: `SessionNotFoundError` has
  `Message` and `SessionId` directly on the type.
- **Nested** — used by the worktree family. The payload sits under `data`, beside a `name`, so
  `WorktreeError` has a `Name` and a `Data` object: `worktree.Data.Message`,
  `worktree.Data.ForceRequired`.

Both implement `IOpenCodeError`, so a `switch` on the type never has to care which shape produced
it. Only the *shape inside* differs, and it differs because the server's does. A body that carries
no `_tag` — a `name` alone, as a worktree failure from a server older than 2.0.23 sends — does not
decode to a typed error: `Error` is null and `RawBody` keeps the body.

### The unknown-error carrier

A server newer than this SDK's pinned snapshot can send an error tag this build has never seen.
That is not a parse failure: it arrives as `UnknownOpenCodeError`, carrying the raw `Tag` and the
untouched body as a `JsonElement`. Your `switch` gets a case it can log, report, or even handle
before the SDK is regenerated — and the `default` arm above catches any typed error you did not
write a case for.

`Error` can also legitimately be `null`: the server answered with a failure status but no body the
SDK could type. `RawBody` then has whatever the server did send, which can be nothing at all.

### A 401 with no credential

An `opencode serve` process **always** runs with a password — the one you set through
`OPENCODE_PASSWORD`, or one it generates and prints as `server password <pw>` — and it rejects an
uncredentialed request before the API layer runs. The CLI's server answers with `401`, the typed
`UnauthorizedError` (`Authentication required`) and a `WWW-Authenticate: Basic realm="Secure Area"`
challenge. The same answer comes back for a missing or a wrong credential, so the body cannot tell
you which mistake you made.

The SDK can. When a call answers 401 *and* the request carried no `Authorization` header,
the exception message appends one extra sentence after the status
sentence, which includes the server's own message when present:

```text
The opencode API returned status 401 ('UnauthorizedError'): Authentication required. The client
sent no credential: the opencode CLI always starts its server with a password, so pass the one
it printed as 'server password <pw>', or the one you set through OPENCODE_PASSWORD, in
OpenCodeClientOptions.Password.
```

If a server answers with no body, the status sentence has no tag or server text, and the hint is still added.

It is scoped as tightly as it reads: 401 only, and only when the request carried no `Authorization` header. A
credential the server *rejected* is a different mistake and keeps only the status sentence,
including the server's own message when present. And it is a
message, not a new member — the `NoThrow` envelope is unchanged, where `Status == 401` on a request
sent without an `Authorization` header is the same signal.

### When a worktree remove is refused

`WorktreesClient.RemoveWorktreeAsync` answering 400 `WorktreeError` means the removal did not
complete. Re-list to see whether the worktree is still recorded, and check the directory for a
partial removal. With the built-in git strategy, `Data.ForceRequired` is the server's force advice:

| `ForceRequired` | What it means | What helps |
|---|---|---|
| `true` | The server recognized a dirty-worktree message from git, or it refused an unforced removal because it could not find the repository: the project checkout is gone, or no git repository is discoverable from the worktree's directory. In the latter case it did not attempt deletion | Check `Data.Message` and inspect the directory. Retry with `Force = true` only once you know the worktree holds nothing you need: a forced removal discards its changes, and when the repository is missing it deletes the whole directory recursively and then drops the inventory row |
| `false` | Git exited unsuccessfully without a recognized dirty-worktree message. The removal may have been partial: git does not roll back, so the worktree's files and its git metadata can already be gone while the directory and the inventory row remain | Inspect the directory, the inventory and `Data.Message` (git's stderr, else its stdout, else `Git failed`), and see below |
| `null` | The server supplied no force advice. The directory may be unavailable (`Worktree directory unavailable`), running git may have failed, or a forced cleanup may have failed | Check `Data.Message` and the directory; if you deleted the directory yourself, refresh the inventory as below |

The `false` arm is the surprising one. Observed on Windows on `@opencode/cli@2.0.15`; the current pin keeps the same `git worktree remove` path:
`Data.Message` is git's `error: failed to delete '<dir>': Permission denied`, and the directory is
left empty. The process that holds it is the server's own. The server can cache a location after
one request addressed to the worktree, for example through a client whose `Location` names it,
and may evict it later if idle eviction is enabled. When the opencode configuration enables a local (stdio)
MCP server without its own `cwd`, that location runs it with the worktree as its working
directory. Removing the worktree does not release its location, and on Windows a process's
working directory cannot be deleted. `Force` deletes the same directory, so it cannot help while
that process holds it. For a managed directory that still exists, an unforced retry returns
`ForceRequired` `true` if the project checkout is gone or the server cannot discover a repository.
Discovery also searches parent directories. If it finds a repository, the server tries
`git worktree remove` again; if that fails, inspect `Data.Message` before retrying.

To prevent it, finish the work that uses the worktree, then evict its location before you remove
the worktree. Eviction is upstream's debug route (`DELETE /api/debug/location`): it removes the
location from the server's cache and signals shutdown. A request still running there can keep its
local MCP process alive after eviction returns, so on Windows wait until no process holds the
directory before you remove the worktree:

```csharp
await client.Debug.EvictLocationAsync(new DebugLocationEvictRequest
{
    Location = new LocationSelector { Directory = worktree },
});

await client.Worktrees.RemoveWorktreeAsync(new WorktreeRemoveRequest
{
    ProjectId = projectId,
    Directory = worktree,
    Force = false,
});
```

Two other ways avoid the holder: give each local MCP server an absolute `cwd` outside all worktrees
in the opencode configuration, so none runs inside one, or stop the server — disposing the `OpenCodeServer`
you started ends every location it holds.

To recover a partial removal, evict the location, re-list the worktrees and inspect the
directory; keep anything you need. If the directory is gone, refresh the inventory, which drops a
row whose directory is gone. If it remains and the server reports a missing repository, retry with
`Force = true` only if the whole directory is disposable: the server deletes it recursively and
drops the row once that succeeds. If the server still finds a repository and the removal fails
again, read `Data.Message` before you retry. You can instead delete a confirmed empty leftover on
the server's file system, then refresh the inventory. This example assumes `worktree` names that
same directory on the client:

```csharp
await client.Debug.EvictLocationAsync(new DebugLocationEvictRequest
{
    Location = new LocationSelector { Directory = worktree },
});
Directory.Delete(worktree, recursive: false);
await client.Worktrees.RefreshWorktreesAsync(new WorktreeRefreshRequest { ProjectId = projectId });
```

The holder is one build's observed behaviour, and the rest is upstream's implementation at the
pin, not a contract. The operation declares 204, 400, 401 and 404 (`ProjectNotFoundError` for an
unknown project). Linux and macOS let a process's working directory be deleted, so the holder's
refusal is not expected there.

## 🔍 Guarded payload accessors

Payload members on a response are guarded. Reading one on an error response throws
`InvalidOperationException` — "The response is an error; check IsError before accessing Sessions."
— rather than handing you a fabricated empty value:

```csharp
var page = await sessions.ListSessionsAsync(requestOptions: OpenCodeRequestOptions.NoThrow);

// Reading Sessions on an error response throws InvalidOperationException; IsError is the guard.
var count = page.IsError ? 0 : page.Sessions.Count;
```

That is the whole contract: **check `IsError` first**. With the default throwing behaviour you
never meet the guard at all, because a failure never reaches your hands as a response. It exists
for `NoThrow`, where it turns "I forgot to check" into an immediate, obvious error instead of a
silent zero-length list.

## 🔌 Transport failures are a different plane

`OpenCodeTransportException` means the call never produced a usable response at all: a connection
that failed, a body that could not be decoded, an undeclared redirect, a JSON payload that did not
match its declared schema, a read that stalled past the internal progress window.

```csharp
try
{
    var info = await client.Server.GetInfoAsync(OpenCodeRequestOptions.NoThrow);

    Console.WriteLine(info.Status);
}
catch (OpenCodeTransportException transport)
{
    Console.WriteLine($"the call never produced a response: {transport.Message}");
}
```

Note the `NoThrow` in that snippet — it is not a contradiction. `NoThrow` turns *declared API
errors* into data; a transport failure was never an API answer, so it still throws. If your code
must not blow up, catch `OpenCodeTransportException` even when you are using `NoThrow` everywhere.

Caller cancellation throws `OperationCanceledException` carrying your token, not an SDK-owned
linked token. This identity guarantee covers one caller token, passed at either enumeration entry
point or the same token at both; two distinct cancellable entry tokens are both observed without
an identity guarantee. SDK timeouts remain transport failures.

Disposing the root client interrupts in-flight HTTP calls and SSE streams with
`ObjectDisposedException`; caller cancellation already observed for that failure takes precedence.
Terminal sessions own their connections separately. See the canonical
[error channels](../architecture/client-runtime.md#error-channels).

## 🚀 When a local-server door fails

The local-server doors — `OpenCodeServer.StartAsync`, `OpenCodeServer.DiscoverAsync`,
`OpenCodeServer.FindIncumbentAsync`, `OpenCodeServer.ResolveAsync`,
`OpenCodeServer.ShutdownPersistentPtyAsync`, `OpenCodeServer.StopAsync`,
`OpenCodeServer.EnsureAsync`, and the `OpenCodeServiceConfiguration` operations — use
`OpenCodeServerException` for their local lifecycle failures.
Discovery uses it for exactly one cause: an XDG variable was unset and no user home directory
resolved either (`USERPROFILE` on Windows, `HOME` elsewhere, and the profile folder all empty),
so the registration roots cannot be located. Every ordinary way a background service can be absent
or unusable — no registration, an undecodable one, a daemon still starting or failed, a probe that
timed out, a version other than the one you expected — is **not** an exception: `DiscoverAsync`
answers null, and blank or contradictory options throw `ArgumentException` before anything is read.
`FindIncumbentAsync` shares discovery's roots cause and refusals, refuses a null URL, and, once a
registration is found, refuses a URL that cannot be a base address (a relative one, or one such as
`mailto:owner@example.com`). An identified, compatible service that satisfies `ExpectedVersion` is
returned even while it is starting or has failed, with that state in `State`; a mismatching version,
a probe timeout, or no service at the URL answers null.
Stop shares the roots cause and adds one of its own: the registered process is still running after
the hard kill — the registration is then left in place, and the message names the pid and the file.
A persistent-terminal handoff sidecar that cannot be removed is not an exception, and neither is a
stop with nothing to stop. Ensure shares the roots cause and adds the ways an election can end
without a service: the command cannot be resolved, a contender or the registered service failed to
start, the registered service speaks an incompatible health protocol at a version the call accepts,
`VersionPolicy.Error` met a service at another version, or the 120-second bound expired. When a
contender dies of an illegal instruction (`SIGILL` on Linux and macOS, exit status `0xC000001D` on
Windows), its message adds opencode's advice that the CPU may be too old, with a troubleshooting
link, before any stderr it printed.
`ShutdownPersistentPtyAsync` shares discovery's roots cause; where discovery answers null it does
nothing and completes, and a failed shutdown request throws `OpenCodeApiException` or
`OpenCodeTransportException`, not `OpenCodeServerException`.

Service-configuration operations share the roots cause. `ReadAsync` and SDK-managed writes
(`GetOrCreatePasswordAsync` and every set and unset) can also refuse a config or legacy donor the
CLI may read but the SDK's strict materializer cannot represent. The message names the file;
inspect repeated members, undecodable strings, malformed UTF-8 and excessive nesting using the
[configuration contract](../architecture/client-runtime.md#connection-modes). A failed config
write, including a legacy repair performed during a read, carries the filesystem error as its
inner exception. A changing operation can also fail while stopping the service: its requested
change is then unmade, though migration or repair from the first read can remain.

`EnableRemoteAsync` applies no administrative refusal before the CLI runs. It can fail because
the command could not be resolved or started, or because the CLI ended unsuccessfully; an exit
failure carries its exit description and bounded stderr tail. That tail is the CLI's own text and
can contain secrets. After CLI success, the shared config read can fail to locate the roots or
write a repair, or yield no route the SDK can read. The missing-route message names the config;
check that `CliCommand`, `Channel`, and `Environment` describe the same config. A readable route
does not prove that those selections agree. Cancellation after CLI success can leave remote access
enabled.

Invalid arguments, including a port outside 1 through 65535, refused CORS items and invalid
options used by the operation, throw an `ArgumentException` subtype before configuration I/O,
stopping, or CLI execution.

The [connection guide](connection-modes.md#️-discovering-the-background-service) covers discovery,
the registered owner's state, stop, the persistent-terminal shutdown, ensure, and
[service configuration](connection-modes.md#-configuring-the-background-service).

`ResolveAsync` also reports an explicit server it could not reach, authenticate with or read as
`OpenCodeServerException`, retaining the original probe exception in `InnerException`. A tagged
unauthorized response names the missing Password option or reports a rejected password; the
five-second total probe bound is a “Could not reach” failure; a protocol-status refusal, malformed body or other API error
is an incompatible V2 health response. Caller cancellation remains `OperationCanceledException`
with the caller's token, never a wrapped server failure. Managed and standalone paths retain their
underlying doors' failure contracts. See [resolving a connection](connection-modes.md#-resolving-a-connection-as-the-cli-does).

The launcher has more to say, because a child process ran:

```csharp
try
{
    await using var server = await OpenCodeServer.StartAsync();

    Console.WriteLine(server.Endpoint);
}
catch (OpenCodeServerException failure)
{
    Console.WriteLine($"the server never came up: {failure.Message}");
}
```

Whenever a child process actually ran, the message carries a bounded tail of its **stderr** — which
is usually the answer. The causes that reach a running child are an exit before readiness (naming
the exit code), a readiness timeout (naming the bound you configured), and a first stdout line that
was not the readiness contract (quoting it).

One exit before readiness is worth knowing by sight. `opencode` is also the command the older npm
package `opencode-ai` installs, and that binary does not accept the `--stdio` flag the launcher
appends: it exits with code 1 at once and prints its own `serve` usage text to stderr, an option
list with no `--stdio` in it. When the stderr tail in the message is that usage text, the `opencode`
on your `PATH` is from `opencode-ai`, which this SDK does not drive — install `@opencode/cli`, or point
`Command` at that install's executable.

The rest are decided before anything is spawned, so they carry no stderr — there is nothing to
report — but they name exactly what went wrong instead.

**The command was not found.** `Command[0]` was a bare name and no `PATH` directory held it. The
message says how many directories were searched and, on Windows, which extensions were appended:

```text
The server command 'opencode' was not found on PATH: 37 directories searched with the
extensions .COM, .EXE, .BAT, .CMD. Pass the executable's full path in
OpenCodeServerOptions.Command, or install the CLI package @opencode/cli.
```

Those two suggestions are the two real fixes: install the pinned CLI (`npm install -g @opencode/cli@2.6.7`), or
stop depending on the search and name the file — `Command = ["/opt/opencode/bin/opencode", "serve"]`.
The [resolution rules](connection-modes.md#how-the-command-is-resolved) say exactly what was tried.

**An argument was refused.** The command resolved to a Windows `.cmd`/`.bat` shim, which runs
through `cmd.exe`, and one of your leading arguments contained a character `cmd.exe` would re-parse:

```text
The server command resolved to the batch shim 'C:\Users\you\AppData\Roaming\npm\opencode.cmd',
which runs through cmd.exe, and cmd.exe re-parses its command line — so the argument
'serve&whoami' is refused rather than escaped: it contains one of & | < > ^ % ! " or a line
break. Remove the character, or point OpenCodeServerOptions.Command at the real executable
instead of the shim.
```

Refusing beats escaping here (see [BatBadBut / CVE-2024-24576](https://nvd.nist.gov/vuln/detail/CVE-2024-24576)),
so the SDK will not try to quote its way out. Nothing was started when you see this.

**A spawn failure.** The path existed as far as resolution could tell and the operating system
still refused to run it — a wrong architecture, a missing execute bit, a deleted file. The message
names the command you wrote and, when they differ, the path it resolved to.
