# Testing Style — authoring tests

Date: 2026-12-23

Binding authorship style for every test in this repository. `quality-gates.md` owns the
current assurance posture and completion gates; operational build-out state belongs in
`../ROADMAP.md`. This document governs how tests are written inside that architecture and
applies `coding-style.md` to test code - test infrastructure is code and follows every rule
there. For the statics rule, a client, session, terminal or other seam that a test helper receives
as an argument counts as an injected seam.

## 1. A test protects the product

A test protects product behaviour or a failure that happened. If nobody can name what would
break unnoticed without it, do not write it, and delete it where it exists.

Prove every change, but do not keep every proof as a test. A new test stays only when it catches a
real defect that nothing else catches: not the compiler, an analyzer, a guard, an approved snapshot
or another test. "No new test" is a valid result when the pull request says how the change was
proven. When a test is needed:

- extend an existing test, or add a case to it, before writing a new one;
- test a behaviour at one layer, the cheapest one that shows the defect.

The last test for a distinct failure in one of these always stays, unless another enforced check shows
the same failure:

- the public API and the wire contract;
- secrets;
- process behaviour, cancellation and the release of resources;
- a refusal of the generator, because `generate --verify` accepts whatever today's generator writes;
- rare data that a consumer can receive, such as an unknown enum value or union case.

Keep a test that alone catches a product regression, whichever folder it lives in. Test a helper
directly only if it can silently give a wrong result, such as a gate that could pass without
checking anything, or has done so before. Otherwise the tests that use the helper fail when it
breaks.
`TestInfrastructureBudgetTests` caps the lines under `Harness/`, `Support/` and `Shared/`. A pull
request that raises the ceiling gives the reason.

Tests must not persist changes to user or machine environment variables, registry settings,
global tools or user certificates. Keep the existing .NET CLI home. A fresh profile can make
`dotnet` register its tools directory in the Windows user `PATH` even after the directory is
deleted. When a test must isolate a home, set `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false` in the
final child environment and test the value there. A parent setting does not survive a child
environment rebuilt from an allowlist.

Test setup is designed, reviewed, and refactored like product code — never accumulated
as copy-paste arrange blocks. The canonical shape is a scenario, context, and builder,
sized to need:

- **Inline scenarios are the default for small, one-off variations.** The shared scenario
  mechanism owns assembly (a fresh fake filesystem, rendering, and the context); the test
  supplies only a domain-aware builder action. A one-line variation does not earn a class
  and file:

  ```csharp
  var context = SpecScenario.Define(spec =>
      spec.WithSchema("ToolResult", schema => schema.Unrestricted()))
      .Build();
  var document = await new SpecIngestion(context.FileSystem)
      .IngestAsync(context.SpecPath, CancellationToken.None);
  ```

- **Named scenario classes are promoted, not automatic.** A `sealed` scenario class earns
  one-concept/one-file status when at least one of these holds: the same arrangement is
  reused across test classes; setup is non-trivial (roughly more than five fluent
  statements, or an embedded fixture plus additional shaping); or the situation carries
  durable domain/landmark identity used across slices. The promoted shape:

  ```csharp
  internal sealed class ConfigPluginTupleScenario : SpecScenario
  {
      protected override void Arrange(SpecDocumentBuilder spec) =>
          spec.WithRawSchema("Config", "config-plugin-tuple.json");
  }

  var context = new ConfigPluginTupleScenario().Build();
  ```

  (`SpecScenario` and `SpecDocumentBuilder` live in `tests/OpenCode.Sdk.Tools.Tests/Support/`; the
  promoted class name is illustrative.)
- **Domain-aware fluent builders.** Scenario state is expressed in domain verbs
  (`WithSchema(...)`, `WithOperation(...)`, `Response(...)`), not raw file writes
  scattered through test bodies. Builders compose over the canonical filesystem fake and
  follow coding-style rules (sealed, no tuple returns, no concrete-collection parameters);
  where they live follows the test layout below.
- **Grow on demand.** The scenario mechanism, context, and builder are the pattern; named
  scenarios, test hosts, and builder vocabulary grow only when a promotion/reuse signal
  fires. No speculative infrastructure, and no infrastructure duplication either. Class
  promotion follows the rule above rather than file-count convention.

### Test layout

