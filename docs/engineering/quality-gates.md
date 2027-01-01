# Engineering Quality Gates

Date: 2027-01-02

Canonical quality policy for product code, generated output, repository tooling, tests, analyzers,
performance evidence, and completion claims.

## Assurance posture

The repository is defensive and fail-closed by default. Guard public preconditions and local
representability, assert internal invariants, and fail loudly rather than guess. Do not turn that
posture into a second validator for server-owned OpenAPI constraints; the runtime boundary is
canonical in `../architecture/protocol-and-generation.md` and ADR-0014.

Assurance intensity follows blast radius:

1. Shipped SDK runtime receives the strongest transport, materialization, multi-TFM, and behavioral
   evidence.
2. Committed generated output is protected by reviewed diffs, the analyzer wall, regeneration,
   public-API locks, and contract tests.
3. Repository tooling internals receive targeted evidence for their actual consumers and known
   lossy seams. Every additional mechanism must name a consumer or a concrete failure it prevents.

The testing posture is deliberately strict: observation-based gates, deterministic tests, fakes
only for published contracts, TUnit on Microsoft.Testing.Platform, real-process integration where
the process boundary is the product, and three-OS launcher acceptance. A flaky test is fixed at its
root cause. It is never retried, given a wider bound, or quarantined.

## Analyzer policy

The analyzer wall is fail-closed and final. Build owns compiler, SDK CA, third-party analyzer,
source-generator, and build-enforceable IDE diagnostics; the warning-level style formatter owns
Roslyn rules classified `EnforceOnBuild.Never` plus deterministic import organization. Do not
relitigate or broadly weaken either side to make a change pass. Redundant rules are deliberate where
their coverage differs or supplies defense in depth. When a rule misfires on valid code, use a
narrowly scoped per-rule arbitration comment that names the winning rule or contract; never roll
back the policy globally. `.editorconfig` contains the established pattern. A suppression of any
kind follows the suppression policy in `slop-review.md`.

- A rule that cannot fire here but still costs build time is switched off compilation-wide in the
  repository-root `.globalconfig`, with the same winner-naming reason and a removal trigger. A
  file-scoped `.editorconfig` severity hides the diagnostic, but the analyzer still runs: Roslyn
  skips an analyzer only when all its diagnostics are off for the whole compilation.
- `LangVersion=15.0` and `AnalysisLevel=11.0` are deliberate numeric pins. Never replace either
  with `latest`.
- C# 15 on net472 is unsupported by the platform documentation but deliberate repository practice,
  enabled by source polyfills. Future language changes move the numeric pin intentionally.
- `GenerateDocumentationFile=true` is load-bearing because CLI builds do not report IDE0005
  consistently without it. Keep the adjacent guard comment in `Directory.Build.props`.
- Analyzer package currency is manual. Since SDK 9, the build does not warn reliably when the
  pinned NetAnalyzers package falls behind the SDK; deliberate analyzer-package updates own that
  comparison explicitly.
- Repository-wide analyzer packages inherit into every project, and global warning escalation has
  no `WarningsNotAsErrors` escape. The few project `NoWarn` rows apply equally to build and format,
  so build mechanically owns enabled warning/error diagnostics from every third-party analyzer.
- MSBuild task warnings escalate too (`MSBuildTreatWarningsAsErrors`): `TreatWarningsAsErrors`
  reaches only the compiler, so a warning a target or task raises, such as SourceLink's missing
  commit, would otherwise pass. Pack steps name the two package projects, because a whole-solution
  pack reaches the web playground's non-packable warning.
- Product code uses `ConfigureAwait(false)`, triple-enforced by CA2007, MA0004 in `Always` mode,
  and VSTHRD111. Tests are exempt from all three rules.
- `CA1502` attributes local functions declared in top-level statements to the compiler-generated
  `Main`, so a top-level `Program.cs` accumulates every mode's dispatch complexity onto one
  method. Split the dispatch into a named class instead of arbitrating the rule;
  `tests/OpenCode.Sdk.ServiceFixture/ServiceFixtureRunner.cs` records the precedent.

Internal research, 2026-08-08, "Analyzer & .editorconfig policy: claim verification + community
survey", records the claim verification, community comparison, and rule arbitration behind
this policy.

## Completion gate

"Builds" and "works" are different claims. A change is complete when the CI of its merge commit on
`master` is green: the lint job and the three operating-system legs run every step of the full gate
listed below. Which changes skip those jobs, and what a merge requires, are in `workflow.md`.

