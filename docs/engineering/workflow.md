# Repository Workflow

Date: 2026-12-23

Canonical working agreements for research, implementation, temporary work, verification, and Git
history.

## Collaboration

- Be direct, practical, and clear. Challenge decisions with mechanisms and sources rather than
  convention; do not agree your way into a weaker architecture.
- A question asks for an answer, not an unrequested mutation. When a request is ambiguous, present
  the options, recommend one, and ask.
- Read the canon and the code a change touches before writing. When the request leaves the structure
  open, take the shape the surrounding code already uses and name it in your summary. Prefer the
  smallest correct change over a broad refactor.
- When implementation contradicts current canon, stop the affected work and follow
  `deviation-protocol.md`; never silently code around the contradiction.

## Claims about OpenCode

This rule covers every new claim that OpenCode cannot do something, in any words and in any text: a
design, a plan, an issue, a pull request, a review, a message. It does not cover the limits of .NET, of a
target framework or of this SDK.

What one part of OpenCode does not offer, another part often does. Check all of these places:

1. the HTTP API, with its WebSockets and experimental routes;
2. the configuration: files at every level, environment variables and feature flags;
3. the plugin API: hooks, transforms, Plugin RPC, events and everything else in the plugin's context;
4. MCP servers, including one that the client itself hosts;
5. OpenCode's own clients and built-in plugins: how they meet the same need;
6. a real OpenCode server: try it. If the other places gave nothing to try, say so.

Read OpenCode's source at the pin, in `external/opencode`.

Where the claim is first made, write the result of each place. Later text links to that record instead of
repeating it. Until every place is checked, write only where you looked, for example "not found in the
HTTP API", and rest no decision on it.

## Repository artifacts and temporary work

All repository-authored artifacts are written in English.

Everything temporary - prototypes, scratch scripts, generated probes, and working notes - lives
under the fully gitignored root `.scratchpad/` directory. Nothing permanent references it. Keep its
minimal `Directory.Build.props` stub as an empty project that disables central package management, so
scratch projects do not inherit the repository's strict build infrastructure. Validated outcomes
move into code or canonical documentation.

Upstream submodules under `external/` are read-only evidence. Never hand-edit them.

## Verification and generated output

Verification requirements live in `quality-gates.md`, including the local check a change needs before
its pull request and the full gate CI runs on it. Run the local check, confirm the CI result before
claiming completion, and state honestly what was not run. Generated SDK output changes through the generator and is reviewed as a
complete diff; it is never hand-edited.

## Findings

A finding that the change at hand does not fix gets a record before the work moves on. Where the
record lives depends on who uses it:

- Work an outside person can act on or follow, and work scheduled for a release, is a public issue
  on the project board `ROADMAP.md` links; scheduled work sits in its release's milestone.
- Other backlog is a draft item on that same board.
- A finding about process alone, and process records such as plans, handoffs and ledgers, live in
  the private companion repository.

A declined finding gets one line with its reason in the pull request, and only when a later reader
would find the same thing again. A reading without a pull request puts that line where the reading
was asked for. Scratch notes, session messages, and review reports are evidence, not records.

## Dependency refresh

Versions live in `Directory.Packages.props`, the SDK in `global.json`, and repository tools in
`dotnet-tools.json`. A refresh takes the latest stable versions; a prerelease arrives only with the
work that needs it. It lands as one pull request with one commit per class, in this order, so a
class can be reverted alone, and the pull request passes the full completion gate:

1. **Servicing and shipped dependencies** — the SDK feature band, the runtime's servicing packages,
   and Polyfill. The CHANGELOG names every raised dependency floor of a shipped package and the
   security fixes it carries; Polyfill's new members are audited against `BannedSymbols.txt`, and
   the gaps in `../architecture/platform-and-packaging.md` are read again: one may close now.
2. **Generator and tooling** — `generate --verify` and `refresh-spec --verify` stay byte-identical.
3. **Analyzers** — every new diagnostic is decided per rule under the analyzer policy in
   `quality-gates.md`, never by a blanket suppression.
4. **Test stack** — last, so a test-host regression is the last commit; a snapshot format change
   is reviewed as a complete diff. Verify's open-source maintenance-fee exemption in
   `tests/Directory.Build.props` runs at most 12 months, and every refresh moves its end month.

## Documentation sessions

Research and decision sessions end with a documentation pass. Current canon or ADR updates when a
decision changes, and operational state in the roadmap, land here as one coherent commit when
the maintainer asks for it. The chronological research log (question -> finding -> decision) and
topic evidence go to the private companion repository, and canon cites them by date and title
(`documentation.md`).

Documentation maintenance follows `documentation.md`, especially its lossless-relocation and
single-owner rules.

## Commits and CI

- Commit only when the maintainer asks for it or inside an explicitly agreed development loop where
  committing is part of the flow. A request to commit is that approval: commit without asking again.
- Use Conventional Commits: `feat`, `fix`, `perf`, `docs`, `test`, `refactor`, `build`, `ci`, or
  `chore`. Commits and pull request descriptions carry no AI-attribution trailers or footers
  (session links, co-author lines, "generated with" notes), even when a tool adds them by default.
- `perf` is distinct from `refactor` because performance work requires before/after benchmark
  evidence.
- A pull request opens once its change is reviewed and, where `quality-gates.md` asks for the
  local check, has passed it, so the CI the pull request triggers runs on finished work.
- Everything lands on `master` through the merge queue, releases included: the changelog cut and
  the post-publish note are Markdown-only pull requests, on the maintainer's go for that release. A
  NuGet.org release also waits for the consumer leg run that `quality-gates.md` describes.
  `master` requires the queue and the `CI result` check, for administrators too.
- A pull request joins the queue once the `CI result` check of its own head is green. The queue
  tests it again on top of current `master` and the entries ahead of it, and merges only on that
  green, except when the recorded tested-tree proof and the base-commit judge in `quality-gates.md`
  permit reuse of its green PR result. Otherwise the repository guards count exactly over every
  test file, so a green result from an older base is not enough. After the merge, the work is done
  when the CI the merge commit triggers on
  `master` is green; a merge of only `LICENSE` triggers none, and its queue result stands. Every
  other merge, one of only Markdown included, triggers the full run on `master`.
- CI runs on every pull request and queue entry. In a pull request or queue entry, a change whose
  paths are all Markdown or `LICENSE` and include Markdown runs the Linux `Build & Test` leg and not
  the other two: Lint is skipped, and the benchmark jobs keep their own path selection. A change of
  only `LICENSE` passes without the build and test jobs. A `master` push is never classified: a newer
  push replaces a pending run, and only a full run covers the code that run held. Never put
  `[skip ci]` in a pull request's commits: the required check would not report, and the pull request
  could not join the queue.