- A test mirrors its subject's source path with every `Internal` segment dropped:
  `Sessions/Internal/X.cs` is tested in `Sessions/XTests.cs`, `Internal/Transport/Pipeline.cs`
  in `Transport/PipelineTests.cs`. Test namespaces follow test folders, so a test folder named
  like a BCL type shadows it there: tests under `Debug/` declare `OpenCode.Sdk.Tests.Debug` and
  qualify `System.Diagnostics.Debug`. A guard test refuses two source types that project onto
  one test path.
- In SDK.Tests and Tools.Tests, a helper or fixture used by one slice lives in that slice's
  `Support/` or `Fixtures/`. Helpers and fixtures used by several slices stay in the test project's
  root `Support/` and `Fixtures/`. Tools.Tests also keeps its Roslyn compiler helpers
  (`GeneratedSourceCompiler` and its closure) in the root `Support/`, whichever slices use them
  today. Embedded fixtures retain their `Fixtures.` resource-name prefix through explicit
  `LogicalName` metadata. Live-server harness code lives in
  `tests/OpenCode.Sdk.Tests/Harness/`. Files another test project links, and the
  embedded-fixture loader, stay in `tests/Shared/`, compiled through explicit links. There is no
  separate test-support project.
- Where a test helper earns its own test (above), the mirror rule applies: `Harness/X.cs` is tested in
  `Harness/XTests.cs`, and `Support/X.cs` is tested in `Support/XTests.cs`, including the
  `Support/` folder in Tools.Tests. A subject with
  several test files keeps those files beside the subject.

## 2. Filesystem rule

**Testably supplies the repository's only filesystem double** through the shared
`System.IO.Abstractions.IFileSystem` contract (sealed decision; the independent TestableIO
analyzer enforces it wherever an abstractions assembly is referenced — even test code reaches
`Path` through `IFileSystem.Path`):

- Unit and contract tests: `Testably.Abstractions.Testing.MockFileSystem`, assembled
  through the scenario builders.
- Tests that run a real process or server, and full-artifact smoke tests:
  `Testably.Abstractions.RealFileSystem`.
- Raw `System.IO` never appears in test code, and no second filesystem fake is ever
  introduced — one canonical fake per repository. Fault injection decorates that fake: an
  NSubstitute `IFileSystem` that delegates to the Testably double and fails the chosen calls is
  the same fake with a failure, not a second one.
- Repository tooling and tests consume `IFileSystem` directly. Shipped SDK code carries no
  filesystem-abstraction dependency: the file access it performs sits behind its own internal
  seam (`IServiceFileSystem` for the background-service slice), whose test implementation is a
  `tests/OpenCode.Sdk.Tests/Harness/TestablyServiceFileSystem.cs` adapter over the same
  `IFileSystem`, so the fake stays the one above.

## 3. Test data policy — no inline dumps

**Raw JSON/XML/string-literal dumps pasted inline in test methods are forbidden.** A
test body states *intent*; the data it runs on lives in one of three sanctioned homes:

1. **Embedded fixture files** — in the `Fixtures/` folder of the slice that uses them, or the test
   project's root `Fixtures/` when several slices share them, loaded through a resource-loader helper
   by name. The default for wire-shaped data:
   one small file per quirk, named for the construct it isolates, reviewable on its own.
2. **Typed builders** — for variation families where files would multiply: red tests
   composing a valid base plus exactly one offending construct through the builder. The
   variation reads as a domain statement in the test body, not as a diff between two
   pasted strings.
3. **Named constants** — small values. A value that one test class uses is a `private const` or
   `private static readonly` field of that class. A value that several files use, or a family of related
   values, lives in a static `<Domain>Data` class. A field in either place may hold a small JSON wire body:
   one top-level JSON value whose text sits on one source line within the 150-column limit. Nesting
   is allowed, as is composition from the class's own constants on that line; the declaration may
   wrap after `=`. A body spanning several source lines or a wider line goes through 1 or 2. A fragment
   that is not a complete JSON value stays only while something uses it.

A short literal is acceptable only when the literal *is* the subject under test (a
media-type string in a media-type parsing test). Structured data beyond the boundary in item 3
goes through 1 or 2.

