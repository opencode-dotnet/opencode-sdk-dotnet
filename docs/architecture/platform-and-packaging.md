# Platform and Packaging Architecture

Date: 2026-12-23

Canonical current rules for target frameworks, package boundaries, repository shape, versioning,
distribution, dependencies, and licensing.

## Target frameworks

The package matrix follows Microsoft's support lifecycle: every modern .NET version Microsoft
supports, plus `net472` and `netstandard2.0` (ADR-0002). It is:

```text
netstandard2.0;net472;net10.0;net11.0
```

A version joins at its first go-live release candidate and leaves no later than its end of
support; a non-preview package is built only on a GA SDK. `global.json` pins the GA .NET 11 SDK.
`Directory.Build.props` holds every target-framework literal:
`DefaultTargetFramework` (the LTS release), `LatestTargetFramework` (on which the tools, the service
fixture and the performance project's host build), `AllTargetFrameworks` for the packages,
and `TestTargetFrameworks` for the test projects, which add `net472` on Windows.

A consumer whose target framework resolves to the `netstandard2.0` asset on a runtime the packages
do not target — .NET Core below the default target, .NET Framework below 4.7.2 — gets a build
warning from a generated `buildTransitive` target in that asset's folder; empty placeholders in the
folders of the shipped targets keep their consumers silent, and
`SuppressTfmSupportBuildWarnings` silences it, as the runtime's own packages do. A consumer on any
other `netstandard2.0` platform gets the asset without a warning.

`net472` owns .NET Framework-specific compile and runtime behavior. `netstandard2.0` is the broad
compatibility bridge and has no runtime of its own; net472 legs proxy its downlevel behavior. It is
a compatibility asset, not a supported runtime: a consumer on another runtime can install it, but
support and testing cover the targeted runtimes only.

Every asset of a package exposes the same public API, held to that package's one reviewed baseline:
a test reads each shipped asset from the build output and compares it. The reviewed differences are
the trimming and native AOT annotations (`RequiresUnreferencedCode`, `RequiresDynamicCode`) and the
`Experimental` marks, which are public attributes on .NET only; the `netstandard2.0` and `net472`
assets carry internal copies, so their members render without them. Any other difference fails the
test.

Modern C# on downlevel targets is deliberate and supported inside this repository by the private,
source-only Polyfill package. Exact package versions belong to `Directory.Packages.props`, not this
document. A polyfilled member whose downlevel behaviour is a hazard is banned in
`BannedSymbols.txt`, which names its replacement. `CancellationTokenSource.CancelAsync` is one: below
.NET 8 it spins the calling worker until a queued `Cancel` starts, and concurrent callers stall the
thread pool, so product and test code cancel through the internal `CancelOnWorkerAsync`.
The src-only `BannedSymbols.Clock.txt` enforces clock injection
([client-runtime.md](client-runtime.md)).

### Gaps on `net472` and `netstandard2.0`

When an API is missing there, the order is: code that all targets share, then Polyfill, then an
`#if`, then code of our own. A missing API starts the search and does not end it. A gap may stay
open only with a row in this table, which says what was tried and what closing it would take. Every
dependency refresh reads the table again (`../engineering/workflow.md`).

| Gap | What a user sees | What was tried |
|---|---|---|
| Terminals, client-hosted MCP and the browser tunnel do not use the caller's `HttpHandler` | Its proxy, credentials, cookies and client certificates have no effect on them, and code in front of it does not run. **Its certificate callback is not asked: they connect to every server that the system trusts, and send the password** | The caller sets all of it up on a socket of its own through `WebSocketFactory`, as with upstream's clients. Copying the handler's settings works for all but the callback and code in front, and was dropped: a handler that works by half misleads. .NET Framework has no certificate callback on a socket, but `ServicePointManager.ServerCertificateValidationCallback` is asked, for the whole process |
| On .NET 9 and earlier, a refused WebSocket upgrade has no HTTP status | A missing terminal and a wrong password look the same, except in the text of the inner exception | `ClientWebSocket.HttpStatusCode` exists there, but the `netstandard2.0` asset cannot see it. On .NET Framework the status comes from the `WebException` inside |
| Closes with 1012, 1013 and 1014 on .NET Framework | A socket fault instead of the code and the reason | A filter in front of the native component works and would take about 220 lines, not built ([#943](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/943)) |
| A closed loopback port is not reported as refused | An ordinary call says "did not answer", and later | `HttpClientHandler` gives no access to the socket. The discovery probe connects once by itself first; on every call that would be a second mechanism |
| `HttpClient` cannot be given a connection | The browser tunnel's handler opens a port on `127.0.0.1` for each target, which other programs on the machine can reach until it is disposed | A proxy inside the handler: .NET Framework skips it for `localhost`. `Docker.DotNet.Enhanced.LegacyHttp` sends bodies with blocking writes |
| Files for the owner alone get their mode after they are created | Nothing on Windows; only Mono on Unix takes this path | Polyfill's `SetUnixFileMode`; no supported runtime needs more |

[client-runtime.md](client-runtime.md) owns the exact behavior of each. What only costs more memory
there is in the [guide](../guide/versioning-and-support.md#costs-on-the-older-assets).

### WebSocket support

`ClientWebSocket` backs the PTY session door (`client-runtime.md`). It resolves on
`netstandard2.0` and on `net472` from the platform's own reference set, so **no package reference
is added for it** on any target — the dependency rule below is satisfied without a new dependency.

`net472` is the constrained leg: its `ClientWebSocket` is a thin wrapper over the operating
system's WebSocket stack and therefore requires **Windows 8 / Windows Server 2012 or later**. A
PTY session on an older Windows fails at connect rather than degrading. CI's Windows leg covers
that target.

Two separate API vintages shape the downlevel legs, and conflating them would misdate both:

- The `Memory`-based receive and send overloads arrived with .NET Core 2.1 and are absent from
  `netstandard2.0` and `net472`, so those legs use the `ArraySegment` overloads. This is a
  buffer-shape difference only.
- `ClientWebSocketOptions.CollectHttpResponseDetails` and `ClientWebSocket.HttpStatusCode` — the
  pair that recovers a refused upgrade's HTTP status — are .NET 7 and later. On .NET Framework the
  status comes from the response of the `WebException` inside the `WebSocketException`; the
  `netstandard2.0` asset on .NET reports a failed upgrade without it (`client-runtime.md`).
- Terminal upgrades use `OpenCodeClientOptions.HttpHandler` on `net10.0` and `net11.0` through
  `ConnectAsync(Uri, HttpMessageInvoker, CancellationToken)`. `net472` and `netstandard2.0` lack
  that overload and keep the socket's own transport; HTTP and event streams still use the handler.

## Packages

- `OpenCode.Sdk` is the core typed client, and the local server launcher ships inside it
  (ADR-0001).
- `OpenCode.Sdk.Extensions` owns dependency-injection registration. DI dependencies do not enter the
  core package.
- `OpenCode.Sdk.Machines` holds the machine link (`experimental.machine.link`). It is a package of its own
  because .NET has no Ed25519 on any target: the link needs a cryptography library, and only its users
  should carry one. It compiles the SDK's WebSocket core (`Internal/Terminal/` and what that needs) from the
  same source files, because the core is internal and the two packages must not depend on each other's exact
  version. A change to one of these files, listed in its project file, builds and tests both packages.
  CI packs and validates it, but no workflow publishes it before its last security review.
- The names above are assembly and namespace names. The published package ids are
  `OpenCodeDotNet.Sdk`, `OpenCodeDotNet.Sdk.Extensions` and `OpenCodeDotNet.Sdk.Machines`, because nuget.org reserves the
  `OpenCode.` prefix for an unrelated owner. Each packable project states its own `PackageId`, and
  a project reference packs as a dependency on the referenced project's package id; the
  assemblies, the public namespaces, and therefore consumer source are unaffected by the ids. The
  manual publish lane takes the commit to pack as a required input, refuses a commit that `master`
  does not contain, and reads every id back from the packages before any push. The earlier ids,
  `OpenCodeAI.Sdk` and `OpenCodeAI.Sdk.Extensions`, receive no further versions.
- Exact package references and dependency versions are read from project files and
  `Directory.Packages.props`. Documentation records policy, not a second version inventory.
- A future package is added only for a real distribution boundary; repository layout alone does
  not justify another artifact.

## Dependencies

- Terminal sessions and event subscriptions use `System.Threading.Channels` for their internal queues. The
  SDK declares that bridge package directly for `net472` and `netstandard2.0`; modern targets
  use the inbox implementation. Channel types are not part of the public SDK API.
- The pipeline's progress window, event attempt/retry timing and monotonic connection duration,
  and the launcher's early-end drain run on `TimeProvider`, so a
  test can run either bound on a clock it moves itself. The SDK declares
  `Microsoft.Bcl.TimeProvider` for `net472` and `netstandard2.0`; modern targets use the inbox
  type. `TimeProvider` is not part of the public SDK API.
- `OpenCode.Sdk.Machines` takes `BouncyCastle.Cryptography` for Ed25519 and X25519 on every target, and for
  AES-GCM on `net472` and `netstandard2.0`; modern targets use the inbox `AesGcm`. It takes
  `Microsoft.Extensions.FileProviders.Abstractions` because `IFileProvider` is on its public surface.

- Declare explicitly every package this repository's source uses directly, that appears on a
  public surface, or that is version-pinned for behavior; trust the transitive graph otherwise.
- Downlevel bridge packages (`System.Memory`, `System.Buffers`, `System.Collections.Immutable`,
  `Microsoft.Bcl.*`) are conditioned to the target frameworks that need them; modern targets use
  the inbox APIs. `System.Text.Json` is one of them: modern targets use the runtime's copy, and a
  package reference on a modern target comes back only as a recorded exception, for a fix shipped
  only as a package patch.
- A new shipped dependency is a maintainer decision recorded with its consumer; no package is
  added for a capability no scheduled work consumes.

## Repository and versioning

The MCP server will live in a sibling repository of the `opencode-dotnet` organization and consume the
SDK as a published package; it will remain a thin adapter over the SDK (ADR-0030).

`OpenCode.Sdk`, `OpenCode.Sdk.Extensions` and `OpenCode.Sdk.Machines` version in lockstep: one version
source stamps them all, every release ships all that are published, and the other two depend on the SDK release they ship
with through an ordinary NuGet dependency (ADR-0006). Package versions do not align with upstream opencode. The
MCP server versions on its own in its repository.

The release policy is publication to GitHub Packages on every merge that changes more than
`LICENSE`, and a manual pipeline for NuGet.org.

From `1.0.0`, the SDK follows the bump type of the upstream release it pins (ADR-0034): an upstream
patch is an SDK patch, an upstream minor an SDK minor, and an upstream major an SDK major. The SDK's
own fixes and additions are a patch, and a hand-written break needs a major. The maintainer may
override either way by judgement, recorded in the release's CHANGELOG. Package validation against
the previous release holds the line: a generated-type break, as the generated manifest identifies
it, is accepted in a release that moves the pin and listed as **breaking** under protocol changes;
a patch or minor that keeps the pin refuses it, while a major accepts any baseline break.
A pin refresh follows the changes in upstream's OpenAPI document in the accepted snapshot
(ADR-0020): the generated surface makes no backward-compatibility promise of its own and carries no
compatibility shims, for existing experimental operations as for the rest. Package validation
(ADR-0034), the CHANGELOG's breaking list, the hand-written surface's rules and the handle-placement
exception still apply.
A family upstream marks experimental carries `[Experimental]` and may change in any release that
moves the pin.
A refresh-driven change to a family's handle-client placement, its per-id surface (ADR-0019), needs
a major while every other generated-type break follows the pin; review enforces this exception
because the suppression classifier cannot distinguish placement changes from other generated breaks.

## Licensing

Repository packages use the MIT license and ship it through `PackageLicenseFile`. Project and pack
files own the mechanical packaging configuration.