A merge-group run may reuse the latest successful `ci.yml` pull-request run and its latest
attempt's successful `CI result` only with recorded proof of the exact same tree. The group has
two parents, its second parent is still the queued PR's head, and that PR targets `master`.
The attempt's unique, unexpired `tested-tree-<run_attempt>` artifact must record the group's tree
and the same base tree its diff uses, and have been created within that attempt's successful
`Changes` job window. The decision is built and run from the merge group's base commit, in a
separate worktree outside the workspace, with the base's own `global.json`, so a PR is judged by
the base's tool and the base's rules, never its own. The PR's changes from its merge base must not
touch `.github/`, matched case-insensitively, because the workflow that gathers the facts and calls
the judge always comes from the group's tree; review covers a workflow change, as for any required
check.
In practice, a PR whose base has not moved since its green run and which does not touch `.github/`
avoids the second run of its selected jobs. Any missing, malformed or uncertain fact, or a failed
reuse job, means the normal path-selected CI runs. `Changes` must still succeed; the reuse branch of
`CI result` accepts only a merge group with all four heavy jobs skipped.

`CliHomeGuardTests` flags new `DOTNET_CLI_HOME` string literals in tracked C# test sources
for isolation review.

Before a pull request opens, run the local check from the repository root. It catches failures
before they cost a CI run. A current handoff may add scope-specific checks but cannot weaken it.

1. The static steps: slopwatch, the Release build and both format passes, exactly as the full gate
   below runs them, and the clone gate (`verify-clones`, below).
2. The whole `OpenCode.Sdk.Tools.Tests` project except its `NativeAot` category; its repository
   guards and registries read every file, so a narrow filter misses them.
3. The test project of every product area the change touches, on every target framework the host
   builds, except the `ServiceElection` and `NativeAot` categories: `OpenCode.Sdk.Tests` for
   `src/OpenCode.Sdk/`, `tests/OpenCode.Sdk.Tests/` and `tests/Shared/`; `OpenCode.Sdk.Extensions.Tests`
   for `src/OpenCode.Sdk.Extensions/`; `OpenCode.Sdk.Machines.Tests` for `src/OpenCode.Sdk.Machines/`; all, and `OpenCode.Sdk.Tools.Tests` again, for a change to
   `Directory.Build.*`, `Directory.Packages.props`, `global.json` or `dotnet-tools.json`.
4. The `ServiceElection` pass when the change touches the background service or its election, and
   the `NativeAot` pass when it touches packaging, trimming or publishing.
5. The generator checks below, for a protocol, generator, curation or generated-output change.

```bash
dotnet test --project "$PWD/tests/OpenCode.Sdk.Tools.Tests/OpenCode.Sdk.Tools.Tests.csproj" --configuration Release --no-build -- --treenode-filter "/*/*/*/*[Category!=NativeAot]"
dotnet test --project "$PWD/tests/OpenCode.Sdk.Tests/OpenCode.Sdk.Tests.csproj" --configuration Release --no-build -- --treenode-filter "/*/*/*/*[(Category!=ServiceElection)&(Category!=NativeAot)]"
```

The `Packaging` category marks the Tools tests that pack the products and build packed consumers.
They need the solution built first, which this check and every gate do, so they stay in the run
above. A run over a bare test-project build, such as a dispatched task's verification, excludes
both packing categories: `/*/*/*/*[(Category!=Packaging)&(Category!=NativeAot)]`.

The full gate runs locally only when a handoff asks for it or a CI failure needs reproducing. Any
local test run, check or gate, runs on an otherwise idle machine: several real-process tests have
wall-clock bounds, and a concurrent build, package install or second gate on the same machine can
turn them red without any change to the code. A red result is recorded before any rerun.

A change limited to Markdown, `LICENSE`, and the files under `.github/` other than build inputs
(workflows, issue and pull request templates) needs no local check; CI still runs the gates that
read Markdown on a change that touches Markdown (`workflow.md`).

A fresh clone or worktree is prepared once before its first local check or gate, with the Bun the
pin's `packageManager` names (`external/opencode/package.json`) first on `PATH`, for the install and
for every run after it. `dotnet tool restore` makes the repository's local tools, slopwatch among
them, available:

```bash
dotnet tool restore
git submodule update --init --depth 1 external/opencode
(cd external/opencode && bun install --frozen-lockfile --ignore-scripts)
(cd tools/jscpd && bun install --frozen-lockfile --ignore-scripts)
```

The last line installs the clone detector: `verify-clones` and the Tools clone tests run it.

The pinned server's file search (`fs.find`) runs ripgrep, so a local check puts the version that
upstream pins (`external/opencode/packages/core/src/ripgrep/release.ts`) first on `PATH`. Upstream's
resolver takes the first `rg` on `PATH` and otherwise downloads that version (`binary.ts` beside
it). CI places the exact version first on `PATH`, each archive checked against its SHA-256 digest, so the server never downloads it:
`.github/actions/setup-pinned-server/action.yml` owns the version and the digests. Without an `rg`
on `PATH`, `FileSystemClientLiveTests` fails with HTTP 500 from `fs.find`.