Representative wire fixtures prove runtime behavior, not exhaustive union membership. Do not
invent one hand-authored payload per branch and call that contract breadth: marked tag maps and
structural token-to-arm maps,
serializer registration, and plural membership are checked mechanically through the bound and
emitted plans, while a small schema-valid runtime corpus exercises framing and deserialization.
Real observed frames are promoted into that corpus when available. Documentation states the
observed fixture count rather than projecting structural completeness onto it.

Generated record readers (ADR-0039) are held to a metadata-only reading of the same payloads: a
separately compiled SDK image whose unions dispatch through source-generated metadata alone and
share no generated reader with the product path. Every fixture in the typed oracle catalog's covered
folders (named in `UnionReaderFixtureCatalog`) and
every minimal and maximal bound-model corpus value is read both ways. Tests compare concrete
variant identity, ordered serialized member bytes, reader position, and refusal type, path and
complete message. Permanent negative controls prove the oracle tells a correct reader from one
that drops a member or dispatches to the wrong variant. Bound corpus coverage supplements, and
does not replace, observed wire fixtures or mechanical union-membership checks.
The converted unions' runtime parity also runs on every SDK test target through the focused
metadata configuration.

Runtime tests assert transport/framing, JSON materialization, required .NET shape, and union
dispatch. They do not mutate otherwise representable payloads solely to prove that the SDK
revalidates an OpenAPI range, fixed literal, optional-null distinction, or collection child
constraint; those remain server responsibilities (ADR-0014). Generator tests still fail closed on
unsupported OpenAPI constructs and prove the exact required/null-representation C# mapping.

## 4. Fakes and mocks

- **Substitute at seams only** (NSubstitute over interfaces). Records, IR types, and
  pure classes are constructed, never mocked.
- **Never hand-build types you do not own** where a published contract can be exercised
  instead: ingestion fixtures load through the pinned reader — its DOM types are never
  constructed by hand in tests. This is the authorship side of the fakes-only-for-published-contracts
  posture (`quality-gates.md`).
- **No giant shared `TestBase`.** Shared behavior lives in scenario bases and small
  single-responsibility helpers; a base class accumulating unrelated conveniences is
  split like any other class (the red flags of `coding-style.md` §1 apply to test code).
- **If mocking hurts, fix the seam, not the test.** A painful mock setup means the
  production boundary is wrong — redesign the seam instead of layering test helpers
  over it.

## 5. TUnit mechanics

- Naming: `{Symbol}_Should_{Expected_Behavior}[_When_{Condition}]`. Symbol names stay intact as one
  token (`TryResolve`, `NuGet`); every other word is underscore-separated and starts with a capital.
  Test classes are `{Sut}Tests`, one class per file; promote a SUT to a folder with per-area test
  files only when it outgrows comfortable navigation.
- TUnit creates a fresh instance per test: setup belongs in the constructor or
  `[Before(Test)]`; no state carried between tests, no shared mutable fields.
- Assertions state intent in the test body — snapshot testing is reserved for its three
  sealed uses (emitter micro-snapshots, the public API surface lock, and the suppression
  ledger); behavior tests never snapshot.
- Parallel keys and `[NotInParallel]` order tests inside one host only, while the hosts of one
  run — one per target framework — run at the same time. A resource two hosts must not use at
  once takes a named `MachineLock` (a file lock the operating system releases with a dead
  holder). A test whose load a runner cannot carry beside another host's timed tests carries a
  `TestCategories` category the documented gate runs in a pass of its own
  (`quality-gates.md`): background-service elections and the packed native AOT consumer.
- A test that compiles the whole SDK through `GeneratedSourceCompiler` carries
  `[ParallelLimiter<RoslynCompilationSlots>]`, so at most two such compilations run in a host at
  once. One compilation already uses every core; more at once only starve the hosts beside it.
  The compiler compiles each distinct set of emitted sources once per process, so tests that emit
  the same plan share one compilation.
- A test releases every thread, handle and process it starts, directly or through a server it
  launches. The launcher's exit watches carry a session-level guard: `LauncherReaderLeakGuard`
  fails the run when any POSIX exit-watch thread or Windows exit watch is still live at
  `[After(TestSession)]`, after the shared fixtures have been disposed.
  The sampling-gap detector gives every test whose window overlaps a gap of its own thread longer
  than the tick plus 2 s a `sampling-gap:` line in its TRX output; a gap never fails a test, but a
  detector that does not end or that faults fails the session.
