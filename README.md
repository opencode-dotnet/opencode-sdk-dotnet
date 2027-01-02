# OpenCode SDK for .NET

[![NuGet](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fnuget%2FOpenCodeDotNet.Sdk)](https://www.nuget.org/packages/OpenCodeDotNet.Sdk) [![GitHub Packages](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fgithub%2Fopencode-dotnet%2FOpenCodeDotNet.Sdk%3Fprerelease%3Dtrue)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/pkgs/nuget/OpenCodeDotNet.Sdk) [![CI](https://github.com/opencode-dotnet/opencode-sdk-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/actions/workflows/ci.yml) [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster&label=linux%20tests)](https://api.localstackfor.net/redirect/test-results/linux/opencode-dotnet/opencode-sdk-dotnet/master) [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster&label=windows%20tests)](https://api.localstackfor.net/redirect/test-results/windows/opencode-dotnet/opencode-sdk-dotnet/master) [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster&label=macos%20tests)](https://api.localstackfor.net/redirect/test-results/macos/opencode-dotnet/opencode-sdk-dotnet/master) [![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/LICENSE)

Build .NET applications that use OpenCode to read, write and review code.

Start a local server or connect to one that already runs. Send a prompt, read the answer while the
model writes it, answer permission requests and see which files changed. The SDK is a typed client for
the HTTP API of the [OpenCode](https://github.com/anomalyco/opencode) server, version 2.x: the same API
that OpenCode's own terminal, desktop and web programs use.

> **Unofficial.** This project is independent of the [OpenCode](https://opencode.ai) team, which neither
> maintains nor endorses it.

[Getting started](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md) · [Working examples](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground) · [The guide](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/README.md) · [NuGet](https://www.nuget.org/packages/OpenCodeDotNet.Sdk) · [Changelog](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/CHANGELOG.md)

## 📦 Installation

In a console project for .NET 10 or .NET 11 ([other targets](#-versions-and-limits)):

```bash
dotnet add package OpenCodeDotNet.Sdk
dotnet add package OpenCodeDotNet.Sdk.Extensions   # dependency injection, optional
npm install -g @opencode/cli@2.7.0                 # the OpenCode CLI, which starts the server
```

- **This version of the OpenCode CLI is the one the SDK is built and tested against.** Later versions usually
  work, but are not tested. If you already run a server, you need no CLI: [connect to it](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/connection-modes.md#-a-server-you-already-run).
- **The package is `OpenCodeDotNet.Sdk`, the namespace is `OpenCode.Sdk`.** Another owner has reserved
  the `OpenCode.` prefix on NuGet.org.
- **Nightly builds** of `master` are on GitHub Packages: see
  [Nightly builds](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md#nightly-builds-github-packages).

## 🚀 Your first session

Replace `Program.cs` with:

```csharp
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

await using var server = await OpenCodeServer.StartAsync();
using var client = server.CreateClient();

var created = await client.Sessions.CreateSessionAsync(new SessionCreateRequest { Title = "Hello from .NET" });
Console.WriteLine($"Session: {created.Session.Id}");
```

`dotnet run` prints the ID of the new session. This needs no model and no API key:

```text
Session: ses_d5237a811ffe4bIRbok0N3iAfk
```

Disposing `server` stops the private process. It uses this machine's OpenCode configuration and history, so
the session shows up there.

### Print the answer while the model writes it

This program picks a model of OpenCode's own provider that lists zero input and output rates, opens the live
events before it prompts, and prints the answer as it arrives. After two minutes it stops with an
`OperationCanceledException`, and earlier when the server does not start or loads no plugin.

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

- **The model.** Free `opencode/*` models need no login; their list changes, and they have limits.
  [Choosing a model](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md#choosing-a-model) shows how to use your own provider.
- **Subscribe before you prompt.** The live events have no replay: what happens before you listen is gone.
- **Permission requests.** This program answers none, so an agent that asks waits until the time is up.
  [Streaming](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/streaming.md#-answering-permissions-and-questions) shows how to answer.
- **In an application,** use the [longer recipe](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/streaming.md#️-streaming-an-answer-as-it-arrives), which also finds your
  own prompt among several.

## 🧰 What you can build

Five apps in [`playground/`](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground) are ready to run:

| App | What it shows |
|---|---|
| [QuickStart](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground/quickstart), a console app | The program above as an app; it also waits for the server's start and reports retries. Exit code 0 or 1, so you can adapt it to a step of a CI job; it is not a ready-made CI integration. |
| [OwnTools](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground/own-tools), a console app | The agent calls a function of the program itself. OpenCode calls this feature experimental. |
| [HQ](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground/hq), Blazor Server with Aspire | Sessions with live status, permission requests, questions and changed files. It has no login, so run it on your own machine only. |
| [Worker](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground/worker), a Generic Host console app | A hosted service that follows the live events, and exits with code 1 when its server ends, so that a service manager set to restart on failure can restart it. |
| [AotCli](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground/aotcli), a Native AOT console app | A native executable that inspects a repository. It needs no model. |

![OpenCode HQ: the Needs you queue with a question form and a shell-command permission, beside the sessions list and their status](https://raw.githubusercontent.com/opencode-dotnet/opencode-sdk-dotnet/master/docs/assets/hq-board.png)

**What they can read.** QuickStart and Worker work in the folder you start them from, AotCli in the folder you
name, and HQ in the directory you pick for each session. The agent of OwnTools may use only the program's own tool
and reads no file. HQ also shows this machine's existing OpenCode history. Each app's README has the command that runs it.

## 🔌 Connection modes

| You want… | Use | Who stops the server |
|---|---|---|
| A private server for this app only | `OpenCodeServer.StartAsync()` | The SDK, when you dispose it |
| A server you already run | `new OpenCodeClient(options)` | You |
| The background service the CLI shares with other clients | `OpenCodeServer.DiscoverAsync()` or `EnsureAsync()` | Nobody, unless you call `StopAsync()` |
| The server the OpenCode CLI itself would choose | `OpenCodeServer.ResolveAsync()` | Disposal stops only an owned standalone server. A shared service goes on, also when this call started it |

[Connection modes](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/connection-modes.md) shows each one. For dependency injection, add
`OpenCodeDotNet.Sdk.Extensions` and [call `AddOpenCode`](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/connection-modes.md#-registering-with-dependency-injection).
It registers the client and each of its sub-clients, so a service can ask for `SessionsClient` alone.

## 🧩 API coverage

The SDK covers the HTTP API of the tested OpenCode version, except one deprecated operation that OpenCode's
own clients do not call. [The areas of the API](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md#-how-the-client-is-organised)
are listed with their entry points and guides.

- **Typed requests and responses,** also where OpenCode's API has a union without a discriminator. The SDK has a
  generator of its own because off-the-shelf .NET OpenAPI generators
  [did not represent those unions correctly](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/adr/0003-model-layer-codegen.md).
- **Errors.** A call throws a typed exception by default. With `OpenCodeRequestOptions.NoThrow`, a declared API
  error such as a 404 comes back in the response. Transport failures still throw, and event streams, `Enumerate*Async`
  and a few helpers refuse the option:
  [the limits](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/errors-and-responses.md#-ask-for-the-failure-as-data-instead).
- **WebSocket connections.** Released: terminals, persistent terminals and client-hosted MCP. On `master` and in
  [nightly builds](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md#nightly-builds-github-packages): the browser tunnel, which is newer than version 2.2.2. Only
  from source: the experimental connection for machines.
- **Native AOT and trimming** on .NET 10 and 11: JSON uses `System.Text.Json` source generation and no reflection.
  `AddOpenCode` then needs its
  [overload without `IConfiguration`](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/connection-modes.md#-registering-with-dependency-injection).
- **Search finds paths, not contents.** `FileSystemClient.FindEntriesAsync` ranks file and directory paths by fuzzy
  match; the HTTP API has no search in file contents.

## 🔒 Before you use it for real

- **Who sees your data.** An agent can read the files of its session's folder, and OpenCode loads that folder's
  configuration. What the agent sends, your prompt included, goes to the model's provider.
- **Permissions.** "Change nothing" in a prompt is a request to the model, not a lock.
  [Permission rules](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/requests.md#session-permissions) are the lock.
- **Cost.** One prompt can make many calls to the model, and its provider bills them.
  `client.Sessions.GetTotalCostAsync` gives the total that OpenCode's own programs show, subagents included.
- **Lifetime.** Keep one client for each server instead of one for each call. Give each turn a time limit, as the
  program above does.

## 📚 Documentation

Every C# example in this README and in the guide is compiled in CI, except the few marked as fragments.

| Guide | What it covers |
|---|---|
| [Getting started](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md) | Install, nightly builds, first call, first answer, choosing a model, how the client is organised, and .NET Framework projects |
| [Connection modes](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/connection-modes.md) | The launcher, a server you already run, the background service, pairing, certificates and proxies, and dependency injection |
| [Requests](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/requests.md) | Request records, members that are omitted, null or set, query members, the folder of a call, time limits, permission rules, and a plugin's RPC |
| [Streaming](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/streaming.md) | Live events, permission requests and questions, the end of a turn, reconnecting, and a session's durable log |
| [Terminals](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/terminals.md) | PTY and persistent-PTY sessions over WebSocket |
| [Errors and responses](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/errors-and-responses.md) | Throwing versus `NoThrow`, the typed errors, and transport failures |
| [Pagination](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/pagination.md) | Long lists: page by page, with `Enumerate*Async`, or with its `Pages` |
| [Experimental APIs](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md) | What OpenCode marks as experimental, the `OPENCODE001` and `OPENCODE002` diagnostics, and how to opt in |
| [Versioning and support](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/versioning-and-support.md) | Supported .NET versions, what a version number promises, and costs on older runtimes |

## 🧭 Versions and limits

- **.NET 10, .NET 11 and .NET Framework 4.7.2 or later** are supported and tested. The packages target every .NET
  release that is still in support under [Microsoft's policy](https://dotnet.microsoft.com/platform/support/policy).
- **.NET 8 and .NET 9 get a build warning and are not supported.** They install the `netstandard2.0` asset, as other
  compatible runtimes do. No test runs there, it brings more dependencies, and it misses the optimizations of the newer targets.
- **Version numbers.** A version follows the bump type of the OpenCode release it is built for: a patch there is a patch
  here, a minor a minor, a major a major. This is not strict SemVer.
- **A patch release can break generated types.** When a release moves to a newer OpenCode, the protocol types
  change the way OpenCode changed them, and the [changelog](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/CHANGELOG.md) marks each one as **breaking**.
  The hand-written API breaks only in a major version.
- **Experimental APIs** may change in any release that moves to a newer OpenCode. They are what OpenCode serves or
  names as experimental, and the compiler reports `OPENCODE001` or `OPENCODE002` until
  [you opt in](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md#opting-in).
- **Only the latest release on NuGet.org is supported.** Each
  [GitHub Release](https://github.com/opencode-dotnet/opencode-sdk-dotnet/releases) has the changelog of its version.

### Known issues

- **The live event stream has no replay.** Events published while you are disconnected are lost. A
  subscription queues up to 4,096 selected events; the next one that cannot be queued ends it with
  `OpenCodeEventSubscriberOverflowException`: see
  [recovering after subscriber overflow](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/streaming.md#-recovering-after-subscriber-overflow).
- **A CLI-started server's durable session event stream holds only the sync marker**, because the
  distributed CLI starts its server without event persistence: see
  [a single session's log](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/streaming.md#-a-single-sessions-log).
- **On `net472` and `netstandard2.0`, some memory costs are larger than on modern targets:** see
  [costs on the older assets](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/versioning-and-support.md#costs-on-the-older-assets).
- **A terminal queues frames that nobody reads**, so a slow or absent reader can grow memory: see
  the [terminal lifetime contract](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/terminals.md).

## ✅ Build, test and package status

| Tests | Status | Targets |
|---|---|---|
| Linux | [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster&label=linux%20tests)](https://api.localstackfor.net/redirect/test-results/linux/opencode-dotnet/opencode-sdk-dotnet/master) | `net10.0`, `net11.0` |
| Windows | [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster&label=windows%20tests)](https://api.localstackfor.net/redirect/test-results/windows/opencode-dotnet/opencode-sdk-dotnet/master) | `net472`, `net10.0`, `net11.0` |
| macOS | [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster&label=macos%20tests)](https://api.localstackfor.net/redirect/test-results/macos/opencode-dotnet/opencode-sdk-dotnet/master) | `net10.0`, `net11.0` |
| Published CLI | [![Published CLI check](https://github.com/opencode-dotnet/opencode-sdk-dotnet/actions/workflows/consumer-leg.yml/badge.svg)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/actions/workflows/consumer-leg.yml) | Weekly: the core `net10.0` tests and four playground apps (AotCli, OwnTools, Worker and HQ) against the published `@opencode/cli` release |

| Package | NuGet.org | GitHub Packages |
|---------|-----------|-----------------|
| **OpenCodeDotNet.Sdk** | [![NuGet](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fnuget%2FOpenCodeDotNet.Sdk)](https://www.nuget.org/packages/OpenCodeDotNet.Sdk) | [![GitHub Packages](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fgithub%2Fopencode-dotnet%2FOpenCodeDotNet.Sdk%3Fprerelease%3Dtrue)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/pkgs/nuget/OpenCodeDotNet.Sdk) |
| **OpenCodeDotNet.Sdk.Extensions** | [![NuGet](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fnuget%2FOpenCodeDotNet.Sdk.Extensions)](https://www.nuget.org/packages/OpenCodeDotNet.Sdk.Extensions) | [![GitHub Packages](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fgithub%2Fopencode-dotnet%2FOpenCodeDotNet.Sdk.Extensions%3Fprerelease%3Dtrue)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/pkgs/nuget/OpenCodeDotNet.Sdk.Extensions) |

## 🤝 Help and contributing

- **Questions:** the [guide](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/README.md) first, then the [Q&A discussions](https://github.com/opencode-dotnet/opencode-sdk-dotnet/discussions/categories/q-a).
- **Bugs and ideas:** [SUPPORT.md](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/.github/SUPPORT.md) says which form to use.
- **Vulnerabilities:** privately, as [SECURITY.md](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/.github/SECURITY.md) says. Never in a public issue.
- **Pull requests:** [CONTRIBUTING.md](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/CONTRIBUTING.md) shows the path of a small one.

## Other OpenCode .NET projects

- [OpenCode MCP](https://github.com/opencode-dotnet/opencode-mcp): give OpenCode work from another coding agent.
- [OpenCode for Microsoft Agent Framework](https://github.com/opencode-dotnet/opencode-agents-ai): use OpenCode as an agent in Microsoft Agent Framework.

## License

MIT, see [LICENSE](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/LICENSE). Content derived from OpenCode carries its own notice in
[THIRD-PARTY-NOTICES.md](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/THIRD-PARTY-NOTICES.md).