`OpenCode.Sdk.Tests` checks all three before test discovery
(`tests/OpenCode.Sdk.Tests/Harness/PinnedServerPrerequisites.cs`): a missing checkout, a missing
install, or another
Bun refuses the module with one error that names each missing piece and the command that fixes it.
It refuses a run filtered to tests that start no server too: every gate and CI leg prepares the
checkout, so an unprepared one is named before it costs a run.

One exception is explicit: `OPENCODE_SDK_TESTS_BUN_MISMATCH=allow` lets a gate host whose only Bun
is another version run on it. The maintainer's rule is one Bun per machine, so a local gate host runs
its one Bun with this switch until the pin's `packageManager` names that version, and its result is
local evidence only. The switch is set per command, never as a default, and CI never sets it
(`CiPinnedBunTests`): `setup-pinned-server` installs and verifies the exact pin, so CI is the
exact-pin authority. Such a host departs from
the pin twice: its install and its gate both run on its own Bun. The frozen lockfile keeps the
installed dependency tree identical to the pin's; the Bun that runs the server is what differs. The
variable allows only a different version: a missing Bun, checkout or install is still refused, and
any other value of the variable is refused with the one it takes. Each module that runs off the pin
writes one line naming both versions, which the TRX keeps and `--output Detailed` shows, and results
from such a host state the off-pin Bun.

```bash
dotnet tool run slopwatch analyze --exclude ".scratchpad/**,external/**" --fail-on warning
dotnet build --configuration Release
dotnet format whitespace --verify-no-changes --no-restore
dotnet format style --verify-no-changes --no-restore --severity warn
dotnet test --configuration Release --no-build -- --treenode-filter "/*/*/*/*[(Category!=ServiceElection)&(Category!=NativeAot)]"
dotnet test --project "$PWD/tests/OpenCode.Sdk.Tests/OpenCode.Sdk.Tests.csproj" --configuration Release --no-build --max-parallel-test-modules 1 -- --treenode-filter "/*/*/*/*[Category=ServiceElection]"
dotnet test --project "$PWD/tests/OpenCode.Sdk.Tools.Tests/OpenCode.Sdk.Tools.Tests.csproj" --configuration Release --no-build --max-parallel-test-modules 1 -- --treenode-filter "/*/*/*/*[Category=NativeAot]"
```

The project path is absolute, as in CI. The pinned SDK, `11.0.100`, resolves a relative
`--project` path, file or directory, the same way for a project with more than one target framework
and no `-f`.

Changes to the protocol, `spec/`, generator, curation, or generated output also run:

```bash
dotnet run --file tools/opencode-tool.cs -- --help
dotnet run --file tools/opencode-tool.cs -- generate --verify
dotnet run --file tools/opencode-tool.cs -- refresh-spec --verify
```

The last one compares `spec/` with its receipt and with the initialized `external/opencode` checkout. It
refuses a source-watch entry that the receipt does not record.

Verify generates and formats in a staging mirror of the repository root in the temp directory, never modifying the working tree.
Stale output is reported with exit 1 and fixed by running `generate`.
A staging-context difference that changes bytes shows as stale output, never as a silent pass.

A current development handoff may require the Unix direct-invocation smoke
`./tools/opencode-tool.cs --help` in addition to the cross-platform form above.

Slopwatch excludes local scratch work and checked-out upstream submodules because neither is
repository-authored product surface. A failed, skipped, weakened, or unrun gate must be reported
honestly.

Agent sessions also get Slopwatch's verdict while they edit. A Claude Code `PostToolUse` hook in
`.claude/settings.json` and an opencode plugin in `.opencode/plugins/slopwatch-gate.ts` both run
the manifest's Slopwatch in `--hook` mode after every file edit, and hand its report to the model.
That report covers every uncommitted change, so an earlier violation keeps reappearing until it is
fixed. Neither one blocks the edit or replaces the gate above.

The build is the semantic analyzer wall: compiler diagnostics, build-enforceable IDE rules, SDK CA
rules, third-party analyzers, and source-generator diagnostics run there for every target
compilation. The local gate builds with the wall on. CI runs it once, in the lint job's Linux
build, which sets `IncludeNet472Tests` so the Windows-only net472 test targets are analyzed too;
the three OS legs build with `RunAnalyzers=false`. Every OS compiles the same LF-normalized
sources for the same targets, apart from those net472 test targets, which are the only
OS-conditioned setting that reaches a compilation, and analyzers were three quarters of each leg's
build.
The whitespace pass separately retains UTF-8, LF, final-newline, trailing-whitespace, and
syntax-whitespace enforcement. The warning-level style pass retains deterministic import
organization and every configured Roslyn style error, including rules classified
`EnforceOnBuild.Never`, without rerunning the SDK CA and third-party analyzer set. It deliberately
uses no diagnostic allow-list so future warning/error style rules remain covered automatically.
Repository generation is a separate mutating path: after writing generated source, it deliberately
runs project-scoped full format over only generator-owned paths. That canonicalization step is not
the solution-wide CI lint gate this split optimizes.