- A test does not block a thread-pool thread on a release that another pool item must perform; it
  holds the blocking side on a dedicated thread, unless the product itself runs that side on the
  pool.
- A proof that a launcher path leaves no handle behind counts only the kinds that path creates, and
  compares them exactly: pipe descriptors on Linux and macOS (`HostDescriptors`), and on Windows
  the handles on other processes and their threads, pipe ends and jobs (`LauncherHandleCensus`).
  A whole-process count is never the measure: it moves with the runtime's own thread churn, which no
  launcher path controls. A wait before the count is for an asynchronous release the path starts
  and names, and for nothing else.

## 6. Owned servers are hermetic

A live test runs against a server its fixture owns, and that server may read nothing the fixture
did not put there. No test, and no developer running `dotnet test`, exports anything to make that
true; the fixture hands the boundary to the child process it starts.

- **One environment policy.** `tests/OpenCode.Sdk.Tests/Harness/ServerIsolation.cs` is the only
  place an owned launch
  takes its environment from: the XDG roots, the config root and database, a temp directory
  (`TMPDIR`, and `TMP` and `TEMP` on Windows), an isolated config seed, an emptied explicit config
  file, no model-catalog fetch, project configuration discovery off, and a home that exists inside
  the fixture's own run root and gives an interactive shell nothing to ask (a terminal the server
  opens runs the user's own shell there, and zsh meets a home without startup files with a
  first-run wizard), with Windows' roaming and local application data roots (`APPDATA`,
  `LOCALAPPDATA`) inside it, where per-user stores such as gcloud's application default
  credentials would otherwise be read. A variable that can steer a server at the developer's data
  belongs there, set. The temp directory moves the server's own temp root, which agents may use as
  an approved external directory and which would otherwise be shared with the developer's
  opencode. Discovery off is upstream's own switch, `OPENCODE_DISABLE_PROJECT_CONFIG=1`, which the
  pinned server and the simulation host both read: discovery otherwise walks from every location to
  the drive root and loads each ancestor's `opencode.json[c]`, `.opencode` directory, `.claude` and
  `.agents` skills and `AGENTS.md`, together with the git references that configuration declares;
  for a request without a location that walk starts inside the upstream checkout, whose own
  configuration makes the server clone a GitHub repository. With it off, the server reads only the
  isolated global config root and home. The one test whose subject is project configuration (the
  workspace skill) starts a server of its own through `ServerIsolation.ForProjectConfiguration`,
  the same map with the switch set to `0` - set, because every child of the session inherits it
  on - and puts its workspace inside that server's run root, as upstream's own config tests keep
  discovery on and put the project in a temp directory. The one thing fixtures share is bun's
  transpiler cache, kept beside the run roots: it is content-addressed output of the pinned source
  and carries no state, and leaving it under each isolated cache root made every source-run server
  start transpile the monorepo from cold. The map comes as an `IsolationBoundary`
  (`ServerIsolation.For`), which also carries the check that the server honoured it: every owner
  of a real server calls `ConfirmHonored` once the server is ready and before any test reaches it,
  and a server that opened no database under the run root stops the fixture there - it would
  otherwise be reading and writing the developer's own profile, which a later installed CLI that
  stopped reading one of the variables would do silently. Which server an owned fixture starts
  (`OPENCODE_SDK_TESTS_SERVER_COMMAND`, `OPENCODE_SDK_TESTS_ENDPOINT`) is a separate choice and not
  part of the boundary.
- **Local model discovery is separate from catalog fetching.** Unlike upstream's empty CLI test
  seed, `ServerConfigSeed` removes the built-in LM Studio, Ollama and vLLM plugins before activation.
  Otherwise they can poll services on the developer's machine even with `OPENCODE_DISABLE_MODELS_FETCH=1`.
  The RPC fixture appends its directory to those removals. Its inventory must show the active RPC
  plugin and none of the three discovery plugins. The consumer workflow's AotCli, Worker and HQ
  steps and the WSL test recipe read the same `tests/OpenCode.Sdk.Tests/Fixtures/owned-server.json`.
  Simulation uses its own seed and rejects unregistered destinations through its simulated network.
  Retire the exclusions when the pinned server no longer probes local services with catalog fetching
  disabled, after verifying that behavior without the exclusions.
