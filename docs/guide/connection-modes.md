# 🔌 Connection modes

Date: 2026-12-27

There are three ways to get a client bound to a running opencode server: **let the SDK start one**,
**point it at one you already have**, or **discover the background service the opencode CLI runs
for every client on the machine**. Dependency injection is not a fourth way in — it is how you
register any of them with a container.

- [🧭 Resolving a connection as the CLI does](#-resolving-a-connection-as-the-cli-does)
- [🚀 The SDK starts the server](#-the-sdk-starts-the-server)
- [🔗 A server you already run](#-a-server-you-already-run)
- [🛰️ Discovering the background service](#️-discovering-the-background-service)
  - [🚦 Asking the registered owner's state](#-asking-the-registered-owners-state)
  - [🛑 Stopping the background service](#-stopping-the-background-service)
  - [🧹 Shutting down the service's persistent terminals](#-shutting-down-the-services-persistent-terminals)
  - [🟢 Ensuring the background service](#-ensuring-the-background-service)
  - [🔧 Configuring the background service](#-configuring-the-background-service)
- [🔌 Supplying a handler](#-supplying-a-handler)
- [🧩 Registering with dependency injection](#-registering-with-dependency-injection)

## 🧭 Resolving a connection as the CLI does

Use one door when you want the CLI's connection selection rather than a specific lifecycle door:

```csharp
await using var connection = await OpenCodeServer.ResolveAsync();
using var client = connection.CreateClient();
var info = await client.Server.GetInfoAsync();
Console.WriteLine($"{connection.Mode}: opencode {info.ServerInfo.Version}");
```

| In precedence order | Result |
|---|---|
| `Endpoint` is set | Probe the explicit server; ignore `Service`, `Launch` and `Autostart`, including their validation |
| `Standalone = true` | Start privately with `Launch`, without reading service config |
| The selected channel config has `disabled: true` | Start privately with `Launch` |
| `Autostart = false` | Discover any ready compatible version; start privately on a miss |
| Otherwise | Ensure the selected managed service with `Service` options |

`Endpoint` with `Standalone`, and a non-null `Password` without `Endpoint`, are refused with
`ArgumentException`. Managed options are validated before managed I/O; `Replace` and `Error` still
need your `ExpectedVersion`. The SDK's pinned release is never a managed default.
Direct registration-file selection has no config file and cannot be disabled.

The connection's `Mode` makes disposal explicit: **Standalone** owns its `Server` and ends it on
disposal; **Service** carries a shared handle whose disposal does not stop it; **Explicit** has
no `Server` handle and nothing to release. `CreateClient` returns a caller-owned client in every
mode. Its configuration delegate can set behavior, not Endpoint, Username or Password.

`ServerVersion` describes the resolve: the probe's version in Explicit mode, the registration's
version in Service mode (possibly null), and null in Standalone mode, unless you set
`OnServerVersionMismatch`. In explicit and standalone mode, that callback receives Endpoint,
ServerVersion and ClientVersion (the pinned release) when the two versions differ. Comparison is
ordinal; the synchronous callback fires once, resolution continues after it, and a null callback is
silent. A callback exception propagates.

With the callback set, a private server is asked for its version after it started. A null
`ServerVersion` then means that the server is too old to report its version (before opencode 2.0.6).
Any other failure of that question ends the server and fails the resolve.
`OpenCodeServer.StartAsync` has no such callback: ask with `client.Server.GetInfoAsync()` there.

Only Service mode has `ServiceOperations`. `ReconnectAsync` ensures with Ignore and no OnStart;
`RestartAsync` first stops with best-effort persistent-terminal handoff, then reconnects. Both reuse
the paths, copied command/environment and saved overlay captured at resolve, including an absent
overlay. Neither re-locates, migrates or re-reads config. They return new non-owning handles without
changing the connection's Endpoint, Server or ServerVersion.

Explicit probes have a five-second **total** deadline. A tagged authentication refusal reports a
missing Password option or a rejected password; transport and deadline failures say “Could not
reach”; protocol-status refusals, malformed bodies and other API errors say “did not provide a compatible V2 health response”.
These are `OpenCodeServerException` with the original `InnerException`. Your cancellation is an
unwrapped `OperationCanceledException`. Standalone and managed failures retain their doors'
[failure contracts](errors-and-responses.md#-when-a-local-server-door-fails).

### Re-resolving beside an active event subscription

The application owns re-resolution; it is one of the facilities deliberately omitted from the
shared-feed contract ([ADR-0041](../adr/0041-one-shared-event-feed-per-client.md)). A
`WatchConnectionAsync` watcher opens no source and keeps none alive: hold an active
`SubscribeAsync` enumeration beside it. States coalesce, so react to the latest **yielded**
`Reconnecting` state, not an assumed log of every transition. Reconnect, cancel and dispose the old
subscription and watcher, dispose the old client, then create a new client from the returned handle
and attach **both** enumerations again. This example takes the application's cancellation token:

```csharp
static async Task RunManagedEventsAsync(CancellationToken cancellationToken)
{
    await using var connection = await OpenCodeServer.ResolveAsync(cancellationToken: cancellationToken);
    var operations = connection.ServiceOperations
        ?? throw new InvalidOperationException("This recipe requires a managed service connection.");
    var client = connection.CreateClient();
    try
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            OpenCodeServer? replacement = null;
            using (var cycle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                await using var events = client.Events.SubscribeAsync(cancellationToken: cycle.Token)
                    .GetAsyncEnumerator();
                await using var states = client.Events.WatchConnectionAsync(cycle.Token).GetAsyncEnumerator();
                var eventMove = events.MoveNextAsync().AsTask(); // Starts and keeps an active source.
                var stateMove = states.MoveNextAsync().AsTask();
                try
                {
                    while (true)
                    {
                        var completed = await Task.WhenAny(stateMove, eventMove);
                        if (completed == stateMove)
                        {
                            if (!await stateMove)
                                break;
                            if (states.Current.Status == EventConnectionStatus.Reconnecting)
                            {
                                replacement = await operations.ReconnectAsync(cancellationToken);
                                break;
                            }
                            stateMove = states.MoveNextAsync().AsTask();
                        }
                        else
                        {
                            if (!await eventMove)
                                break;
                            Console.WriteLine(events.Current.Type);
                            eventMove = events.MoveNextAsync().AsTask();
                        }
                    }
                }
                finally
                {
                    cycle.Cancel();
                    try
                    {
                        await Task.WhenAll(eventMove, stateMove);
                    }
                    catch (OperationCanceledException) when (cycle.IsCancellationRequested)
                    {
                        // Observe the cancelled pending moves before disposing their enumerators.
                    }
                }
            }
            client.Dispose();
            if (replacement is null)
                return;
            await using (replacement)
                client = replacement.CreateClient();
        }
    }
    finally
    {
        client.Dispose();
    }
}
```

Replacing the client also replaces its source and connection-state watch. It is not a history
replay or a transactional resync: reconcile any event gap in your application's projections.

## 🚀 The SDK starts the server

`OpenCodeServer.StartAsync()` launches a private `opencode serve` child, waits for it to report
readiness, mints its credential, and hands you an owner object. No ambient process, no endpoint to
configure, no port to pick.

```csharp
await using var server = await OpenCodeServer.StartAsync();
using var client = server.CreateClient();

Console.WriteLine($"started {server.Endpoint} (pid {server.ProcessId})");

var info = await client.Server.GetInfoAsync();

Console.WriteLine($"opencode {info.ServerInfo.Version} (pid {info.ServerInfo.Pid})");
```

The signature is
`OpenCodeServer.StartAsync(OpenCodeServerOptions? options = null, CancellationToken cancellationToken = default)`.

**Every start is a fresh private server on port zero.** It never discovers, attaches to, or shuts
down a server somebody else is running, so coexisting with your own dev server is safe by
construction. The returned `OpenCodeServer` is the only owner of that child, and it tells you what
it started:

| Member | Meaning |
|---|---|
| `Endpoint` | The `http://127.0.0.1:{port}` address the child actually bound |
| `Password` / `Username` | The generated lease credential this server accepts |
| `ProcessId` | The PID of the child it owns — the `cmd.exe` host when the command resolved to a Windows batch shim, see [below](#how-the-command-is-resolved) |
| `Exited` | A task that completes with an `OpenCodeServerExit` once the server has ended, on its own or through disposal |

`Exited` lets you notice a server that dies under you. It is a task, not an event, and it never
faults: a signal that ends the server is a value, not an exception. `Kind` says which members are
set. `ExitCode` is the code; on Windows it is the full 32-bit code, as `Process.ExitCode` gives it.
`Signal` is the signal's name, such as `SIGKILL`, and `SignalNumber` is its number on the host.
`Unknown` means the exit status could not be read, for example because something other than the
launcher reaped the server.

```csharp
var exit = await server.Exited;
if (exit.Kind == OpenCodeServerExitKind.Signaled)
{
    Console.WriteLine($"opencode was ended by {exit.Signal ?? "signal " + exit.SignalNumber}");
}
```

The server handles `SIGTERM` and `SIGINT` itself and normally exits: with code **143** on `SIGTERM`
and **130** on `SIGINT` (a failed finalizer changes the code). Disposal on Linux and macOS sends
`SIGTERM`, so it reports `Exited` with code 143, not `Signaled`, on a normal shutdown. `Signaled`
appears only for a signal the server does not handle, such as the `SIGKILL` disposal sends when
the server outlives `GracefulShutdownTimeout`. On Windows, disposal reports `Exited` with code 1.

It completes once the exit is observed and the server's output has ended, or one second after the
exit when a process the server started still holds the output open. A handle from `DiscoverAsync`
or `EnsureAsync` owns no process, and its `Exited` throws `InvalidOperationException`.

### Shaping the launch

```csharp
await using var server = await OpenCodeServer.StartAsync(new OpenCodeServerOptions
{
    Command = ["/opt/opencode/bin/opencode", "serve"],
    WorkingDirectory = "/srv/my-project",
    Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["OPENCODE_LOG_LEVEL"] = "debug" },
    ReadinessTimeout = TimeSpan.FromSeconds(90),
    GracefulShutdownTimeout = TimeSpan.FromSeconds(5),
});
```

| Option | Default | What it does |
|---|---|---|
| `Command` | `["opencode", "serve"]` | The executable plus its leading arguments. The launcher resolves `Command[0]` the way a shell would — see [How the command is resolved](#how-the-command-is-resolved) — and appends `--stdio --port 0` itself. |
| `WorkingDirectory` | `null` | The child's working directory; `null` inherits yours. |
| `Environment` | `null` | Extra environment entries for the child. |
| `ReadinessTimeout` | 60 s | How long the start waits for the readiness line. When the time has passed, the start ends the child and throws `OpenCodeServerException`. Above zero and at most `int.MaxValue` milliseconds (about 24.8 days), or `Timeout.InfiniteTimeSpan` to wait until your cancellation token fires. |
| `GracefulShutdownTimeout` | 3 s | The grace before disposal forces the end again. On Windows it starts with the first `taskkill /T /F` of the server's tree and bounds it; a server still running when it runs out is killed again. On Linux and macOS it runs from `SIGTERM` to the server's process group to `SIGKILL` to whatever is left of the group. Zero to at most `int.MaxValue` milliseconds. |
| `Output` | `null` | An `OpenCodeServerOutput` collector that keeps a bounded tail of the child's stdout and stderr; read its snapshot whenever you like, even after a failed start. |

A cancellation token ends the wait, too, and then the start throws `OperationCanceledException`. To let only your token decide, for
example on a machine where a first start takes minutes, switch the other bound off:

```csharp
using var readinessDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
await using var boundedServer = await OpenCodeServer.StartAsync(
    new OpenCodeServerOptions { ReadinessTimeout = Timeout.InfiniteTimeSpan }, readinessDeadline.Token);
```

> **🔒 Your `Environment` entries can never shadow the credential.** The launcher writes its own
> generated `OPENCODE_PASSWORD` entry *after* yours, so a stray value in your dictionary cannot
> take over the child's authentication.

### Giving the server a configuration

Your application can bring a configuration for its server, such as an agent of its own, without a file. Put it as
JSON into `OPENCODE_CONFIG_CONTENT`; `ConfigInfo` is its type:

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

[JsonSerializable(typeof(ConfigInfo))]
internal sealed partial class ServerJson : JsonSerializerContext;

internal static class ReviewServer
{
    private static readonly ConfigInfo Configuration = new()
    {
        Agents = new Dictionary<string, ConfigAgent>(StringComparer.Ordinal)
        {
            ["reviewer"] = new()
            {
                Description = "Reviews code without the edit tool",
                Permissions = [new PermissionRule { Action = "edit", Resource = "*", Effect = PermissionEffect.Deny }],
            },
        },
    };

    public static Task<OpenCodeServer> StartAsync(CancellationToken cancellationToken) =>
        OpenCodeServer.StartAsync(new OpenCodeServerOptions
        {
            Environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["OPENCODE_CONFIG_CONTENT"] = JsonSerializer.Serialize(Configuration, ServerJson.Default.ConfigInfo),
            },
        }, cancellationToken);
}
```

The context makes this work under native AOT too. On .NET 10 and earlier and on .NET Framework it needs
[one step more](requests.md#-models-in-your-own-json).

- The server adds this to the configuration it finds. Where both set the same thing, yours wins over the user's and
  the project's files, but not over what an administrator set for the machine.
- The server replaces `{env:NAME}` and `{file:path}` in the text with a variable or the content of a file.
- **A mistake does not fail the start.** The server logs it and leaves out what it cannot read.
  `client.Config.GetConfigAsync()` shows what it loaded.

### How the command is resolved

`Command[0]` is resolved **before** anything is spawned, following the same rules a shell does.
This is not a detail you normally think about — until you install the CLI with npm on Windows,
where npm writes shim files (`opencode`, `opencode.cmd`, `opencode.ps1`) and keeps the real
binary inside `node_modules`. No `opencode.exe` is on `PATH` there, only the shims; a raw
`Process.Start` only ever appends `.exe`. Resolving first is what makes the shipped default work there.

The `@opencode/cli` npm package keeps its executable at `<package>/bin/opencode.exe` on every OS,
including the `.exe` name on Linux and macOS. With a global install, the package is at
`<prefix>/lib/node_modules/@opencode/cli` on Linux and macOS and
`<prefix>\node_modules\@opencode\cli` on Windows, where `<prefix>` is what `npm prefix -g` prints.
See [npm's folders page](https://docs.npmjs.com/cli/v11/configuring-npm/folders) for that layout.

The rules, in full:

- A command containing a directory separator, or a rooted path, is used exactly as written. No
  search happens, so pointing `Command` at an absolute path always wins.
- A bare name is looked up through the `PATH` directories in order. Empty entries are skipped, and
  a relative entry is resolved against the process's current directory.
- **On Windows**, a bare name with no extension is tried with each `PATHEXT` extension, in `PATHEXT`
  order (falling back to `.COM;.EXE;.BAT;.CMD` when `PATHEXT` is unset). A name that already carries
  an extension — `opencode.cmd` — is tried exactly as written. So an npm `.cmd` shim is found and
  started.
- **On Unix**, the `PATH` directories are searched for the name itself; the operating system still
  decides at spawn time whether the file is executable.

When a bare name matches nothing, the start fails with `OpenCodeServerException` before any process
exists, naming how many directories were searched and which extensions were tried — see
[errors and responses](errors-and-responses.md#-when-a-local-server-door-fails).

> **⚙️ Batch shims run through `cmd.exe`.** When resolution lands on a `.cmd` or `.bat` file, the
> launcher starts the system `cmd.exe` explicitly (`/d /s /c`) with the script and every argument
> quoted, rather than relying on Windows' implicit batch handling. Two consequences are worth
> knowing:
>
> - **`ProcessId` is then the `cmd.exe` host**, not the server itself — the shim's own child. The
>   stdin ownership lease and the stdout readiness line pass straight through it, and disposal's
>   whole-tree kill covers the server underneath, so disposal is unchanged. If your process dies
>   without disposing, the job ends only `cmd.exe`: the real server ends when it sees its stdin
>   lease close, after its own graceful shutdown, which upstream does not bound. It can outlive your
>   process for some seconds; upstream's own test expects exit within 5 s on an idle server.
>   Name the full path of the package's `opencode.exe` in `Command` to put the server itself in the
>   job, so it ends with your process; if Windows refuses that job assignment, it too waits for its
>   stdin lease. Ask the server for its own pid
>   (`info.ServerInfo.Pid`) if you need that one.
> - **Arguments carrying `cmd` metacharacters are refused**, not escaped. `cmd.exe` re-parses the
>   line it is handed, so any leading argument of yours containing `&`, `|`, `<`, `>`, `^`, `%`,
>   `!`, `"`, a carriage return, or a line feed fails the start with `OpenCodeServerException`
>   before anything runs. This is the same fail-closed stance Rust and Node took for BatBadBut
>   (CVE-2024-24576). If you need such an argument, point `Command` at the real executable instead
>   of the shim.

### What `StartAsync` does not isolate

A started server is a **fresh process on a fresh port** — it is not a sandbox. Unless you say
otherwise, it reads and writes the same user data, state, cache, and config roots as any other
opencode process on the machine, including the one your editor is running. Sessions, credentials,
and configuration are shared, on Windows as much as on Linux and macOS.

Redirect those roots through `Environment` when you want a private one:

```csharp
var root = Path.Combine(Path.GetTempPath(), "my-app", Guid.NewGuid().ToString("N"));

await using var server = await OpenCodeServer.StartAsync(new OpenCodeServerOptions
{
    Environment = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["XDG_DATA_HOME"] = Path.Combine(root, "data"),
        ["XDG_STATE_HOME"] = Path.Combine(root, "state"),
        ["XDG_CACHE_HOME"] = Path.Combine(root, "cache"),
        ["XDG_CONFIG_HOME"] = Path.Combine(root, "config"),
    },
});
```

Stored provider credentials live in the same database as sessions, under the server's data root.
**A separate data root is a separate database**: redirecting `XDG_DATA_HOME`, or selecting a fresh
database with `OPENCODE_DB`, gives the server none of your existing sessions and no stored login.
An absolute `OPENCODE_DB` still pointing at the shared database defeats data-root isolation.
On its first start, a fresh database imports legacy credentials from `<data>/opencode/auth.json`
if that file exists. Provider keys inherited through the environment still work.

Even after redirecting all four roots, a private launch still inherits:

- `OPENCODE_CONFIG` and [`OPENCODE_CONFIG_CONTENT`](#giving-the-server-a-configuration), if set; `OPENCODE_CONFIG_DIR` also overrides
  the redirected global config directory.
- The system config directory, which XDG redirection does not move. On Windows the
  Bun-built CLI reads `<system drive>\ProgramData\opencode`; `%ProgramData%` does not move it.
  On macOS it also reads managed preferences from
  `/Library/Managed Preferences/<effective-user>/ai.opencode.managed.plist` or, if absent,
  `/Library/Managed Preferences/ai.opencode.managed.plist`.
- On Windows, the server also reads the `Config` value under `HKLM\SOFTWARE\Policies\opencode`
  in the 64-bit registry view. Neither XDG nor `%ProgramData%` redirection moves it.
- The project config walk from the location directory upward to the filesystem root:
  `opencode.json(c)` and `.opencode/`, unless project discovery is disabled.
- Project/ancestor `AGENTS.md` within the instruction walk's home/project boundary, and configured
  instruction sources. Access-denied instruction files are skipped; this is not the config walk.
- Home-based `~/.claude/skills` and `~/.agents/skills`, which follow `HOME` (`USERPROFILE` on
  Windows), not XDG. Scanning skips hidden entries and dependency/cache directories, descends at
  most six levels, and stops descending a directory once it finds `SKILL.md`.
- Enabled MCP servers from every loaded config. They connect asynchronously when a location first
  initializes; startup skips entries already settled by a concurrent connect/disconnect.

The default location is the server's working directory, so `WorkingDirectory` matters. Redirecting
the roots is state separation, not a guarantee of configuration or tool isolation.

### Configuration updates across locations

`client.Experimental.UpdateConfigAsync` needs the [`OPENCODE001` opt-in](experimental.md#opencode001).
The server writes the global config and waits for the calling location's reload attempt before
replying. It logs reload failures, so `204` confirms the write but does not guarantee that the
location loaded the change. Use `client.Config.GetConfigAsync()` to check what it has loaded.

Other loaded locations rely on their file watchers, which can be disabled or unavailable.
To make every loaded location see the change, call `client.ReloadLocationsAsync()`: it rebuilds
them, cancelling pending permissions and forms; running sessions continue with fresh services at
the next step boundary.

### Clients from a started server

`CreateClient(Action<OpenCodeClientOptions>? configure = null)` builds a client already pinned to
that server's endpoint and lease credential. The delegate is for **behaviour only** — setting
`Endpoint`, `Username`, or `Password` inside it is refused with `InvalidOperationException`,
because a started server's identity is not yours to reassign:

```csharp
using var client = server.CreateClient(options => options.Location = new LocationSelector
{
    Directory = "/srv/my-project",
});
```

Each call builds a new client over its own transport, so dispose each one. Disposing the *server*
ends the child the way upstream's own launcher does: on Windows it ends the server's whole process
tree at once with `taskkill /T /F`; on Linux and macOS it sends `SIGTERM` to the server's process
group and `SIGKILL` to whatever is left when `GracefulShutdownTimeout` runs out. Every step is
bounded, so disposal never hangs your shutdown, and stdin, the ownership lease, closes last. If your
process dies before disposal runs, the server still ends: on Windows the job the launcher placed it
in ends it with your process (a batch shim's server, which runs outside that job, ends through the
lease), and on Linux and macOS the operating system closes the lease and the server exits.

To delete a temp directory the server used while it still runs, evict its location first with
`Debug.EvictLocationAsync` (see [location eviction](errors-and-responses.md#when-a-worktree-remove-is-refused)),
or dispose the server first. On Windows, retry the delete a few times: Windows can release a file
a moment after the process that held it exits. Upstream's own test helper retries deletes for this
reason.

Startup failures throw `OpenCodeServerException`, carrying a bounded tail of the child's stderr
whenever a child actually ran — see
[errors and responses](errors-and-responses.md#-when-a-local-server-door-fails).

A caller token already canceled at the pre-launch check prevents process creation. A `StartAsync`
that throws `OperationCanceledException` ends the child it started, if any, before throwing the
exception with that token. Cancellation during teardown does not replace an earlier failure. A
cancellation that arrives after readiness returns a running server, which you dispose.
See the [launcher contract](../architecture/client-runtime.md#launcher) for readiness arbitration
and bounded cleanup.

See it running: [Worker](../../playground/worker/README.md) and
[AotCli](../../playground/aotcli/README.md) each start their own server this way.

## 🔗 A server you already run

If you already know an endpoint, use the resolver for its bounded info probe and optional version
notification:

```csharp
var endpoint = new Uri("http://127.0.0.1:4096");

await using var connection = await OpenCodeServer.ResolveAsync(new OpenCodeServerResolveOptions
{
    Endpoint = endpoint,
    Password = Environment.GetEnvironmentVariable("OPENCODE_PASSWORD"),
});

using var client = connection.CreateClient();
var info = await client.Server.GetInfoAsync();

Console.WriteLine($"opencode {info.ServerInfo.Version} (pid {info.ServerInfo.Pid})");
```

The resolver compares the explicit version with the pinned release; its callback is silent by
default. Plain `new OpenCodeClient(new OpenCodeClientOptions { Endpoint = endpoint })` remains the
no-probe form when you do not want validation. `NetworkTimeout` is an inactivity window, not the
resolver's total probe deadline. The probe establishes liveness only — a server answering status can still have an empty model catalog
for a second or two while its plugins activate, which
[choosing a model](getting-started.md#choosing-a-model) covers.

**About `OPENCODE_PASSWORD`**: that is the variable *the opencode CLI* reads to decide which
password its server will accept —

```sh
OPENCODE_PASSWORD=your-password opencode serve --hostname 127.0.0.1 --port 4096
```

— and the client must present the same value as its Basic password. `OPENCODE_SERVER_PASSWORD` is
the CLI's legacy name for the same value, still honored as a fallback, so an older setup keeps
working. The client never reads either one, or any other environment variable, for you. Reading it
in the snippet above is your application's choice; a configuration section or a secret store works
exactly as well. The canonical
[construction contract](../architecture/client-runtime.md#construction-and-transport-ownership)
names the background-service doors, including Ensure and the resolver's non-explicit paths, and the
service-configuration operations that use path variables without selecting credentials from them.

### An app-owned server on a fixed endpoint

For a restartable endpoint, start `opencode serve --hostname 127.0.0.1 --port <N>` yourself, with
`OPENCODE_PASSWORD` in its environment. Connect to that endpoint with username `opencode` and the
same password. A fixed port in use fails the start, so make sure the previous instance has exited.
Without `--port`, the server takes the first free port from 4096 upward.

For readiness, wait for the stdout line `server listening on http://127.0.0.1:<N>`, or retry
`Server.GetInfoAsync` until it succeeds. Retry on any failure until a deadline, without depending
on which exception a boot-window failure produces. With `port`, `password`, `readinessTimeout`
and `retryInterval` supplied by your application:

```csharp
using var client = new OpenCodeClient(new OpenCodeClientOptions
{
    Endpoint = new Uri($"http://127.0.0.1:{port}"),
    Username = "opencode",
    Password = password,
});

using var deadline = new CancellationTokenSource(readinessTimeout);
while (true)
{
    try
    {
        var info = await client.Server.GetInfoAsync(cancellationToken: deadline.Token).ConfigureAwait(false);
        Console.WriteLine($"opencode {info.ServerInfo.Version} (pid {info.ServerInfo.Pid})");
        break;
    }
    catch (Exception failure) when (!deadline.IsCancellationRequested)
    {
        await Console.Error.WriteLineAsync($"Waiting for server: {failure.Message}").ConfigureAwait(false);
        await Task.Delay(retryInterval, deadline.Token).ConfigureAwait(false);
    }
}
```

Add `--stdio` when the server must end with your process: it prints `{"url":"..."}` instead and
exits when its stdin closes, so keep the stdin pipe open for its lifetime. Without `--stdio`, it
outlives your process.

### 🤝 Pairing another client

A client that holds the server password can let another client in without handing the password
over. `CreatePairingCodeAsync` issues a short-lived, single-use code; the other side redeems it
with no credential at all and gets a session token the server accepts anywhere the password is.

```csharp
// On the side that holds the password:
var issued = await client.Server.CreatePairingCodeAsync();
Console.WriteLine($"code valid for {issued.PairingCode.ExpiresIn} s"); // send issued.PairingCode.Code over your own channel

// On the other side, which holds nothing yet:
using var anonymous = new OpenCodeClient(new OpenCodeClientOptions { Endpoint = endpoint });
var session = await anonymous.Server.RedeemPairingCodeAsync(code);

using var paired = new OpenCodeClient(new OpenCodeClientOptions
{
    Endpoint = endpoint,
    Password = session.PairingSession.Token,
});
```

- **The code works once.** Redeeming it again, or after it expires, answers 401 with the typed
  `UnauthorizedError`.
- **The token is a credential.** The server signs it with a key derived from its password, so it
  lasts 30 days and ends when the password changes. Treat it like the password.
  `PairingSession.ToString()` and `PairingCode.ToString()` mask both values.

See it running: [HQ](../../playground/hq/README.md) connects to the endpoint and password its
AppHost gives it.

## 🛰️ Discovering the background service

The opencode CLI runs one background service per user and publishes where it listens in a
registration file: the URL, the daemon's pid, its version, and the Basic password. Every opencode
client on the machine — the CLI, the desktop app, now this SDK — finds the same daemon through that
file. `OpenCodeServer.DiscoverAsync` is that lookup, and nothing more: it starts nothing, owns
nothing, and stops nothing.

```csharp
var server = await OpenCodeServer.DiscoverAsync();
if (server is null)
{
    // No ready registered service: start a private one with StartAsync, or run `opencode` once.
    return;
}

using var client = server.CreateClient();
var info = await client.Server.GetInfoAsync();
Console.WriteLine($"discovered opencode {info.ServerInfo.Version} (pid {server.ProcessId})");
// server.DisposeAsync() is a no-op here: OwnsProcess is false, and the service stays up for
// everyone else.
```

The answer is the daemon's identity or **null** — never a half-usable handle. Null covers every
ordinary way a service can be absent or unusable: no registration file, one that does not decode,
a daemon that is still starting or has failed, an info probe that did not
answer within its two-second bound, or a version other than the one you asked for. You decide what
null means for your application; discovery does not start a daemon on your behalf —
[`EnsureAsync`](#-ensuring-the-background-service) does, when you ask it to.

### What discovery reads

Discovery follows the CLI's own rules for locating the registration. It reads exactly four
variables, all of them paths:

| Variable | Role |
|---|---|
| `XDG_STATE_HOME` | the state root the registration file lives under (`<state>/opencode/…`) |
| `XDG_CONFIG_HOME` | the config root the CLI's service configuration lives under |
| `OPENCODE_CONFIG_DIR` | replaces the whole config root when set, with no `opencode` segment beneath it |
| the user profile | `USERPROFILE` first on Windows, `HOME` elsewhere; the fallback root when an XDG variable is unset |

When you isolate a background service, give `XDG_STATE_HOME` and `XDG_CONFIG_HOME` different
directories. The registration (`<state>/opencode/service.json`) and the CLI's service configuration
(`<config>/opencode/service.json`) share a file name, so one folder for both roots makes them the
same file. `EnsureAsync` then fails now and then on Windows, because the CLI's atomic rename of its
new registration is refused with `EPERM`.

No credential is ever read from the environment: the password comes from the registration file the
daemon wrote, which is why the file is created readable by its owner only.

### An isolated background service

Use a released CLI and four separate roots. This recipe assumes `OPENCODE_DB` and
`OPENCODE_CONFIG_DIR` are unset. Choose a free fixed port distinct from the user's service;
the released CLI's default is 49374, or 28894 on Windows. The example pins 49375 through
`<config>/opencode/service.json`, not through `Command` arguments.

Set `RegistrationFilePath` to `<state>/opencode/service.json` on **every Ensure, Discover and Stop
call**. The SDK finds the registration from its own process environment, not the options'
`Environment`. Without the explicit path, Ensure can reuse the user's shared service or wait for
a registration in the wrong place. **A parameterless `StopAsync()` ends the user's shared service.**

```csharp
using OpenCode.Sdk;

var root = Path.Combine(Path.GetTempPath(), "my-service", Guid.NewGuid().ToString("N"));
var state = Path.Combine(root, "state");
var config = Path.Combine(root, "config");
var registration = Path.Combine(state, "opencode", "service.json");
var serviceConfig = Path.Combine(config, "opencode");
Directory.CreateDirectory(serviceConfig);
await File.WriteAllTextAsync(Path.Combine(serviceConfig, "service.json"), """{"port": 49375}""").ConfigureAwait(false);

try
{
    var server = await OpenCodeServer.EnsureAsync(new OpenCodeServerEnsureOptions
    {
        RegistrationFilePath = registration,
        Environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["XDG_DATA_HOME"] = Path.Combine(root, "data"),
            ["XDG_STATE_HOME"] = state,
            ["XDG_CACHE_HOME"] = Path.Combine(root, "cache"),
            ["XDG_CONFIG_HOME"] = config,
        },
    }).ConfigureAwait(false);
    var discovered = await OpenCodeServer.DiscoverAsync(new OpenCodeServerDiscoverOptions
    {
        RegistrationFilePath = registration,
    }).ConfigureAwait(false);
    Console.WriteLine($"ensured {server.Endpoint}; discovered {discovered?.Endpoint}");
    // Use server.CreateClient() here. Both handles are non-owning; disposal does not stop the service.
}
finally
{
    await OpenCodeServer.StopAsync(new OpenCodeServerStopOptions
    {
        RegistrationFilePath = registration,
    }).ConfigureAwait(false);
}
```

The [inheritance limits above](#what-startasync-does-not-isolate) still apply. Service mode only
tries to change to the home directory; if that fails, it logs a warning and keeps its launch
working directory. That resulting directory is the default location for requests without one.

### Shaping the lookup

`OpenCodeServerDiscoverOptions` has four optional members. Leave the whole thing out to read the
shared release registration.

| Member | Meaning |
|---|---|
| `Channel` | The CLI's service channel. Null reads the shared release registration (`service.json`), which the `latest`, `dev`, `beta`, and `next` builds all publish to. `local` and any other name read `service-<channel>.json`; for a channel that ever had the CLI's earlier hashed filename, discovery first performs the same one-time copy the CLI performs. |
| `RegistrationFilePath` | An absolute path to read directly. It bypasses the channel rules and the environment entirely — the test double's door, and the door for a daemon whose file you already know. Cannot be combined with `Channel` or `InstalledVersion`. |
| `ExpectedVersion` | Accept only a daemon whose health answer reports exactly this version; null accepts any version. |
| `InstalledVersion` | The version the channel migration compares a legacy registration against, the way the CLI compares its own compiled version. Defaults to `ExpectedVersion`; when both are set they must be equal. |

Every member is validated at the call: a blank string, a relative path, or a contradictory pair
throws `ArgumentException` before anything is read.

### How the daemon is checked

A decoded registration is probed with `GET /api/info`, bounded at two seconds. The probe uses
Basic authentication with the registered password when there is one, and sends no credential when
there is none, as opencode's probe does. A 2xx answer whose pid matches the registration is a
ready service; a 404 identifies a registered daemon that speaks another protocol version, a 500
is a daemon that failed to boot, and anything else is a daemon still starting — and only the
first becomes a handle. The probe follows no redirects. The doors that discover send the
credential to the registered origin only, except `FindIncumbentAsync`, which sends it to the
URL you pass. Discovery does not use a caller's `HttpHandler`. It reaches a service on this machine
directly, even when the environment names a proxy, as opencode's own CLI does; the client that you get
does the same. A registration whose daemon is gone answers null in milliseconds on every operating
system, including Windows: its refused port answers at once.

### What the handle is

A discovered `OpenCodeServer` carries the same `Endpoint`, `Username`, `Password`, and `ProcessId` a
started one does, and `CreateClient()` binds a client to it the same way. When the registration
published no password, the handle's `Password` is null and its client sends no credential. The
difference is ownership, and it is visible: **`OwnsProcess` is false**, `DisposeAsync` ends nothing,
and the pid is the daemon's own rather than a child of yours. Do not kill that pid: it is shared
with every other opencode client on the machine.

### What can fail

Three things throw; everything else is null.

- `ArgumentException` — the options were blank or contradictory (see above).
- `OpenCodeServerException` — an XDG variable was unset and no user home resolved either, so the
  registration roots cannot be located at all. This is the same failure plane as the launcher's;
  see [when a local-server door fails](errors-and-responses.md#-when-a-local-server-door-fails).
- `OperationCanceledException` — your own token was cancelled. The internal two-second probe bound
  never surfaces as cancellation; it is a null.

> **🔑 `opencode serve` always has a password.** Setting neither variable does not start an open
> server — it makes the CLI generate one and print it as `server password <pw>` on startup, and no
> serve flag disables authentication. Use `Password` for SDK-generated Basic authentication, or
> supply `Authorization` for HTTP calls as [request headers](requests.md#-request-headers) describes.
> Only client-wide headers reach the shared event feed; authenticated terminal upgrades require
> `Password`.
> Leaving both absent is right only for a host without authentication, such as an embedded server.
> Send no credential to `opencode serve` and every call answers **401 with the
> typed `UnauthorizedError`** (`Authentication required`), the same answer a wrong password gets.
> The SDK adds a sentence to the exception message when the request carried no `Authorization` header; see
> [a 401 with no credential](errors-and-responses.md#a-401-with-no-credential).

### 🚦 Asking the registered owner's state

`DiscoverAsync` answers the same null for a service that is still starting or has failed as for no
service; `OpenCodeServer.FindIncumbentAsync` tells them apart by asking the registered service, at
the URL you give it, for its state, the way `opencode serve --service` checks for an incumbent (a
compatible service that already owns the address) before it binds.

```csharp
// The address the background service was configured to listen on.
var url = new Uri("http://127.0.0.1:4096");

var incumbent = await OpenCodeServer.FindIncumbentAsync(url);
if (incumbent is null)
{
    // No compatible registered service answers at that address.
    return;
}

Console.WriteLine(incumbent.State switch
{
    OpenCodeServerState.Ready => $"ready (pid {incumbent.Server.ProcessId})",
    OpenCodeServerState.Waiting => "starting or stopping",
    _ => "failed to start",
});
```

The URL is required. The probe goes to it, not to the registered URL, with the registration's
password. Your URL receives the registration's credential, so pass only an address you trust.
`Ready` is a 2xx answer; `Waiting` is any other answer identifying the registered service,
such as 503 while it starts or stops; `Failed` is a 500 answer, a service that failed to start.
Null covers no registration (whatever the URL), one that does not decode, an answer that does not
identify the registered service, a probe past its two-second bound, a service that speaks another
protocol version, a URL such as `ws://127.0.0.1:4096` that is not HTTP or HTTPS, and a version other
than `ExpectedVersion`.

The call takes `OpenCodeServerDiscoverOptions` ([Shaping the lookup](#shaping-the-lookup)).
`incumbent.Server` is a non-owning handle at your URL in every state, as described in
[What the handle is](#what-the-handle-is). It throws [what discovery throws](#what-can-fail), plus
`ArgumentNullException` for a null URL and, once a registration is found, `ArgumentException` for a
URL that cannot be a base address: a relative one, or one such as `mailto:owner@example.com`.

### 🛑 Stopping the background service

`OpenCodeServer.StopAsync` is `opencode service stop` for your code: it ends the daemon the
registration names and removes the registration. Disposing a discovered handle is still a no-op.
Configuration changes and managed restart operations can also stop the shared service; call this
door when the stop itself is your intention, such as when replacing a version, before an uninstall,
or to end a daemon that no longer answers.

```csharp
await OpenCodeServer.StopAsync();
```

What it does, in order:

1. Resolves the registration exactly as discovery does — the shared release registration by
   default, a named `Channel`, or a `RegistrationFilePath` — including the CLI's legacy migration.
2. Removes the handoff sidecar by default, or attempts to publish a handoff ticket when
   `Pty = OpenCodeServerStopPtyMode.Handoff`.
3. Ends the registered process: a request to stop first (`SIGTERM`), a hard kill (`SIGKILL`) if it
   is still there about eleven and a half seconds later — the service's own shutdown deadline plus
   the time it allows for flushing its logs — then the same wait again. On Windows both rungs are a
   hard kill, because another process cannot be signalled there.
4. Removes the registration once the process is gone.

By default the stop does not contact the daemon: like the CLI's `service stop`, it ends the
process that owns the persistent-terminal daemon, which ends the terminals with it. Handoff mode
asks the old service for a ticket before stopping it; a failed preparation still stops the service.

Before the first signal and before the removal it re-reads the registration and checks that it
still names the same service (`id`, `version`, `url`, `pid`), so a service that re-registered under
the file after the stop read it is never signalled and a successor's registration is never removed.
Once the first signal is sent, the hard kill follows that process alone, even when its registration
disappears or changes hands meanwhile. It identifies the process by pid *and* start time — before
every signal and at every look while it waits — so a pid the operating system handed to an
unrelated process is never signalled.

`OpenCodeServerStopOptions` has four optional members; leave the whole thing out to stop the
shared release registration.

| Member | Meaning |
|---|---|
| `Channel` | The CLI's service channel, as for discovery. |
| `RegistrationFilePath` | An absolute path to stop directly, as for discovery. Cannot be combined with `Channel` or `InstalledVersion`. |
| `InstalledVersion` | The migration comparand, as for discovery. A stop never filters by version. |
| `Pty` | Governs persistent terminals (`OpenCodeClient.PersistentPtys`) only; ordinary terminals (`OpenCodeClient.Ptys`) end with the service either way. Null or `OpenCodeServerStopPtyMode.Clear` removes any handoff ticket; persistent terminals end with the service. `Handoff` attempts a best-effort handoff for the next service. |

For a resolved managed connection, call `connection.ServiceOperations.RestartAsync()` to attempt
to keep persistent terminals. The plain-door equivalent is to stop with `Handoff`, then ensure with
the same registration selection (the same channel or direct path).
Preservation is best-effort: the ticket must be prepared and adopted by the next service before
it expires.

```csharp
await OpenCodeServer.StopAsync(new OpenCodeServerStopOptions
{
    Channel = "dev",
    Pty = OpenCodeServerStopPtyMode.Handoff,
});
await using var server = await OpenCodeServer.EnsureAsync(new OpenCodeServerEnsureOptions
{
    Channel = "dev",
});
```

The call completes successfully when there is nothing to stop: no registration, or one that does
not decode. It throws `ArgumentException` for blank or contradictory options;
`OpenCodeServerException` when the registration roots cannot be located, or when the process is
still running after the hard kill — the registration is then left in place; and
`OperationCanceledException` for your own token, where cancelling before a signal prevents it and
cancelling after one ends the wait without undoing the signal.

On Windows, the service's files can stay locked for a few tens of milliseconds after `StopAsync`
returns. The call completes once the process has exited, the same moment `opencode service stop`
waits for, but Windows releases the daemon's database files (`opencode.db-shm` and `-wal`) a moment
later; runs measured the gap between 12 and 38 ms. Deleting an isolated data directory right after
the stop can therefore fail with an `IOException` naming one of those files. Code that removes the
directory should be ready to retry the deletion for a short bound of its own.

### 🧹 Shutting down the service's persistent terminals

`OpenCodeServer.ShutdownPersistentPtyAsync` finds the service as discovery does and, when one is
running, ends its persistent-terminal daemon and every terminal it owns, in every session.

```csharp
await OpenCodeServer.ShutdownPersistentPtyAsync();
await OpenCodeServer.StopAsync();
```

This is the order the CLI's uninstall uses before it removes the installation. The shutdown takes
`OpenCodeServerDiscoverOptions` (see [Shaping the lookup](#shaping-the-lookup)); a set
`ExpectedVersion` limits it to a service at that version. With no service it does nothing.
A refused or unreachable shutdown throws `OpenCodeApiException` or `OpenCodeTransportException`.
It needs the [opt-in](experimental.md#opencode002) (`OPENCODE002`), as the persistent-PTY family does.

### 🟢 Ensuring the background service

`OpenCodeServer.EnsureAsync` is what the CLI does before it connects: reuse the registered service
when one is ready, and start one when nothing usable is registered. It is the same election every
opencode client runs, so ten callers starting at once end up sharing one daemon.
For the CLI's complete mode selection, including the saved `disabled` flag and standalone fallback,
use [ResolveAsync](#-resolving-a-connection-as-the-cli-does).

```csharp
await using var server = await OpenCodeServer.EnsureAsync();

using var client = server.CreateClient();
var info = await client.Server.GetInfoAsync();
Console.WriteLine($"opencode {info.ServerInfo.Version} (pid {server.ProcessId})");
// Disposal is a no-op: the service is shared. Call StopAsync when you intend to stop it.
```

What it does:

1. Reads the registration the options name, the way discovery does, and reuses a ready,
   compatible daemon.
2. When nothing usable is registered, spawns a detached `opencode serve --service` and waits for it
   to register. A contender that exits because another one won is released; at most two are live at
   a time, and the call gives up after 120 seconds.
3. When a registered daemon stops answering — three probe timeouts in a row — ends it the way
   `StopAsync` does and starts a replacement. Like `StopAsync`, this can end a service other
   clients share.
4. Hands a replaced daemon's persistent terminals over to its successor through the handoff
   sidecar, as the CLI does.

> **⚠️ A service it starts can drive a session twice.** That boot resumes every session the shared
> data marks as suspended, including one another process is still running, so both processes then
> drive it. Don't let `EnsureAsync` start a service while another process is running sessions on the
> same data. Reusing a ready service boots nothing. `StartAsync` doesn't resume.

`OpenCodeServerEnsureOptions` is optional as a whole:

| Member | Meaning |
|---|---|
| `Channel`, `RegistrationFilePath`, `InstalledVersion` | Which registration to read, as for discovery. |
| `ExpectedVersion` | The version a reused service must report. Null accepts any ready, compatible service. |
| `VersionPolicy` | What a service at another version gets: `Ignore` (the default) reuses it, `Replace` ends it and starts one at the expected version, `Error` throws without touching it. `Replace` and `Error` need `ExpectedVersion`. |
| `Command` | The service command, `opencode serve --service` by default. The first entry is resolved the way `StartAsync` resolves it. |
| `Environment` | Extra variables for a spawned service, over the channel's service-config `env` at spawn; the service re-applies its saved `env` over them once it starts, so a key set in both takes the saved value for everything read after startup: set a key in one place, the caller's `Environment` or the saved `env`, not both. The exception is `XDG_STATE_HOME`: a saved value is ignored, because clients find the service at its registration under that directory. On Windows, a key spelled in another case resolves as upstream's client resolves it: the first spelling in ordinal order wins, whichever side set it. The spawned service does not inherit `APPIMAGE`, `APPDIR`, `ARGV0` or `OWD`; set them in `Environment` by their exact uppercase names to pass them (mixed-case spellings are dropped on Windows and stay separate on POSIX). |
| `OnStart` | Called synchronously at most once, before a new service process starts, with an `OpenCodeServerEnsureStartContext` carrying the reason (`Missing` or `VersionMismatch`) and the version the registered service reported (set only for a version mismatch, and null if it reported none). |

The spawned command registers where its own build and environment say. A released `opencode` build
registers the shared `service.json`; a source run registers the `local` channel. `Channel`,
`Command`, and `Environment` must describe the same registration, or the call waits out its bound
for a registration that appears somewhere else.

It throws `ArgumentException` for blank or contradictory options, an empty command, a NUL in a
command or environment entry, or `Replace` and `Error` without `ExpectedVersion`;
`OpenCodeServerException` when the roots cannot be located,
the command cannot be resolved, a contender or the registered service failed to start, the registered
service speaks an incompatible health protocol at a version the call accepts, `Error` met a service
at another version, or the 120-second bound expired (a contender's failure when one failed, and
otherwise the timeout with the last failed replacement as the inner exception, when there was one);
and `OperationCanceledException` for your own token.

### 🔧 Configuring the background service

`OpenCodeServiceConfiguration` reads and changes the background-service config managed by the CLI's
`opencode service get`, `set`, and `unset`.

```csharp
var config = await OpenCodeServiceConfiguration.ReadAsync();
Console.WriteLine($"port {config.Port}, remote access {(config.RemoteEnabled ? "on" : "off")}");

await OpenCodeServiceConfiguration.SetPortAsync(4097); // stops the running service first
await using var server = await OpenCodeServer.EnsureAsync(); // starts it again on the new port
```

- Sets and unsets stop the registered service first, except `SetDisabledAsync(false)` and
  `UnsetAsync(OpenCodeServiceSetting.Disabled)`. Nothing automatically restarts it; call
  `EnsureAsync` or start it through the CLI.
- `ReadAsync` stops nothing and exposes neither password nor remote route. Like the CLI's
  `service get`, it can migrate a legacy config or repair a legacy remote-access value.
- `GetOrCreatePasswordAsync` returns the password, creating and storing one when it is absent or
  empty. This is the administration call whose result carries the password.
- `OpenCodeServiceConfigOptions.Channel` selects another channel's config using the
  [channel rules](#shaping-the-lookup). These options have no direct registration-file selector.
- `ReadAsync` and SDK-managed writes refuse a config or donor the CLI may read but the strict
  materializer cannot safely represent, rather than showing empty settings or overwriting them.
  The [canonical contract](../architecture/client-runtime.md#connection-modes) owns the read,
  refusal, CORS, stop and whole-file write rules, including configuration selection.
- `EnableRemoteAsync` runs the installed `opencode service set remote true`; install the CLI on
  `PATH` or name it in `CliCommand`. Tunnel setup can take minutes. The `Environment` option reaches
  the CLI, not the SDK's own lookup. After success the SDK reads the route through the shared config
  read, which can migrate or repair. Keep the returned route like a password. Cancellation after
  CLI success can leave remote access enabled. See
  [configuration failures](errors-and-responses.md#-when-a-local-server-door-fails).

## 🔌 Supplying a handler

Without a handler of yours, the SDK uses the proxy that the environment or the system names, but never for
`localhost` or a loopback IP address. To watch local traffic through a proxy, set that proxy on a handler.

Set `HttpHandler` for a proxy or client certificate. The SDK reads it once and never disposes it;
keep it alive until every client and terminal session using it has ended. Recommended settings:

```csharp
using System.Net;
using OpenCode.Sdk;
using var handler = new SocketsHttpHandler
{
    Proxy = new WebProxy("http://proxy.example:8080"),
    AllowAutoRedirect = false,
    PooledConnectionLifetime = TimeSpan.FromSeconds(120),
    PooledConnectionIdleTimeout = TimeSpan.FromSeconds(3),
};
using var client = new OpenCodeClient(new OpenCodeClientOptions
{
    Endpoint = new Uri("https://opencode.example"),
    Password = Environment.GetEnvironmentVariable("OPENCODE_PASSWORD"),
    HttpHandler = handler,
});
var info = await client.Server.GetInfoAsync();
Console.WriteLine(info.ServerInfo.Version);
```

Every HTTP call and event-stream reconnect uses it, and on .NET 10 and later every terminal too, unless its options
supply a `WebSocketFactory`. The SDK
applies none of its handler settings to yours. If yours follows redirects, the SDK sees only the final response; a returned
3xx is still refused. The SDK's progress window and cancellation rules remain unchanged. On .NET
Framework, also raise the endpoint's connection limit: a desktop or console app's default of 2 per
server lets the event stream and one more stream hold every connection. Set
`ServicePointManager.DefaultConnectionLimit` before the first request to the endpoint, or raise
`ServicePointManager.FindServicePoint(endpoint, proxy).ConnectionLimit` afterwards, with the proxy
your handler uses.

**A handler finds no caller's context on the event connection.** All event subscriptions of a client share that
connection, so its request, and each reconnect, runs without the context of the code that subscribed: a handler that
reads a tenant or a token from an `AsyncLocal` finds nothing there.

**On .NET Framework, and on .NET 9 and earlier, a terminal does not use your handler.** The same holds for
persistent terminals, client-hosted MCP and the browser tunnel. The proxy, the credentials, the cookies and
the client certificates of your handler have no effect on them, and code in front of it, such as a
`DelegatingHandler`, does not run.

**Your certificate callback is not asked for them either. They connect to every server whose certificate
the system trusts, and send it the password.** Give them a socket of your own instead. `WebSocketFactory`
is on `PtyConnectOptions`, `PersistentPtyConnectOptions`, `ClientMcpOptions` and `BrowserTunnelOptions` (version 2.2.2
has it on `ClientMcpOptions` only), and
the socket's options take a proxy, credentials, cookies and client certificates on every target:

```csharp
using System.Net.WebSockets;
using System.Security.Cryptography;
using OpenCode.Sdk;

var expected = "SHA256_OF_YOUR_SERVER_CERTIFICATE"; // hexadecimal, without separators
using var client = new OpenCodeClient(new OpenCodeClientOptions
{
    Endpoint = new Uri("https://opencode.example"),
    Password = Environment.GetEnvironmentVariable("OPENCODE_PASSWORD"),
});
await using var session = await client.Ptys.GetPtyClient("pty_example").ConnectAsync(new PtyConnectOptions
{
    WebSocketFactory = () =>
    {
        var socket = new ClientWebSocket();
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            string.Equals(certificate?.GetCertHashString(HashAlgorithmName.SHA256), expected, StringComparison.OrdinalIgnoreCase);
        return socket;
    },
});
```

- The example accepts this one certificate, whatever its host name, issuer and expiry date are. To keep the
  system's checks as well, name the callback's last parameter `errors` and also ask for
  `errors == SslPolicyErrors.None` (`System.Net.Security`).
- Return a fresh, unconnected socket each time. The SDK owns it, sends your password through it, and disposes it.
  For a terminal and the browser tunnel, that password replaces an `Authorization` header of your own.
- Such a socket does not use your `HttpHandler` on .NET 10 and later either.
- **.NET Framework has no certificate callback on a socket.** Set
  `ServicePointManager.ServerCertificateValidationCallback` there. It is asked for terminals, and also lets
  them reach a server with a self-signed certificate that you accept. It holds for the whole process, for
  every connection that has no callback of its own.

## 🧩 Registering with dependency injection

The `OpenCodeDotNet.Sdk.Extensions` package adds `AddOpenCode` to `IServiceCollection` in the
`Microsoft.Extensions.DependencyInjection` namespace. It registers **one
`OpenCodeClient` singleton** and **each of the 27 families as its own singleton**, each only when
the container does not already hold that service type. A consumer's earlier registration of the
root client or any sub-client wins; repeated calls add no duplicate client registrations. Existing
registrations keep their lifetimes and disposal ownership. The default root holds the transport
open for the container's lifetime, and default family registrations resolve from the registered
root, sharing its pipeline. A service can ask for the family it uses — `EventsClient`,
`PtysClient`, or `WorktreesClient` — directly.

There are two overloads, and the difference between them matters more than it looks:

| Overload | Options come from | Trimming / native AOT |
|---|---|---|
| `AddOpenCode(Action<OpenCodeClientOptions>)` | a delegate you write | ✅ safe — no reflection |
| `AddOpenCode(IConfiguration)` | a bound configuration section | ⚠️ annotated, see below |

Both go through the standard options pattern, so `IOptions<OpenCodeClientOptions>`, options
validation, and anything else layered on options behaves exactly as it does for any other library.

Each call still contributes its options configuration through the standard options pattern;
preserving a client registration does not suppress configuration callbacks or binding.

Binding from configuration keeps the endpoint out of your code entirely:

```csharp
var builder = Host.CreateApplicationBuilder(args);

// Binds Endpoint, Password, Username, and Location from the "OpenCode" section.
builder.Services.AddOpenCode(builder.Configuration.GetSection("OpenCode"));
builder.Services.AddHostedService<EventLogger>();

await builder.Build().RunAsync();
```

```json
{
  "OpenCode": {
    "Endpoint": "http://127.0.0.1:4096"
  }
}
```

Leave `Password` out of that file. Configuration is layered, so user secrets in development and an
environment variable or a secret store in production bind onto the same section without the
credential ever reaching source control.

Then inject whichever family the service needs — here the event bus, straight into a hosted
service:

```csharp
internal sealed class EventLogger(EventsClient events, ILogger<EventLogger> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var @event in events.SubscribeAsync(cancellationToken: stoppingToken))
        {
            logger.LogInformation("opencode event {EventType}", @event.Type);
        }
    }
}
```

> **⚡ Trimming and native AOT**: `AddOpenCode(IConfiguration)` carries `[RequiresDynamicCode]`
> and `[RequiresUnreferencedCode]`, because configuration binding reflects over the options type —
> so a trimmed or AOT publish reports **IL3050** and **IL2026** at that call. Nothing is wrong with
> your code; the annotation is doing its job. Switch to the configure-action overload there, which
> needs no reflection at all. All packages declare `IsAotCompatible` on every modern target.

The configure-action overload, with a `SessionsClient` worker that does a paged read, is the
counterpart of the binding above.

For a non-web host, `Host` and `BackgroundService` come from the `Microsoft.Extensions.Hosting` package:

```bash
dotnet add package Microsoft.Extensions.Hosting
```

```csharp
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddOpenCode(options =>
{
    options.Endpoint = new Uri("http://127.0.0.1:4096");
    options.Password = Environment.GetEnvironmentVariable("OPENCODE_PASSWORD");
});
```

```csharp
internal sealed class SessionWorker(SessionsClient sessions) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var page = await sessions.ListSessionsAsync(
            new SessionListRequest { Limit = 10, Order = ListOrder.Descending },
            cancellationToken: stoppingToken);

        Console.WriteLine($"{page.Sessions.Count} sessions, next cursor {page.Cursor.Next ?? "<none>"}");
    }
}
```

Nothing about DI changes which door you came in through: an `AddOpenCode` registration is the
explicit-endpoint door. A launcher-started or a discovered server joins a container through the
same door — hand its identity to the configure-action overload, and the container builds and owns
the client and the 27 families exactly as it would for an endpoint you typed in:

```csharp
await using var server = await OpenCodeServer.DiscoverAsync()
    ?? await OpenCodeServer.StartAsync();

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddOpenCode(options =>
{
    options.Endpoint = server.Endpoint;
    options.Password = server.Password;
});

using var host = builder.Build();
await host.RunAsync();
```

The `OpenCodeServer` handle stays yours, and the `await using` around `RunAsync` is what ends it:
the server is disposed after the host has stopped, so no hosted service loses its server while it
shuts down. Disposal ends a started child; a discovered service keeps running.

Do not hand the handle to the container with `AddSingleton(server)` instead. A container disposes
only the instances it created, never one you registered, so a started server would outlive the host
until the launcher's own process-death protection ends it. Registering `server.CreateClient()` as a
singleton on its own registers only the root; calling `AddOpenCode` also registers any missing
families from that root without replacing it. An instance you supply this way remains yours to
dispose.