CI runs the main test pass with a measured number of test modules at once per runner: four on
Windows and Linux, three on macOS (`test-modules` in the `ci.yml` matrix).
Microsoft.Testing.Platform overlaps test modules up to the processor count by default, and each
`OpenCode.Sdk.Tests` host starts its own pinned servers, so the cap fixes the measured overlap
instead of following the runner's core count. Measured on 2026-09-27: four shortens the pass on
Windows and Linux and leaves the tests with a wall-clock bound their margin. On macOS a fourth
module saves almost nothing, so it stays at three.

The local gate on a workstation needs no cap. A verdict never rides the clock (`testing-style.md`);
a test whose hang guard a loaded host can still reach — a real server's own bound, a `[Timeout]`
measured in seconds — carries the keyless `[NotInParallel]`
(`tests/OpenCode.Sdk.Tests/Harness/ParallelConstraintKeys.cs`).

On Windows, CI sets `OPENCODE_SDK_TESTS_RUN_ROOT`, `TEMP` and `TMP` to directories under
`runner.temp` before the test passes. The hosted runner's OS disk (C:) holds the default run roots
(the machine-wide application data root) and the user's temp directory. It stalls writes while the
owned servers write their state, and every test waiting on such a server stretches with it (#466,
measured on 2026-10-24). `runner.temp` is on the runner's local temp disk (D:), and it lies outside
the repository and the user profile, so `TestRunRootLocation` accepts it (`testing-style.md`).
Beside the sampling-gap detector, which sees only stalls of the test host itself, CI samples
machine-wide counters once a second through the Windows main pass: per-disk write and read latency,
queue and idle time, the processor queue and CPU, available memory and paging. They go to
`test-results/resource-samples.csv` in the uploaded test artifacts, so a stretch in a run can be
matched to the disk or the CPU. The sampler never fails the job: one that doesn't start is logged
and the tests run without it, and its stop step ends only its own process tree.

The suite runs in three passes, locally and in CI. The main pass runs every test except two
categories. The background-service election classes carry the `ServiceElection` category
(`tests/Shared/TestCategories.cs`) and run in a pass of their own, one host at a time, after every
other test. A ten-caller election starts some twenty to thirty-four source-run servers, and a timed
test in another host that ran in those seconds missed its bound: on Windows and macOS every such
failure lined up with an election in another host, and no run without that overlap failed. The
packed-consumer native AOT tests carry the `NativeAot` category (same file) and run in a pass of
their own after that: publishing the consumer runs one ILC compile that loads every core of the
runner for about a minute, which the timing-sensitive launcher tests cannot run beside, and the
pass publishes once and shares the result across its tests. TUnit's parallel keys order tests
inside one host only, so no key can keep another host's election or compile away; a pass of its own
can. Every CI pass after the first runs even when an earlier pass failed (not after a failed build
or a cancelled run), so the test report and the badge count every pass, and the later passes leave
TUnit's HTML report upload to the first, whose artifact names they would repeat.

Each CI test pass is asserted against the committed `tests/test-roster.json`: the
`verify-test-roster` tool command fails the job unless every module the roster lists for the pass
and the runner's OS has a TRX in the pass's results directory that executed at least one test, with
no unexpected or duplicate modules. The roster is deliberately explicit rather than derived — it
cannot shrink together with the coverage it guards — so adding or removing a test project or a test
target framework updates it in the same change.

Every CI test pass runs under a 25-minute session `--timeout`, about four times the slowest
measured module (`OpenCode.Sdk.Tests` on net472 on Windows, under six minutes), so a hung module
fails inside its step instead of at the job timeout. That timeout runs inside the test host, and a
hang that stops the host's own timer stops it too. So each test step also carries
`timeout-minutes: 35`, which the runner enforces from outside the host: a hung pass fails its step
within 35 minutes, before the merge queue's 60-minute check timeout drops the pull request.

A test host that runs for 15 minutes is taken as hung. Microsoft.Testing.Platform's hang-dump
extension (`--hangdump --hangdump-timeout 15m --hangdump-type Mini`), whose controller is a process
of its own, then lists the tests still running, writes a mini dump of the host into the pass's
results directory, which the job uploads, and ends the host. A normal module takes under ten
minutes. An expired session exits with code 7 and keeps the TRX of the rows that finished, but it
doesn't name the rows still in flight. When the main pass fails, the job also writes that pass's
test listing to `test-results/main/listed-tests.txt`, and the rows in flight are among those listed
but not recorded.

## Clone gate

Each scope's jscpd run is bounded to 10 minutes and fails the gate naming the scope if exceeded;
cancelling the tool cancels that run.

