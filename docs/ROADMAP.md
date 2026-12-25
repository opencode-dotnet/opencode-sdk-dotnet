# Roadmap

Date: 2026-12-25

What is being built, what comes next, what waits, what is still open, and what is known to be
incomplete. This file is a summary and shrinks as work lands. `../AGENTS.md` routes to the current
architecture and engineering canon; decision records live in `adr/`. The live queue is the
[project board](https://github.com/orgs/opencode-dotnet/projects/1): issues in
[the milestones](https://github.com/opencode-dotnet/opencode-sdk-dotnet/milestones), and draft items
for the internal backlog (`engineering/workflow.md`, Findings).

## Where the SDK is

- **Latest release: 2.2.2**, for opencode **2.6.7**. The CHANGELOG lists what each release changed,
  and `../spec/SNAPSHOT.md` owns the exact pin.
- **Coverage: 212 of the pinned document's 214 operations are callable**: 208 generated operations
  across 27 client families, and four WebSocket connections behind hand-written doors (PTY,
  persistent PTY, client-hosted MCP, browser tunnel). Of the other two, one is the machine link, whose door is
  written and not published yet (under Next). The other is the deprecated `experimental.generate.textLegacy`, which is declined because
  neither of upstream's first-party clients calls it.

## Now

No release work and no larger change is in progress.

## Next

1. `experimental.machine.link`, the last WebSocket connection: an application joins an opencode server as a
   machine and lends its own files to every session, such as documents from a database, without a server
   password. It completes the coverage. The door is written; its package, `OpenCodeDotNet.Sdk.Machines`, waits
   for a last security review before it is published. Whether a machine also runs commands is not decided.

## Alongside

- **Fewer, stronger tests.** Tests that another test already covers are removed, with proof that the
  suite still catches the same defects.
- **Faster CI** ([#967](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/967)).
- **Less memory, more speed, and a check for both.** CI compares the memory of the most frequent
  operations with a recorded baseline, a weekly run compares all of them, and every release is measured
  against the one before. The goal: the SDK allocates nothing beyond the object that the application
  receives. Live events have reached it on .NET 10 and .NET 11, and small answers and long lists of messages
  nearly have. What is still large is the configuration, where about a fifth of the memory on .NET 10 is the
  SDK's own. From here on, the time of a call is measured beside its memory.
- **Two products on top of the SDK**, each in its own repository with its own roadmap:
  [opencode-mcp](https://github.com/opencode-dotnet/opencode-mcp), an MCP server (ADR-0030), and
  [opencode-agents-ai](https://github.com/opencode-dotnet/opencode-agents-ai), a provider for
  Microsoft Agent Framework.

## Later

Nothing here has a date. Additive work waits in milestone
[`1.x`](https://github.com/opencode-dotnet/opencode-sdk-dotnet/milestone/2).

- Retry, telemetry, and hooks for the HTTP pipeline, through the extension points 1.0 fixed
  ([#199](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/199)).
- C# 15 unions as sibling types over the generated records
  ([#200](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/200)). The interfaces and
  carriers stay the representation; existing types are never retrofitted (ADR-0036).
- Live tests for the shared event feed: fan-out, reconnect, and idle
  ([#964](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/964)).
- The playground shows the 2.0.0 features
  ([#961](https://github.com/opencode-dotnet/opencode-sdk-dotnet/issues/961)).
- Smaller native programs: one JSON table per client family instead of one for all, so that a program
  carries only the types that it uses. No change to the public API.
- A Hosting package, if a concrete consumer needs host-owned process lifecycle.
- Remote access beyond the service configuration: remote-address pairing (`opencode pair --remote`),
  and tunnel setup without an installed CLI, which would need an OpenTunnel client.
- Internal: source, tools, tests, and workflows stop citing documentation
  (`engineering/documentation.md`, References), automation for the upstream observation lanes and the
  nightly source-run canary, the operation inventory and assurance ledger, and a contract test for
  every status arm the pinned document declares (ADR-0022).

**Waiting for upstream:**

- Two live proofs of the client-hosted MCP door need a signal that an attached server is registered:
  the model path with stacked connections, and the automatic reattach after a location reload.
- Three restore patches retire when upstream's document carries the detail again: the artifact and
  skill-file `location` query style
  ([anomalyco/opencode#60960](https://github.com/anomalyco/opencode/issues/60960)) and the user-file
  media attachment ([anomalyco/opencode#64246](https://github.com/anomalyco/opencode/issues/64246)).

## Open Questions

- **`experimental.session.log` resume guarantees** — the generated surface exposes `after` as a
  `long?`, following upstream's decode (ADR-0037). Replay mechanics and retention are established and
  carried by canon. What stays open is the wire behaviour nothing upstream pins: no server-level
  test covers this route, so the status a malformed `after` answers, and whether an idle `follow`
  connection survives an intermediary, are settled only by this repository's own live tests.
  Upstream has no production caller that passes `after`, so this SDK is the path's first consumer.
- **OpenAPI projection fidelity** — the pinned document loses detail upstream's implementation
  carries. Three losses are reported and repaired here by the patches in `spec/patches/`: the style
  of the `location` query parameter
  ([anomalyco/opencode#60960](https://github.com/anomalyco/opencode/issues/60960)), media files in
  messages ([#64246](https://github.com/anomalyco/opencode/issues/64246)) and descriptions of
  optional members ([#51174](https://github.com/anomalyco/opencode/issues/51174)). Four more are
  parked for filing at the maintainer's choosing
  (a draft item on the [project board](https://github.com/orgs/opencode-dotnet/projects/1)): the
  document declares no security scheme, the file path of three routes (`fs.read` among them) is a
  bare `*` without a parameter, the socket of a persistent terminal closes with 4404 both for a
  missing terminal and for an unavailable daemon, and its connect route declares a 404 and a 503
  that the handler cannot produce. Findings stay diagnostic and never feed generation or curation
  (ADR-0013).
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
  test and reported upstream.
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