- **No test server starts the developer's Claude program.** opencode's Claude Agent provider starts
  `claude` from the `PATH` with the server's whole environment, outside any simulated network, once
  the server has a Claude connection or a configuration that enables the provider. Both seeds
  therefore remove `opencode.provider.claude-agent`, and the scrub below removes the variables that
  lead to a Claude login.
- **Machine-wide configuration is refused.** The server loads the system directory and the
  platform-managed sources last, above the map's own configuration. No variable moves these
  sources. On Windows the Bun host reads `<system drive>\ProgramData\opencode` on the drive of
  the kernel's Windows directory; the run-root `ProgramData` is hygiene only. On Linux the system
  directory is `/etc/opencode`; on macOS it is `/Library/Application Support/opencode`, and the
  server also reads managed-preference plists. `ServerIsolation.For` refuses an owned launch when
  filesystem metadata finds an entry at a source path or cannot establish it is missing. On
  Windows it then checks the `Config` value under `HKLM\SOFTWARE\Policies\opencode` in the 64-bit
  registry view without reading the value data. An absent key or value passes; a present value
  of any type or any indeterminate status is refused. The server's Bun host reads the value with
  `RRF_RT_REG_SZ`, which accepts `REG_SZ` and converts `REG_EXPAND_SZ`; refusing every type is a
  deliberate test-boundary difference. The same refusal runs once at test-session start, when
  the inherited-environment preflight in `InheritedEnvironment` calls `SessionIsolation.Apply`.
  The Windows session preflight checks registry metadata only, without reading the value data.
  A present or indeterminate source (on Windows, including the policy value) fails the whole
  session before any test runs, including unit tests. Use a clean, isolated host
  (`tests/OpenCode.Sdk.Tests/Harness/SystemConfigurationSources.cs`).
- **The host's own environment is scrubbed first.** A child inherits whatever the isolation map
  does not set, so `tests/OpenCode.Sdk.Tests/Harness/InheritedEnvironment.cs` runs once per test
  session, before any
  fixture starts a child: it removes every `OPENCODE_*` variable except the suite's own
  `OPENCODE_SDK_TESTS_*` knobs, every `OTEL_*` variable, every provider credential and credential
  switch the pinned checkout names (`ProviderCredentialVariables`: each provider's `env` names in
  the bundled model catalog; every variable name the pinned provider and plugin sources spell or
  read, `type: "env"` methods and direct reads such as the Vertex project switches included, minus
  the terminal, shell and proxy names they also read; and the names a provider's own tool reads
  whether or not the source spells them: `GOOGLE_APPLICATION_CREDENTIALS` and `CLOUDSDK_CONFIG` for
  the Google auth library, `AZURE_CONFIG_DIR` for the Azure CLI, and `CLAUDE_CONFIG_DIR`,
  `CLAUDE_CODE_OAUTH_TOKEN` and `ANTHROPIC_AUTH_TOKEN` for the Claude program), the whole `AWS_*` chain, and the git
  variables that address another repository (`GIT_DIR`, `GIT_WORK_TREE`, `GIT_INDEX_FILE`,
  `GIT_CEILING_DIRECTORIES`), and when a proxy variable is set it names loopback in `NO_PROXY`, so
  neither the test clients nor the bun server route `127.0.0.1` through the proxy. It prints the
  names it removed, never values. CI's environment carries none of these; the scrub exists for
  developer machines, where an exported variable otherwise looks like an SDK defect.
  `PinnedServerCommand`, through which every owned server is located, refuses to start a server
  until the scrub has run, and refuses instead of the session when the pinned checkout is missing
  and the credentials cannot be named: only a server reads them. The hook then sets the
  `ServerIsolation` map, without `HOME`, `USERPROFILE`, `APPDATA`, `LOCALAPPDATA` and the temp
  variables (the test host takes its own temp directory, and on Linux and macOS its run roots, from
  them), over a session root of its own (`SessionIsolation`), so a child that only inherits takes
  opencode's own roots from there and loads no project configuration, and the session fails at its
  end if a server opened a database there.