The detector ignores using directives and three anchored argument-guard lines: the one-field
constructor assignment `_name = name ?? throw new ArgumentNullException(nameof(name));`,
`ArgumentNullException.ThrowIfNull(name);` and `ArgumentException.ThrowIfNullOrWhiteSpace(name);`.
They carry no logic, so a guard prelude alone is never a clone, while a duplicated body around it
still is. jscpd skips an ignore pattern it cannot compile (it rejects backreferences) without
failing, so the detector's tests prove that each pattern takes effect in a real run. A baseline
entry that matches no clone fails the gate like a new clone does.

The lint job runs `dotnet run --file tools/opencode-tool.cs -- verify-clones`: the pinned jscpd in
`tools/jscpd/`, installed with the machine's Bun from its own lockfile, at a 50-token minimum over four
scopes. Hand-written `src/`, `tools/` and `tests/` are gated against the committed baselines in
`tools/jscpd/`: a clone a baseline does not hold fails the job, `tools/` also fails above 3%
duplicated lines, and `tests/` above 3%. The tests ceiling is the measurement plus 0.25 points,
rounded up to the next 0.5%, and it only ever falls: a change that removes test clones lowers it
to that value when it is lower than the current ceiling. Generated output is
reported, not gated. The generator's manifest decides which `src/` files are generated, so the split
needs no path convention. A failure names each new clone with its
two `file:line` ranges and its size in tokens, and the job keeps the jscpd reports as an artifact. Locally the same command runs from the
repository root once `bun install --frozen-lockfile --ignore-scripts` has run in `tools/jscpd/`, and the
local check above runs it.

`verify-clones --update-baseline` rewrites the baselines, mechanically. A pull request whose baseline
gains a fingerprint or a higher count accounts for each gain in its body, the same way a new
suppression is called out. A duplicate that existed before and that the change only moved, renamed
or re-tokened maps to the old fingerprint it replaces, with the fragments' locations before and
after. Any other gain is a new clone: the body names the reason it stays and the change that will
remove it. A shrinking baseline needs no reason.

## Package compatibility

The lint job packs every package with validation on for every code pull request, and the release
workflow's pack is the final check. Cross-asset validation checks compatible target frameworks even
without a baseline. From `1.0.1`, the same packs also compare against the previous published
release, named by `PackageValidationBaselineVersion` in `Directory.Build.props`; the previews and
`1.0.0` had no baseline. Suppressions answer the current baseline only: the change that moves
`PackageValidationBaselineVersion` to a new release removes every suppression that release already
shipped, and a project with none keeps no `CompatibilitySuppressions.xml`. The Tools suppression
test enforces ADR-0034: patch and minor steps accept
a generated-type break only when the pin differs from the baseline release's pin, read from
`spec/receipt.json` at the baseline tag, and refuse it when the pin is unchanged; a hand-written
break needs a major, a major accepts any baseline break, and cross-asset suppressions are never
accepted. The local gate does not pack with validation:
the packed-consumer fixture turns it off, so this check never needs nuget.org locally.

## Distributed-build consumer leg

Every gate above exercises the server built from the pinned commit: the `external/opencode`
submodule, run from source under bun. `.github/workflows/consumer-leg.yml` runs the same suite
against the build upstream actually publishes for that pin - `npm install -g @opencode/cli` at the
version named by the identity table in [`spec/SNAPSHOT.md`](../../spec/SNAPSHOT.md) - on
`ubuntu-24.04` and `windows-latest`. It converts "built from the pinned commit" into "tested
against the distributed build", and it is the only mechanism that notices an operation upstream
removed from a published build without anyone looking.

The mechanism is one environment variable, not a second harness. `OPENCODE_SDK_TESTS_SERVER_COMMAND`
(`|`-separated, for example `opencode|serve`) replaces the command the exact-pin fixture starts and
changes nothing else: the same hermetic boundary (`testing-style.md`), the same seeded
repository-owned RPC plugin, the same launcher-owned readiness and teardown, the same retained
logs. The executable is resolved by the
shipped launcher from `PATH` (with `PATHEXT`, which is what starts an npm `.cmd` shim), so the lane
also re-proves that resolution on every run. The job therefore installs the build, asserts
`opencode --version`, and runs the whole `OpenCode.Sdk.Tests` project on `net10.0` and the
playground apps as a consumer runs them: AotCli publishes natively and inspects a scratch
repository, the server takes over the tool that OwnTools serves (without a model, so no agent calls
it), Worker starts its server through the launcher's default command and stops with exit code 1 when
it ends, and HQ's board, read through headless Chrome, shows a session seeded on an
isolated server. A run whose summary is missing, or whose executed-test count
falls under the job's floor, fails on the count, because an empty run must not read as a pass.

