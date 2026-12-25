# OpenCode SDK for .NET

[![NuGet](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fnuget%2FOpenCodeDotNet.Sdk)](https://www.nuget.org/packages/OpenCodeDotNet.Sdk) [![GitHub Packages](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fgithub%2Fopencode-dotnet%2FOpenCodeDotNet.Sdk%3Fprerelease%3Dtrue)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/pkgs/nuget/OpenCodeDotNet.Sdk) [![CI](https://github.com/opencode-dotnet/opencode-sdk-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/actions/workflows/ci.yml) [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster)](https://api.localstackfor.net/redirect/test-results/linux/opencode-dotnet/opencode-sdk-dotnet/master) [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster)](https://api.localstackfor.net/redirect/test-results/windows/opencode-dotnet/opencode-sdk-dotnet/master) [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster)](https://api.localstackfor.net/redirect/test-results/macos/opencode-dotnet/opencode-sdk-dotnet/master) [![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/LICENSE)

Build .NET applications that use OpenCode to read, write and review code.

Start a local server or connect to one that already runs. Send a prompt, read the answer while the
model writes it, answer permission requests and see which files changed. The SDK is a typed client for
the HTTP API of the [OpenCode](https://github.com/anomalyco/opencode) server, version 2.x.

> **Unofficial.** This project is independent of the [OpenCode](https://opencode.ai) team, which neither
> maintains nor endorses it.

[Getting started](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md) · [Working examples](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground) · [The guide](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/README.md) · [NuGet](https://www.nuget.org/packages/OpenCodeDotNet.Sdk) · [Changelog](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/CHANGELOG.md)

## 📦 Installation

In a console project for .NET 10 or .NET 11 ([other targets](#-versions-and-support)):

```bash
dotnet add package OpenCodeDotNet.Sdk
npm install -g @opencode/cli@2.6.7
```

- **This version of the OpenCode CLI is the one the SDK is built and tested against.** Later versions usually
  work, but are not tested. If you already run a server, you need no CLI: [connect to it](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/connection-modes.md#-a-server-you-already-run).
- **The package is `OpenCodeDotNet.Sdk`, the namespace is `OpenCode.Sdk`.** Another owner has reserved
  the `OpenCode.` prefix on NuGet.org.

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

The SDK stops the server when your program ends. The server is a new process, but it uses the OpenCode
configuration and history of this machine, so the session shows up there.

**Next:** [get your first answer from a model](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md#-your-first-answer),
or run HQ, a dashboard built with this SDK:

![OpenCode HQ: the Needs you queue with a question form and a shell-command permission, beside the sessions list and their status](https://raw.githubusercontent.com/opencode-dotnet/opencode-sdk-dotnet/master/docs/assets/hq-board.png)

## 🧰 What you can build

Five apps in [`playground/`](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground) are ready to run:

| App | What it shows |
|---|---|
| [QuickStart](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground/quickstart), a console app | An answer that prints while the model writes it. Exit code 0 or 1, so you can adapt it to a step of a CI job. |
| [OwnTools](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground/own-tools), a console app | The agent calls a function of the program itself. OpenCode calls this feature experimental. |
| [HQ](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground/hq), Blazor Server with Aspire | Sessions with live status, permission requests, questions and changed files. It has no login, so run it on your own machine only. |
| [Worker](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground/worker), a Generic Host console app | A hosted service that follows the live events, and exits with code 1 when its server ends, so that a service manager restarts it. |
| [AotCli](https://github.com/opencode-dotnet/opencode-sdk-dotnet/tree/master/playground/aotcli), a Native AOT console app | A native executable that inspects a repository. It needs no model. |

**Before you use a real project:** an agent can read the files of its session's folder, and OpenCode loads
that folder's configuration. What the agent sends, your prompt included, goes to the model's provider.

## 🔌 Connection modes

| You want… | Use | Who stops the server |
|---|---|---|
| A private server for this app only | `OpenCodeServer.StartAsync()` | The SDK, when you dispose it |
| A server you already run | `new OpenCodeClient(options)` | You |
| The background service the CLI shares with other clients | `OpenCodeServer.DiscoverAsync()` or `EnsureAsync()` | Nobody, unless you call `StopAsync()` |
| The server the OpenCode CLI itself would choose | `OpenCodeServer.ResolveAsync()` | Disposal stops only a server that this call started |

[Connection modes](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/connection-modes.md) shows each one. For dependency injection, add
`OpenCodeDotNet.Sdk.Extensions` and [call `AddOpenCode`](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/connection-modes.md#-registering-with-dependency-injection).

## 🧭 API coverage

The SDK covers the HTTP API of the tested OpenCode version, except one deprecated operation that OpenCode's
own clients do not call. [The areas of the API](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md#-how-the-client-is-organised)
are listed with their entry points and guides.

- **Typed throughout,** also where OpenCode's API has a union without a discriminator. A call throws
  a typed exception, or returns the error if you ask for that.
- **Four of the five WebSocket connections:** terminals, persistent terminals, client-hosted MCP and the
  browser tunnel. The tunnel is newer than version 2.2.2; with that version you need a
  [nightly build](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md#nightly-builds-github-packages). The fifth, for
  machines, is experimental and available only from source.
- **Native AOT and trimming** on .NET 10 and 11: JSON uses source generation and no reflection.

## 📚 Documentation

Every C# example in this README and in the guide is compiled in CI, except the few marked as fragments.

| Guide | What it covers |
|---|---|
| [Getting started](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/getting-started.md) | Install, first call, first answer, choosing a model, nightly builds |
| [Connection modes](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/connection-modes.md) | Start a server, connect to one, the background service, dependency injection |
| [Requests](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/requests.md) | What you send: omitted, null and set members, the folder of a call, time limits |
| [Streaming](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/streaming.md) | Live events, permission requests and questions, the end of a turn, reconnecting |
| [Terminals](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/terminals.md) | Terminals on the server's machine |
| [Errors and responses](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/errors-and-responses.md) | Typed errors, and how to get them without an exception |
| [Pagination](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/pagination.md) | Long lists of sessions and messages |
| [Experimental APIs](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md) | What OpenCode marks as experimental, and how to opt in |
| [Versioning and support](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/versioning-and-support.md) | Supported .NET versions, and what can break when |

## 📌 Versions and support

- **.NET 10, .NET 11 and .NET Framework 4.7.2 or later** are supported and tested. On other platforms,
  .NET 8 included, NuGet picks the `netstandard2.0` asset: it installs, but it is not tested there.
- **A patch release can break generated types.** When a release moves to a newer OpenCode, the protocol types
  change the way OpenCode changed them, and the [changelog](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/CHANGELOG.md) marks each one as **breaking**.
  The hand-written API breaks only in a major version.
- **Only the latest release on NuGet.org is supported.** Experimental APIs need an opt-in and may change in
  any release that moves to a newer OpenCode.

## ✅ Build, test and package status

| Tests | Status | Targets |
|---|---|---|
| Linux | [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster)](https://api.localstackfor.net/redirect/test-results/linux/opencode-dotnet/opencode-sdk-dotnet/master) | `net10.0`, `net11.0` |
| Windows | [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster)](https://api.localstackfor.net/redirect/test-results/windows/opencode-dotnet/opencode-sdk-dotnet/master) | `net472`, `net10.0`, `net11.0` |
| macOS | [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Fopencode-dotnet%2Fopencode-sdk-dotnet%2Fmaster)](https://api.localstackfor.net/redirect/test-results/macos/opencode-dotnet/opencode-sdk-dotnet/master) | `net10.0`, `net11.0` |
| Published CLI | [![Published CLI check](https://github.com/opencode-dotnet/opencode-sdk-dotnet/actions/workflows/consumer-leg.yml/badge.svg)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/actions/workflows/consumer-leg.yml) | Weekly: the core `net10.0` tests and three playground apps (AotCli, Worker and HQ) against the published `@opencode/cli` release |

| Package | NuGet.org | GitHub Packages |
|---------|-----------|-----------------|
| **OpenCodeDotNet.Sdk** | [![NuGet](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fnuget%2FOpenCodeDotNet.Sdk)](https://www.nuget.org/packages/OpenCodeDotNet.Sdk) | [![GitHub Packages](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fgithub%2Fopencode-dotnet%2FOpenCodeDotNet.Sdk%3Fprerelease%3Dtrue)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/pkgs/nuget/OpenCodeDotNet.Sdk) |
| **OpenCodeDotNet.Sdk.Extensions** | [![NuGet](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fnuget%2FOpenCodeDotNet.Sdk.Extensions)](https://www.nuget.org/packages/OpenCodeDotNet.Sdk.Extensions) | [![GitHub Packages](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fgithub%2Fopencode-dotnet%2FOpenCodeDotNet.Sdk.Extensions%3Fprerelease%3Dtrue)](https://github.com/opencode-dotnet/opencode-sdk-dotnet/pkgs/nuget/OpenCodeDotNet.Sdk.Extensions) |

## Known Issues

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

## 🤝 Help and contributing

- **Questions:** the [guide](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/README.md) first, then the [Q&A discussions](https://github.com/opencode-dotnet/opencode-sdk-dotnet/discussions/categories/q-a).
- **Bugs and ideas:** [SUPPORT.md](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/.github/SUPPORT.md) says which form to use.
- **Vulnerabilities:** privately, as [SECURITY.md](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/.github/SECURITY.md) says. Never in a public issue.
- **Pull requests:** [CONTRIBUTING.md](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/CONTRIBUTING.md) shows the path of a small one.

## Other OpenCode .NET projects

- [OpenCode MCP](https://github.com/opencode-dotnet/opencode-mcp): give OpenCode work from another coding agent.
- [OpenCode Agents AI](https://github.com/opencode-dotnet/opencode-agents-ai): use OpenCode through Microsoft Agent Framework.

## License

MIT, see [LICENSE](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/LICENSE). Content derived from OpenCode carries its own notice in
[THIRD-PARTY-NOTICES.md](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/THIRD-PARTY-NOTICES.md).