- **Run roots have a clean chain above them.** The server whose subject is project configuration,
  and an installed command an override names, which may not read the switch, load it from every
  directory between a location and the drive root, and every server resolves a workspace inside a
  repository to that repository's project, whatever the environment says - so where a run root
  lives is part of the boundary. `TestRunRootLocation` keeps run roots outside the
  user profile and outside every repository: under the machine-wide application data root on
  Windows, where the temp root sits inside the profile, and under the temp root elsewhere. It
  refuses, naming the path and `OPENCODE_SDK_TESTS_RUN_ROOT`, a directory that has a repository, or
  any project configuration discovery loads, skills directories included, anywhere above it.
- **A client names a location.** The pinned server resolves a request without a directory to its
  own working directory, which bun needs anchored inside the upstream checkout. An owned fixture's
  `CreateClient()` therefore defaults to an empty directory of its own; a test passes a
  `LocationSelector` when the location is its subject. An external endpoint gets no default,
  because it may not share this machine's filesystem. The upstream checkout's own project
  configuration is not harmless - it carries skills, plugins, tools and a git reference the server
  clones - and owned servers keep it out with discovery off, which
  `ProjectConfigurationIsolationLiveTests` proves at that working directory. What would still walk
  from there is the server whose subject is project configuration, for a request without a
  location, and an installed command an override names, which may not read the switch. For them
  `PinnedServerCommand.WorkingDirectory` refuses a checkout with configuration that would run
  inside the server - `.opencode` or `opencode.json[c]` - in its `external` directory or above it.
  One `.opencode` is accepted: the checkout's own, at its root, holding exactly the edit-time
  Slopwatch plugin with its pinned SHA-256 and no link. Any other entry, place or content is
  refused, and the plugin registers nothing in a server whose location is not the repository root.
  Skills directories there are not refused: a checkout under a home that keeps its own skills is
  the usual Linux and macOS layout, and such a server would read them but run nothing from them.
- **A cleanup that can fail stands in a fixture, an `[After]` hook or a `using`,** not in `Dispose` or `DisposeAsync` of
  the test class: TUnit drops an exception from there without a word, and the run stays green. A run root that is still in
  use when its test disposes it is deleted at the end of the session; one that cannot be deleted then fails the run.
- **An owned process never outlives its fixture.** Teardown ends every process its test started and
  waits for each to be finished before it removes the run root: a server still running under a
  removed root recreates it and keeps running unowned. Finished means the process has closed its
  handles. On Windows the exit code is set before a killed process closes its files, and
  `HasExited`, `WaitForExitAsync`, and `GetProcessById` report it gone from that moment, so
  `HeldProcess` holds each process's handle from while it runs and waits for that handle to signal.
  The Ensure door releases the contenders it starts instead of returning them, the way the pinned
  loop does, so `EnsureServiceContext` runs every election through the internal
  `OpenCodeServer.EnsureWithSeamsAsync` with a `ContenderLedger` spawner, which records each
  contender as it is spawned; the isolated fixture process records into the same ledger. A contender
  is recorded as a `ProcessMark`, its pid with the start the operating system keeps for it — on
  Linux the tick count in `/proc/<pid>/stat`, because .NET's `Process.StartTime` there rests on a
  boot time each process derives from the wall clock, so two processes can read one start tens of
  seconds apart. Teardown keeps the order of the pinned CLI's own election test: the losers leave on
  their own before the winner is ended, because ending the winner first hands the registration to a
  loser that is still starting. A registration that still names a live process after everything
  recorded was ended fails the test.
- **The event decides a verdict, never the clock.** A test whose verdict rests on a product bound
  passing, or not passing, runs that bound on `ManualTimeProvider`, which moves only when the test
  moves it, and moves it only after the event the verdict rests on. The pipeline's progress window
  takes its clock through the internal `Pipeline` constructor and the launcher's early-end drain
  through `LauncherSeams.Time`. A test that needs the bound running first waits for the timer to
  be created. Every other upper bound in a test is a hang guard: it decides no verdict, and only a
  hang reaches it.
- **A wrapper's deadline stays above the bound it wraps.** When a test helper wraps an operation
  that has its own named bound, the wrapper's deadline stays above that bound, so the named failure
  is the one reported. `OwnedCleanup` is the mechanism for cleanup: a step whose inner bound exceeds
  the shared budget is owned under its own (`Own(name, timeout, operation)`), derived from that
  bound rather than copied, and every step is timed, so a step that exceeds its budget names the
  steps before it and how long each took.