Bun, the pinned ripgrep, and the pinned server's dependencies come from the shared composite action
`.github/actions/setup-pinned-server`, which CI uses too: this lane still runs the simulated-server
fixtures from source, and the two lanes must not drift. The background-service fixtures are also
always the pinned source: the managed service behind the discovery, stop, and Ensure-reuse live
tests starts the submodule CLI's `serve --service`, the Ensure live tests' forwarding shim runs the
submodule CLI, and neither takes the command override, so those proofs hold for the pinned commit
on this lane. The one exception is deliberate: an Ensure live test reads the override, starts the
distributed build through `EnsureAsync` on its release channel under isolated roots, proves the
election against the published CLI, and ends it through `StopAsync`; without the override it
records that it belongs to this lane.

It is `workflow_dispatch` (with an input that overrides the pinned version, for trying a candidate
build) plus weekly, and a red weekly run opens an issue. It is deliberately not a pull-request gate: it
downloads a platform CLI build per run and depends on the npm registry being reachable. Two moments
need a dispatched run with the version input left empty, so that it tests the pin. The run tests the
commit it is dispatched from:
- after a pin refresh merges, dispatch it from `master`; a red run is a finding, recorded before
  other work lands on the new pin;
- before a NuGet.org release, dispatch it from a ref at the commit the release packs, and check
  that the run's commit is the release's `commit` input; the release waits for that run to be green.

Claim discipline follows it. "Tested against the distributed build" is true only of a version this
lane has actually run; for every other published build the honest claim remains "built from the
same upstream commit this SDK pins".

## Performance

Performance is a standing concern weighted by artifact. Shipped hot paths target speed and zero
avoidable allocation; tooling also avoids obvious redundant parsing, copying, buffering, and
enumeration. Do not speculate: performance claims are settled by benchmarks in
`tests/OpenCode.Sdk.Performance.Tests` with `MemoryDiagnoser` enabled.

Performance changes carry exact before/after evidence. Intentional contract costs, such as raw body
retention on API errors, are not disguised as optimization opportunities.

The permanent suite reports exact allocated bytes (not rounded KiB) beside each case's wire bytes,
item count, payload bytes per item, allocated bytes per item, and allocation amplification
(`allocated / wire`), and exports the full BenchmarkDotNet JSON; a claim quotes those columns, not a
rounded `KB`. Each benchmark class owns one operation family and decomposes it as a component ladder
(complete operation, pipeline without materialization, generated adapter, source-generated
materialization) over wire-shaped fixtures whose sizes scale from the common case to very large, so
a regression attributes to a component rather than merely registering end to end.
A request-side class, whose operation's response is a small acknowledgement, decomposes as request
serialization plus the complete operation, and its wire figures describe the request body:
response-side rungs would measure a near-empty response, and their allocation-to-wire figures would
be denominated in request bytes. Every
`GlobalSetup` refuses a fixture that does not materialize the generated type it claims to measure.
A cold-start class (its own `RunStrategy.ColdStart` job, one fresh process per launch) checks its
fixture after the measured call, since setup must not warm the path, and reports first-use time
only: BenchmarkDotNet measures allocation in a later, warm invocation.
Benchmark cadence follows scope. An increment-level check is targeted and cheap: filter to the
component ladders the change touches and run `--job short` (`--job Dry` first when fixtures or
benchmark code changed); its exact allocation columns are the before/after comparison, and its
timings are indicative only — never quoted as evidence. The full suite under the default job runs
as milestone evidence when an arc of work completes, from a clean copy outside the repository
(BenchmarkDotNet locates the project by name from the solution root and refuses duplicate copies
such as scratch clones). Whatever the tier, before/after runs stay within one environment, and
allocation is the primary comparison. The performance project adds a net472 target on Windows, where
it runs; elsewhere `IncludeNet472Tests` adds it for a build that only compiles;
net472 numbers come from the `--runtimes` net472 leg of the canonical invocation below, never from
net10 or source-equivalent probes.
Benchmarks run on the host's own power plan; a host that needs a stable plan for a measurement
window sets it itself.

The CI benchmark readiness guard runs SDK-only `--job Dry` steps in the parallel `benchmark-sdk`
matrix: net10.0 and net11.0 on Linux, and net472 on Windows. Each job builds only the performance
project and its references, using the pinned SDK. A separate `benchmark-generator-stage` job runs
each `GeneratorStageBenchmarks` case twice: once under the command line's Dry job and once under
the class's own `[SimpleJob(RuntimeMoniker.Net11_0)]` default-strategy job, without `--runtimes`;
`GeneratorRunBenchmarks` never runs in CI. Each SDK Dry step and the stage step has a
20-minute timeout. The `net10` leg also runs the cold-start invocation below once, with the same
timeout. The benchmark process returns non-zero for no summaries, zero expected cases in
any summary, any validation error, failed build, missing report, unsuccessful report or missing
result statistics, failing the step without log scraping. Both jobs upload their benchmark artifacts
even after failure.

