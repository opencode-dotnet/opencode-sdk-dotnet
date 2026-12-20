# Roadmap

Date: 2026-12-20

Operational state: what ships today, what is queued next, what is still open, and what is known to
be incomplete. This file is a summary and shrinks as work lands. `../AGENTS.md` routes to the
current architecture and engineering canon; decision records live in `adr/`. The live operational
queue is the [project board](https://github.com/orgs/opencode-dotnet/projects/1). Its items are
issues in [the milestones](https://github.com/opencode-dotnet/opencode-sdk-dotnet/milestones), one
per release and [`1.x`](https://github.com/opencode-dotnet/opencode-sdk-dotnet/milestone/2) for
deferred work, and draft items for the internal backlog (`engineering/workflow.md`, Findings).

The latest SDK release is **2.1.1**, which pins opencode **2.4.3**; its generated breaks follow
that pin ([2.1.1 protocol changes](../CHANGELOG.md#-protocol-changes)). In **2.0.0**, the shared
event connection ([#902](https://github.com/opencode-dotnet/opencode-sdk-dotnet/pull/902),
[ADR-0041](adr/0041-one-shared-event-feed-per-client.md)) replaces per-enumeration connections with one
background source per root client. Ordinary attempt failures retry indefinitely
and reach connection state instead of ending subscriptions. These hand-written runtime/error-channel
breaks made it a major release, on the opencode **2.3.0** pin already shipped in SDK `1.1.0`
([2.0.0 breaking changes](../CHANGELOG.md#-breaking-changes)).

Separately, milestone [`Next`](https://github.com/opencode-dotnet/opencode-sdk-dotnet/milestone/5)
is the current unversioned first-party parity and fix queue, not a promise that every item ships in
the next release.

## Status

**Released; 214 of the pinned document's 217 operations are callable.** The callable surface is generated from an
accepted OpenAPI snapshot and rides one hand-written transport runtime.

- **Protocol pin** — generation reads an accepted snapshot of upstream's OpenAPI document taken at
  a release tag, never a live branch, and refreshes are receipt-governed (ADR-0020).
  `../spec/SNAPSHOT.md` owns the exact commit and the refresh procedure.
- **Coverage** — 211 generated operations across 27 client families, plus three of the five
  WebSocket connections, which hand-written doors cover: the PTY and persistent-PTY sessions and the
  experimental client-hosted MCP connection. That is 214 of the pinned document's 217 operations and
  214 of its 216 non-deprecated ones. The deprecated legacy text generation
  (`experimental.generate.textLegacy`) is declined: neither of upstream's first-party clients calls
  it. The other two WebSocket connections are transport-owned and the SDK offers no door for them
  yet: the experimental machine link (`experimental.machine.link`, new at opencode 2.4.0) and the
  experimental browser tunnel (`experimental.browser.tunnel`, new at opencode 2.4.3), whose
  single-use ticket comes from the browser plugin's `tunnel.ticket` RPC for a browser attached to a
  session. Their doors come next, once SDK `2.2.0`'s NuGet publication is verified (draft items on
  the [project board](https://github.com/orgs/opencode-dotnet/projects/1)). Two live proofs of the
  client-hosted MCP door wait for an upstream attach-registration signal: the model path with
  stacked connections, and the automatic reattach after a location reload (a draft item on the
  [project board](https://github.com/orgs/opencode-dotnet/projects/1)). One-shot calls, server-sent
  event streams (the global bus and the per-session log), PTY and persistent-PTY WebSocket sessions,
  cursor pagination, typed errors with `NoThrow`, and the standalone launcher
  (`OpenCodeServer.StartAsync`) are landed.
- **Assurance** — the suite runs on `net10.0` and `net11.0` across Linux, Windows, and macOS,
  plus `net472` on Windows, the fullest leg; `engineering/quality-gates.md` owns the gate a
  change must pass before it is called done.
- **Terminal lifetime** — consumer cancellation, send deadlines, local viewport ordering, and shared
  cleanup are implemented. `architecture/client-runtime.md` and ADR-0023 own the contract.
- **Upstream refreshes** — the accepted pin follows upstream's release tags, now `v2.6.5`, with no
  compatibility layer between them, and the CHANGELOG lists what each refresh changes. Three restore
  patches apply: the artifact and skill-file `location` query style
  ([anomalyco/opencode#60960](https://github.com/anomalyco/opencode/issues/60960)) and the user-file
  media attachment ([anomalyco/opencode#64246](https://github.com/anomalyco/opencode/issues/64246)).
  Upstream's `v2.6.5` document still links the SSE payloads, so their patch stays retired
  ([#56](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/56)). CI checks generated
  output and tests the pin on Windows (`net472`, `net10.0`, `net11.0`) and Linux and macOS
  (`net10.0`, `net11.0`). The refresh procedure separately verifies the receipt.
- **Upstream 2.x** — the upstream team launched the 2.x line publicly on 2026-09-26. It ships as
  the `@opencode/cli` npm package, the one this SDK pins and its guides install; the 1.x line
  continues beside it as `opencode-ai` (`1.18.33` on 2026-09-28), and upstream's GitHub Releases page
  still lists 1.x releases. The pin tracks upstream 2.x release tags and is refreshed under receipt
  right before a release, not between releases. The accepted protocol identity is owned by `../spec/SNAPSHOT.md`.
- **Packages** — the two packages publish as `OpenCodeDotNet.Sdk` and
  `OpenCodeDotNet.Sdk.Extensions`; their assembly and namespace names are unchanged
  ([package boundary](architecture/platform-and-packaging.md#packages)). They pack at the next version
  declared by `../Directory.Build.props`. Nightly publication follows the
  [publication policy](architecture/platform-and-packaging.md#repository-and-versioning), and
  `2.1.1`, the latest release, is on NuGet.org, owned by
  `OpenCode.NET` and pushed through the manual lane over Trusted Publishing. The ids carry
  `OpenCodeDotNet` because nuget.org reserves the `OpenCode.` prefix for an unrelated owner. The
  earlier ids, `OpenCodeAI.Sdk` and `OpenCodeAI.Sdk.Extensions`, receive no further versions.

## Road to 1.0

`1.0.0`, `1.0.1`, `1.1.0`, `2.0.0`, `2.0.1`, `2.1.0`, and `2.1.1` are released; milestones `1.0` and `1.0.1` are closed. The workstreams
below record the road to 1.0; step 6's release rehearsal is the release check.
Milestone `1.x` holds deferred additive work; deferred internal work is the board's internal
backlog. The current release and parity/fix queue are identified above.

1. **Support policy.** The MCP server's repository (ADR-0030), the target-framework policy
   (ADR-0002), and the end of the .NET 5–7 promise
   ([#51](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/51)). **Complete.**
2. **Target-framework transition.** `net11.0` is targeted; `net8.0` and `net9.0` are not, and
   `global.json` pins GA SDK `11.0.100` with prereleases disabled. The matrix covers packages,
   tests, CI legs, the public API check, and the docs; no non-preview package is built on a pre-GA
   SDK (one exception, `1.0.0`: step 8). A consumer whose target falls back to the `netstandard2.0`
   asset on an unsupported runtime gets a build warning. It ships in `0.9.0-preview.10`. Launcher
   parity work rides the same workstream (ADR-0032): on Linux and macOS the launcher places its
   server in a session of its own and ends it on upstream's ladder (a SIGTERM to the process group
   before the SIGKILL); on Windows it places its server in a kill-on-close job, passes it only its
   standard handles, reads its output through overlapped pipes, and ends it on upstream's taskkill
   ladder. `OpenCodeServer.Exited`
   ([#174](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/174)) reports how a
   standalone server ended — exit code, signal, or unknown, as upstream's `exited` does — on every
   target and OS. **Landed.** Exit: build `netstandard2.0`, `net472`, `net10.0`, and `net11.0` package
   assets; tests execute on `net10.0`/`net11.0` and on `net472` on Windows
   ([target policy](architecture/platform-and-packaging.md#target-frameworks),
   [gate](engineering/quality-gates.md#completion-gate)).
3. **Maintainability review.** A time-boxed, read-only review limited to what feeds the freeze:
   a pass over the public API baseline
   ([#183](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/183)), the terminal receive
   queue under slow, absent and burst consumers
   ([#184](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/184)), and the canon's
   consistency, with the ADR trim
   ([#182](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/182)). The other review
   areas follow `1.0.0` (a draft item on the [project board](https://github.com/orgs/opencode-dotnet/projects/1)).
   Exit: one triaged finding list. **Complete.**
4. **API review.** The public namespaces stay `OpenCode.Sdk` and `OpenCode.Sdk.Models`, internal
   types live in `OpenCode.Sdk.Internal`, and the folders are vertical slices. The package,
   test-roster, and Native AOT gates are in CI
   ([#51](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/51)). **Complete.** The
   parked handle questions are additive and wait in milestone `1.x`. The client-hosted MCP door
   ([#529](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/529)) is landed: an
   application hosts its own tools for the server over the experimental client-MCP WebSocket. It
   adds public surface without breaking any; it is not the MCP server of the parallel tracks.
   Exit: every surface question is decided.
5. **Extension points.** Decided without new code: retry, telemetry, and hooks land additively
   after `1.0.0` under the two rules in
   [the client runtime's construction section](architecture/client-runtime.md#construction-and-transport-ownership),
   and no current declaration blocks them
   ([#501](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/501)). The public
   network-timeout option with unbounded long polls
   ([#175](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/175)) and the event bus's
   upstream-parity reconnect with its configurable idle window
   ([#176](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/176)) have landed. Exit:
   no planned capability needs a breaking construction change. The surface then freezes.
6. **1.0 performance gate.** The benchmark coverage reviewed and extended with representative
   scenarios ([#185](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/185)), then a
   baseline run of the full suite, both before the freeze. The baseline's costs split three ways: a
   cost a public signature fixes is decided with the API review, before the surface freezes; an
   internal allocation that changes no public API is fixed before the release candidate, including
   the generated union readers of ADR-0039
   ([#739](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/739)); every other cost
   becomes an issue in milestone `1.x`. The release candidate is the commit `1.0.0` is built from;
   no `1.0.0-rc.N` package is published. A generator baseline and the suite's allocation sweep on
   that commit close the gate, together with a release rehearsal: the exact `1.0.0` packages built
   locally, inspected, and run by the playground apps from a local feed. The suite's full run follows
   on the same commit before any `1.x` performance work merges
   ([#796](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/796)). Exit: a reviewed
   sweep with no unexplained regression in the shipped packages, and a clean rehearsal.
7. **Playground and documentation.** Done. `playground/` holds four apps modeled on
   [dotnet-aspire-for-localstack's playground](https://github.com/localstack-dotnet/dotnet-aspire-for-localstack/tree/master/playground):
   `QuickStart`, `Hq` (a small OpenCode HQ on Blazor Server and Aspire, with its screens explaining
   their own SDK calls), `Worker`, and `AotCli`
   ([#503](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/503)). They teach the SDK
   and show that a real product can be built on it; each runs with only the `opencode` CLI
   installed, the consumer leg runs them, and the guides link to them. The Sandbox is gone. A guard
   compiles the README's and the guides' C# snippets
   ([#388](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/388)).
8. **`1.0.0`** ([#187](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/187)). `1.0.0`
   is built on the go-live .NET 11 release-candidate SDK, a one-time exception the maintainer made
   to ADR-0002's GA-SDK rule; `1.0.1` is built on the GA SDK
   ([#172](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/172)) and moves the pin to
   opencode `2.2.6`.
   Exit: `1.0.0` on NuGet.org, the `OpenCodeAI.*` popularity moved to `OpenCodeDotNet.*`, the
   README's rename notice gone, and milestone `1.x` ordered with its first items assigned.

## Parallel tracks

These are parallel workstreams alongside the current release and deferred-work queues.

- **MCP server** in its own repository (ADR-0030), a thin adapter over the published SDK. The
  namespace decision keeps the public namespaces, so code against the SDK can start.
- **The internal backlog** holds the work deferred from `1.0.0` as draft items on the
  [project board](https://github.com/orgs/opencode-dotnet/projects/1), and a lane takes an item
  early when it is idle and the item conflicts with nothing:
  - the maintainability areas the 1.0 review leaves, test categorization among them;
  - references that point one way: a few hundred lines in source, tools, tests, and workflows still
    cite documentation, against `engineering/documentation.md`;
  - operations: automation for the upstream observation lanes and the nightly source-run canary,
    the remaining Restore-patch retirement, the operation inventory and assurance ledger, a
    contract test for every status arm the pinned document declares (ADR-0022), larger CI runners,
    and a publish-lane diet. A quarantine lane is not planned: a flaky test is fixed at its root
    cause
    ([#217](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/217)).

## After 1.0

- Retry, telemetry, and hooks themselves, added through the extension points `1.0.0` fixes
  ([#199](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/199)).
- C# 15 unions as sibling types over the generated records, for consumers on C# 15
  ([#200](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/200)). The interfaces and
  carriers stay the representation; existing types are never retrofitted (ADR-0036).
- A Hosting package, if a concrete consumer — the MCP server or a first external host — needs
  host-owned process lifecycle.
- Research: remote access beyond service configuration. `OpenCodeServiceConfiguration`
  ([#213](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/213)) reads and changes the
  background service's config through typed `service get`, `set`, and `unset` operations.
  Sets and unsets stop the service except turning the disabled flag off or unsetting it.
  `DisableRemoteAsync` turns remote access off; `EnableRemoteAsync` runs the installed
  `opencode service set remote true` for OpenTunnel setup, then reads and returns the selected
  config's route. The SDK does not yet offer remote-address pairing (`opencode pair --remote`) or
  tunnel setup without an installed CLI; the latter would need an OpenTunnel client integration.

## Open Questions

- **`experimental.session.log` resume guarantees** — the generated surface exposes `after` as a
  `long?`, following upstream's decode (ADR-0037). Replay mechanics and retention are established and
  carried by canon. What stays open is the wire behaviour nothing upstream pins: no server-level
  test covers this route, so the status a malformed `after` answers, and whether an idle `follow`
  connection survives an intermediary, are settled only by this repository's own live tests.
  Upstream has no production caller that passes `after`, so this SDK is the path's first consumer.
- **OpenAPI projection fidelity** — the pinned document loses detail upstream's implementation
  carries. Confirmed losses are reported upstream
  ([anomalyco/opencode#44911](https://github.com/anomalyco/opencode/issues/44911); the restoring
  [PR #45182](https://github.com/anomalyco/opencode/pull/45182) closed unmerged on 2026-09-26);
  further candidates are parked for filing at the maintainer's choosing
  (a draft item on the [project board](https://github.com/orgs/opencode-dotnet/projects/1)) — a missing security-scheme declaration, 25 lost `Config.Info` descriptions, an undeclared header
  value, a numeric range and a file path both invisible behind bare strings, a WebSocket close code
  overloaded across two causes, and two declared arms the handler cannot produce. Findings stay
  diagnostic and never feed generation or curation (ADR-0013).
- **Release notes** — each release's notes are its CHANGELOG section; whether that flow needs more
  than a copy into the GitHub Release is open.
- **The generator's remaining binding-locality extractions** — parked until a generator change
  needs them.

## Known Gaps

- **An opencode server on Windows can die inside its native file watcher.** `@parcel/watcher` 2.5.1
  crashes the server process when a directory it watches natively is written to while
  subscriptions to it are being released and re-created, which the server does per location for
  the skills directories of every `.claude`, `.agents`, and `.opencode` root it discovers between a
  location and the drive root. A caller sees `OpenCodeTransportException`, not an SDK fault. The
  test fixtures are hermetic against it (`engineering/testing-style.md`); a consumer's server is
  not. The defect is
  [parcel-bundler/watcher#262](https://github.com/parcel-bundler/watcher/issues/262), where the
  standalone reproducer from this repository's investigation is on record.
- **The downlevel Unix arm of the background-service door is compiled, not run.** Discovery's
  one-time copy of an older hashed registration and Ensure's persistent-terminal handoff sidecar,
  which carries a terminal-adoption ticket, are created exclusively at mode `0600`: `net8.0` and
  later set the mode at creation through `FileStreamOptions.UnixCreateMode`, while `net472` and
  `netstandard2.0` have no such API and apply it through Polyfill's `File.SetUnixFileMode`, which
  spawns `chmod` after the create, and a failed `chmod` removes the file and fails the create. The
  stop door's Unix signal rungs and the contender spawn are `DllImport`s
  on that asset, where the `LibraryImport` generator the modern targets use is unavailable
  (ADR-0026, ADR-0027). The registration copy is a convenience the daemon's own registration
  supersedes and the ticket carries its own expiry; the population of that arm is Mono on Unix
  (`net472` is Windows-only), and no CI leg runs the combination, so it is recorded rather than
  tested; the README's Known Issues carries the consumer-facing sentence. Reopens if a supported
  target ever needs that arm.
- **A pid reused before `StopAsync` runs is indistinguishable from a wedged daemon.** The
  registration names a pid and no process start time, so a daemon that died and whose pid the
  operating system handed to an unrelated process before a stop ran looks, to the file, like the
  registered service still there. The identity token (ADR-0026) closes the window from the stop's
  first look to its last signal — the upstream client compares registration fields only — and the
  residual before it is upstream's too. Recorded, not solved; the registration file's write time
  could bound it if it ever matters.
- **Durable session-log replay cannot be enabled on any distributed CLI build.** `events.persist`
  is a server-library option: the `opencode` serve command declares no flag for it, bridges no
  environment variable to it, and reads no configuration key for it, so a replay from a CLI-started
  server is one `log.synced` marker whose sequence advanced with no durable events before it
  (confirmed at the pin). The SDK is faithful to the route — the
  gap is upstream capability — and consumers are told in the README's Known Issues and the
  streaming guide. Reversal trigger:
  `tests/OpenCode.Sdk.Tests/Sessions/SessionLogCliProfileLiveTests.cs`; when it fails, upstream
  began persisting by default and the guide, the README, and the canon sentence in
  `docs/architecture/client-runtime.md`'s server-sent-events section all change together.
- **A half-open session log is not detected.** Once open, `experimental.session.log` stays live until caller
  cancellation, server completion, or failure, so a follow-mode log whose peer is gone without
  closing hangs a consumer that supplied no cancellation of its own; ordinary resets, server exits,
  and killed processes already surface at once. Upstream writes no keepalive on that route, whose
  follow mode is silent by design while a session is idle, so no idle window can tell a quiet log
  from a dead one. The event bus is not affected: it reconnects after its idle window without a
  byte, 45 seconds by default.
- **Live tests are serialized by one mutex within a host:** every live class that shares a server carries the `ServerProcess` key, and the classes whose
  assertions ride a wall-clock bound run keyless `[NotInParallel]`, so a host's live tests run one
  at a time. The part of that serial tail a key could shorten measured under 30 s of a Windows
  run, whose critical path is the build, so it is not queued. Bounded parallelism
  (`ParallelLimiter`) would also need the simulated drive controller demultiplexed by session.
- **Small cleanups queued for their next natural touch** — the generator still inlines the dot-segment refusal into every
  route builder instead of calling the shared policy (a large but purely mechanical generated
  diff); the `form` group's curation reason is written in the future tense where every sibling
  states present fact; the `MedianNanoseconds` benchmark column breaks the other columns'
  abbreviation convention; and the public API baseline renders `typeof(X)` attribute arguments as
  `typeof(X?)`
  on interfaces whose members are mostly nullable — a PublicApiGenerator artifact of the
  compiler's nullable-context compression, harmless and stable, to be normalized in the baseline
  test and reported upstream
  (a draft item on the [project board](https://github.com/orgs/opencode-dotnet/projects/1)).
- **Three one-off test failures were seen once each and never reproduced.** No runner named a test
  and re-runs of the same binaries were green, so this is a measurement gap rather than a known
  defect: run the gates with `--report-trx --report-trx-filename <unique>` so a recurrence names it.
- **CodeQL analyses C# without a build.** Code scanning runs on default setup, which extracts C#
  in `build-mode: none`. That leaves the database under CodeQL's own confidence thresholds — 83% of
  calls resolve to a target against a threshold of 85%, and 89% of expressions carry a known type
  against the same 85% — which its guidance attributes partly to generated source, and this
  repository commits a large generated surface. No alert is open, so the gap is possible false
  negatives rather than a known defect. Closing it means retiring default setup for an advanced
  `codeql.yml` that builds: full type resolution, bought with a workflow whose failure would stop
  scanning silently rather than loudly
  (a draft item on the [project board](https://github.com/orgs/opencode-dotnet/projects/1)).
- **`BuildOs`/`BuildArch` in `Directory.Build.props`** need their values adapted to opencode's
  release-asset naming when the binary-download need lands. `BuildOs == 'windows'` already adds the
  net472 test targets, and opencode's assets use the same `windows` name.
- **The launcher's descendant-termination proof has a platform boundary.** The startup-tree tests
  prove the direct child exits immediately and the grandchild terminates inside a ten-second bound
  on every target framework on Windows (`taskkill /T`) and on the modern ones on Linux and macOS. On Linux
  and macOS a failed start ends the server's process group rather than its tree (ADR-0032), and
  that behavior is established only by the three-OS CI run, never by a Windows-local suite. On
  Unix the observed grandchild is not a child of the test process, so its exit is visible only
  once the adopting parent reaps it: an environment without a reaping PID 1 fails that bound with
  the process still recorded as a zombie.