- **Fail fast, never skip.** A missing submodule, a missing install, or a contaminated run-root
  chain is an instructive error, not a skipped test.
- **Another build of the server, the same boundary.** `OPENCODE_SDK_TESTS_SERVER_COMMAND` replaces
  the command the exact-pin fixture starts and changes nothing else: the same isolation map, the
  same seeded repository-owned RPC plugin, the same launcher-owned readiness and teardown, the same
  retained logs. So every test on that fixture runs against a different build of the same server,
  while the simulated-server fixtures still run the pinned source:

  ```powershell
  $env:OPENCODE_SDK_TESTS_SERVER_COMMAND = "opencode|serve"
  dotnet test tests/OpenCode.Sdk.Tests --configuration Release --no-build --framework net10.0
  ```

  The value is `|`-separated, so a path with spaces stays one token. The SDK's own launcher resolves
  the first token from `PATH`, `PATHEXT` included, so a bare `opencode` starts an npm `.cmd` shim,
  and the fixture prints which command it started. The distributed-build consumer leg
  (`quality-gates.md`) is its standing user.
- **Plugin tests own their server.** Plugin check and update tests use
  `OwnedPinnedOpenCodeServerFixture`, which owns its server even when an external endpoint is
  configured, so their configuration is package-free by construction. It still honors
  `OPENCODE_SDK_TESTS_SERVER_COMMAND`, so the distributed-build lane exercises these operations.
  Plugin listing asserts on both branches: an owned server carries its builtins plus the seeded RPC
  plugin, and an external endpoint cannot carry that plugin. RPC tests prove `rpc.unavailable`
  through a one-shot external-mode call (no activation barrier at v2.4.3; owned calls first wait for
  the seeded plugin with `LiveReadiness.PluginAsync`) before checking absence from
  inventory. Owned event and inventory tests wait for the exact seeded RPC plugin and assert its
  local path and active state.

## 7. Anti-patterns (never)

- Inline data dumps (§3).
- Real file I/O in a unit or contract test; raw `System.IO` anywhere in tests.
- Full-spec count assertions against the pin — a count describes one snapshot, and a
  count test turns every legitimate spec refresh into noise.
- `Skip`. This document sanctions no skip mechanism; a missing prerequisite is an instructive
  failure (§6). A platform-gated live leg is not a skip: it asserts the arm the platform can reach
  (the daemon-absent 503 where the opencode-pty daemon cannot run, the full flow where it can),
  names the branch it took, and both branches assert.
- Retrying, widening a bound for, or quarantining a flaky test. A flaky test is fixed at its root
  cause; a test is deleted only with evidence that its subject is gone, that another test proves
  the same thing, or that it protects nothing §1 names.
- A second filesystem fake, a resurrected retired helper, or infrastructure kept "just
  in case" — deleted code is recoverable from git.
- Testing library internals (the OpenAPI reader's conformance, TUnit itself, the BCL)
  — test our rules at our boundaries.

## 8. Mutation proofs

A change to a rule about permissions, security, data loss, writes to a user's machine, or about work
that never ends or ends with a wrong or incomplete result carries one mutation proof for each rule
that it changes. Other changes need none. A planted fault that no test notices gets a test only when
the behaviour is promised; otherwise one sentence in the pull request says that it is not.

Invert or remove the rule in product code, show that a named test or other check fails for the
asserted reason, then restore it. A proof counts only when:

1. the slice is committed, or the mutated file holds no other uncommitted edit; the restore is by a
   saved copy or `git checkout HEAD --`, and the diff is byte-identical afterwards;
2. the mutated tree builds, and the record says whether it builds under the full analyzer build or
   only with `RunAnalyzers=false`. A mutant the full build rejects for a semantic diagnostic (dead
   code, a tautology, an unused member, a nullable error) is recorded as unreachable through that
   rule ID, not as a kill. A mutant rejected only for its spelling is re-spelled in an analyzer-clean
   form;
3. every binary the test exercises was rebuilt, including the service fixture's own SDK copy;
4. it fails on every target framework the rule ships on;
5. a test run that prints no total, or a total of 0, is not a result.

Mutation-tool scores are advisory. A tool that compiles mutants without the analyzer wall reports
kills that the real build would reject, so its results are replayed through the full build before
anyone relies on them.