**The allocation gate.** What the SDK allocates is compared with
`tests/OpenCode.Sdk.Performance.Tests/allocation-baseline.txt`: one line per runtime and case, with the
bytes and the tolerance in percent (never less than 16 bytes). Its numbers come from CI's machines.
`check-allocations` fails a case above its tolerance, and also one clearly below it, so that a saving
is recorded and cannot be lost again. A measured case without a line fails. Time is never judged in CI.
Three checks use it or stand beside it:

- **On each change** the `benchmark-sdk` legs measure the eighteen frequent operations that `ci.yml`
  names, with `--job short`, because a Dry run's single call counts the warm-up. They compare only the
  number of cases (`--expect-cases`), so one case that takes another's place does not show there.
- **Weekly** `weekly-allocations.yml` measures every SDK case and compares the names: a recorded case
  that was not measured fails. A red run opens an issue, or adds a
  comment to the one that is still open.
- **Before each release** the full suite runs for the release commit and for the release before it, on
  one machine, and the comparison of allocation and time is read before the release is published.

To record new numbers, download the run's artifact and write it, once per runtime; then commit the file
and give the reason in the pull request. A new case starts with a tolerance of 2%.

```bash
gh run download <run-id> --name benchmark-sdk-<leg>-<pull request number> --dir .benchmarks/ci
dotnet run --file tools/opencode-tool.cs -- check-allocations .benchmarks/ci/ci-sdk-<leg>-allocations --write
```

**A wider tolerance needs a proof.** That a row is red is no reason to widen it. Show first that its number
moves without a change: measure one commit on several machines. Then record the median of these machines with the
old tolerance, and widen only when that is not enough. Write here what moves the number and what the row can no
longer find. Without that proof the red row stands, and its cause is still to be found.

`SharedEventFeed/EightSubscribersAsync` has 11% on .NET 10 and .NET 11. What moves it is the array of each
subscriber's queue, which grows while the subscriber is slow: at most 133 KB for the eight queues of the large
fixture and 9 KB for those of the small one. On .NET Framework its 40% switches the row off in practice: a
subscriber that waits still allocates there, and the speed of the machine decides how often it waits. The rows
with one subscriber guard the event path on every runtime.

`ClientMcpToolCall/CallToolAsync [text-256k]` has 100% on .NET 10 and .NET 11, because the shared pool
there keeps arrays for each thread: a pool thread that joins during the measurement makes its own nine,
1.08 MB together, which is 0.5 to 1.1 KB per call. The row guards only that the cost does not grow with
the answer, which would add at least 256 KB per call; `text-100` guards the fixed cost of a call at 2 to 3%.

**The counter of .NET Framework is not exact.** It gives each thread its memory in blocks of 8 KB and counts
whole blocks, also the end of a block that no object used. Where two threads allocate in turns or side by side, the
timing decides how much stays unused, and the number moves without a change. .NET 10 and .NET 11 count exactly.
Two rows are recorded with that in mind, both on .NET Framework only:

- `SessionLogStream/ReadLogSuspendingAsync [created-2048-x64]` has 10%. Each of its events holds a text of about
  4 KB, which often does not fit into what is left of a block. One commit gave 458,620 to 502,445 bytes on six
  machines, and a longer series on another commit up to 521,156 on one machine; with all its work on one thread
  the row gave the same number twice.
  The row can no longer find an increase of up to 71 KB (1.1 KB per event) or a saving of up to 69 KB. The same
  row on .NET 10 and .NET 11 and its other inputs on .NET Framework keep their 2%.
- `RpcEvent/ReadTypedAsync [large-x256]` keeps 2% around the median of six machines, which gave 4,370,929 to
  4,474,600 bytes for one commit. Here the cause is inferred: the SDK's reader and the caller always run on two
  threads, so the row cannot be measured on one.

The SDK guard selects changes under `src/`, `tools/OpenCode.Sdk.Tools/`, `spec/` and the performance
project, plus `tools/curation.json`, `tools/generation-profile.txt`, the shared `BenchmarkExitPolicy.cs`,
`GeneratorPeakMemoryPolicy.cs`, `tests/Directory.Build.props`, `Directory.Build.props`,
`Directory.Build.targets`, `Directory.Packages.props`, `global.json`, `nuget.config` and the CI
workflow itself. The stage job selects changes under `tools/`, `tests/OpenCode.Sdk.Tools.Tests/`,
the performance project or `spec/` (including `tools/curation.json`), plus
`tests/Shared/BenchmarkExitPolicy.cs`, `tests/Shared/GeneratorPeakMemoryPolicy.cs`,
`tests/Directory.Build.props`, `Directory.Build.props`, `Directory.Build.targets`,
`Directory.Packages.props`, `global.json`, `nuget.config` and the CI workflow itself, not `src/` alone.
Push runs always select both guards. `CI result` requires the SDK matrix and the stage job to succeed
when selected and to be skipped otherwise; invalid classification, failure or cancellation fails
the aggregate.

The canonical comparable run, and the comparison it feeds:

```bash
dotnet run --project tests/OpenCode.Sdk.Performance.Tests -c Release -f net11.0 -- --filter 'OpenCode.Sdk.Performance.Tests.Benchmarks.*' --runtimes net10.0 net472 net11.0 --artifacts .benchmarks/<run-name>
dotnet run --file tools/opencode-tool.cs -- compare-benchmarks .benchmarks/<before-run> .benchmarks/<after-run> --output .benchmarks/<comparison>.csv
```

The generator's own benchmarks (`OpenCode.Sdk.Performance.Tests.Generator`) measure the repository
tool, which targets `net11.0` only, so they run as a separate invocation; the SDK filter above keeps
them out of the `net10.0` and `net472` legs, whose targets do not compile them. Their run rows rewrite
the repository's generated tree, so they refuse to start unless the tree is clean and
`OPENCODE_SDK_BENCHMARKS_REWRITE_TREE=allow` is set: run them in a disposable clone, never in a
working checkout.

```bash
OPENCODE_SDK_BENCHMARKS_REWRITE_TREE=allow dotnet run --project tests/OpenCode.Sdk.Performance.Tests -c Release -f net11.0 -- --filter 'OpenCode.Sdk.Performance.Tests.Generator.*' --artifacts .benchmarks/<run-name>-generator
```

The generator invocation passes no `--runtimes`, because each generator class declares its own job
(the stage rows `.NET 11.0`, the run rows the Monitoring job), so every case runs once; `--runtimes`
there would add a second, default-strategy job to every class. For the SDK suite, `--runtimes` is
load-bearing: it labels each case's leg with the runtime name (`.NET 10.0`, `.NET 11.0`,
`.NET Framework 4.7.2`) in the exports, and `compare-benchmarks` joins
the two runs on exactly (case, runtime). A run launched without it is labelled by its job name
(`DefaultJob`) instead and joins nothing against the archived runs — the comparison then fails
naming both label sets, but only after the run's hours are already spent. An increment-level check
narrows `--filter` and adds `--job short`. `--artifacts` names the run's folder in the git-ignored
`.benchmarks/` store; `compare-benchmarks` reads each folder's `results/*-report-full.json`, so
those exports are the part of a run that must be preserved.

The generator classes also report the benchmark process's peak working set, read after the measured
iterations: a whole-process high-water mark that includes the class's setup, BenchmarkDotNet's engine
and the warm-up, not a stage's own cost. It is compared by hand with the same row of another run, never
quoted as what a stage needs, and the comparison tool does not carry it. An unreadable or non-positive
value produces no metric, never a reported 0.

The `dotnet format` subprocess's own cost is measured outside BenchmarkDotNet by
`tools/measure-format.ps1`, which is Windows-only. In a disposable clone it runs `generate --verify`
five times, finds the run's `dotnet-format` descendant and that process's own descendants (Roslyn's
BuildHost among them), and reports each one's peak working set and CPU time, polled as fast as one
process snapshot allows. Every figure is a lower bound read up to one poll interval before the process
exits, and the report's last-read gap approximates that interval; BuildHost, read only a few times in
its short life, gives a weak one. The script exits non-zero when it finds no format process.

The cold-start classes (`OpenCode.Sdk.Performance.Tests.ColdStart`) declare their own
`RunStrategy.ColdStart` job pinned to .NET 10 and run as a separate invocation with neither `--job` nor `--runtimes`,
either of which would add a second job to every class; CI runs that invocation once, on the `net10`
leg. Because the job names its runtime, its rows carry the `.NET 10.0` label; rows measured before
2026-11-15, when the job followed the host, carry the job's name, so a comparison across that date
joins no cold-start case and needs a before-run re-measured on a current tree.

```bash
dotnet run --project tests/OpenCode.Sdk.Performance.Tests -c Release -f net11.0 -- --filter 'OpenCode.Sdk.Performance.Tests.ColdStart.*' --artifacts .benchmarks/<run-name>-coldstart
```

`compare-benchmarks` fails the comparison without writing a CSV when either run contains a failed
(NA) case (`Statistics` is null), naming each NA case rather than refusing it as missing memory
diagnostics. The reader still refuses a case with statistics but no memory diagnostics;
a zero median remains valid but carries
no usable timing. Reader refusals take precedence, followed by zero overlap, then NA diagnostics.
Before its table it prints each run's BenchmarkDotNet version, host and jobs, and it warns when a
matched case's wire figures differ; a fixture change of equal size goes unseen. It refuses neither:
a person reading the comparison judges them.
