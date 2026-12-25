# Protocol and Generation Architecture

Date: 2026-12-20

Canonical current rules for the protocol surface, generator, generated models, and runtime
materialization boundary. ADRs record why these decisions were made; dated research records the
evidence and may contain superseded positions.

## Protocol authority and surface

- The sole protocol-semantic input is the pinned `spec/openapi.json`, produced from the exact
  commit of upstream's `packages/protocol/openapi.json` at a pinned upstream release tag. Snapshot
  production and refresh policy are receipt-governed (ADR-0020); `spec/SNAPSHOT.md` owns the
  exact identity and the current procedure (ADR-0005, ADR-0013, ADR-0020).
- Upstream implementation source is provenance and diagnostic evidence only. It never supplies a
  missing wire type, constraint, format, status, media type, or validation rule (ADR-0013). One
  rule is the bounded exception: a route whose path ends in one trailing `/*` binds upstream's
  own codegen rule for it — a required `Path` member (`Wildcard` when a parameter already takes
  `path`), first in the operation's request record, that fills the path escaped segment by segment
  as upstream's `encodePath` escapes it, with a dot segment refused by name. The rule is mirrored,
  not read; the source watch pins the codegen file, and `tools/oracles/wildcard-path.ts` holds the
  SDK's request paths to upstream's client (ADR-0029).
- A generated type may follow upstream's decode instead of the document only as a deliberate
  exception (ADR-0037). The exception carries a reason-bearing curation row, quotes upstream's
  decode schema in a source-watched file as its evidence, sits behind a fail-closed gate (every
  subject of its kind is classified, and a test holds the bound types to upstream's generated
  client at the pin), and retires: a row fails generation once the document declares the type or
  drops the subject. Query parameters are the one kind today (Operations, streams, and exclusions).
- The public SDK covers the OpenCode 2.x protocol surface only. At the current pin, operation
  identities use dotted group/action segments without a version prefix. The longest dotted prefix of
  an identity that a `groups` row curates selects its client family, and the identity itself is
  never remapped. For most operations that prefix is the first segment, and `experimental.*`
  operations use the flat ExperimentalClient with explicit route arguments unless a longer curated
  prefix, such as `experimental.persistentPty`, owns them. Every upstream group id is
  `server.<name>`, so an endpoint that omits its own identifier leaks `server.<name>.<endpoint>`;
  any such group-qualified identity is refused until an explicit reason-bearing identity repair
  names it, and well-formed identities cannot be remapped (ADR-0005).
- An operation upstream serves under `/api/experimental/` is experimental. Its group's curation row
  names the family's diagnostic id (`OPENCODE` and three digits), and the generator marks with
  `[Experimental]` every public member that calls such an operation and every public type that only
  such operations reach; the hand-written doors over an experimental family carry the same id. A
  group with an experimental route and no id, or with an id and no experimental route, fails
  generation, and so does a type reached only by experimental operations of two different ids.
  **A stable operation can have experimental parts,** and they carry the mark too: the member, the event's value in an
  enum, and every type that nothing stable reaches otherwise.
  - A member under the JSON key `experimental` is experimental. This is upstream's own rule, as is the address
    (upstream `AGENTS.md`, "Experimental API"). It carries the id of the `experimental` group.
  - An event is experimental when its type starts with `experimental.`, or when its family, the type without its
    last part, names operations that exist under `/api/experimental/` only. Names are compared in one spelling:
    `persistent-pty` is `persistentPty`, and `artifact` is `artifacts`. The event carries the id of those
    operations. Upstream has no written rule for events; this one follows from its rule for operations.
  - **An event of such a family that carries the `durable` envelope is not experimental.** This exception is the
    SDK's own: the stored log of a session keeps the event, so a reader meets it whatever becomes of the operation.

  The generator derives all of it from the document at each run, and no list of experimental names is kept. A mark
  that comes or goes is a changed line in the reviewed list of the public API.
  An `internalRaw` group with `rootAccessor: false` may share the diagnostic of its nearest curated
  parent, the longest proper dotted prefix across all curated groups; other distinct families cannot
  share one diagnostic. Such a subgroup inherits that parent's effective naming boundary; every
  other group uses its own prefix's last segment as its naming boundary.
- Derived model names strip Effect's encode-side `*Encoded` suffix from a component's final segment
  whenever a name remains, whatever other components the document holds — a mechanical
  projection-artifact rule owned by `ProjectionArtifactNamePolicy`, never a per-row curation act. A
  stripped name that meets another schema's name refuses through the type-name collision wall, and
  a `schemaNames` row resolves it.
- A union with no schema identity of its own is named from where it sits: its owner, its property
  path and its branch markers, never from its branches. An inline object branch with exactly one
  required key that no sibling branch requires is keyed by that key, as a literal marker keys its
  branch, so its name survives a reorder. A name derived through an unmarked branch's ordinal needs
  a reason-bearing `schemaNames` row, and a union with more than one such branch refuses.

## Snapshot production

- The accepted snapshot is produced by the `refresh-spec` synchronizer (ADR-0020): prepare
  resolves a moving reference once to a full SHA and writes only scratch artifacts with a
  receipt; verify compares the accepted document, statistics, checkout, ordered patch set, and
  watched sources with the committed receipt observationally. Apply is a separate, deliberate act
  over one reviewed receipt: whoever leads the repository's work reviews that exact receipt and
  applies it. Apply completes validation and prepares every payload before changing any
  accepted artifact, then installs `spec/openapi.json`, renders the identity in `spec/SNAPSHOT.md`,
  re-pins `spec/source-watch.json` hashes, moves the submodule checkout, and writes
  `spec/receipt.json`. It never stages, commits, or pushes. A validation refusal leaves the
  accepted artifacts unchanged; the writes are not an atomic filesystem/Git transaction.
- Production always runs the exact pinned upstream generator in a scratch worktree of the
  candidate commit (`bun install --frozen-lockfile --ignore-scripts`, then the protocol package's
  `generate`); with an empty patch list its output is the normalized document. Upstream's
  committed artifact is never consumed: the receipt records its hash beside the generator's
  (`rawDocumentSha256`, `generatedBaselineSha256`), so a stale upstream copy is visible at every
  refresh. Restore patches —
  ordered and hash-pinned under `spec/patches/` with a manifest carrying the upstream report,
  touched files, repair predicate, and retirement condition — run through the exact pinned
  upstream generator after the unpatched baseline run, and prepare refuses a patch whose repair
  predicate that baseline already satisfies, forcing an empty-patch retirement refresh. A
  predicate (`componentLacksKeyword`, `parameterLacksStyle`, or `componentAbsent`) is satisfied only
  when every target carries the repair, where a target of `componentLacksKeyword` is a component or,
  as `Component#member`, one of its members; mixed repaired and unrepaired targets refuse the patch for
  human review, as does a missing target, except that `componentAbsent` treats an absent component
  as the defect to repair.
- The committed receipt records the exact inputs, hashes, blob-based patch preimages,
  operation-set digest, and operation delta of the accepted snapshot, together with the named
  release tag used to render its identity. Prepare computes added and removed operation IDs against
  the accepted document. When both lists are empty and a committed receipt exists, prepare parses
  it; an invalid or JSON-null receipt refuses. If its upstream commit matches the candidate, its
  operation-set digest must match the accepted document's or prepare refuses, naming both digests.
  On a match, both committed delta lists carry forward in order. Different commits and bootstrap
  keep the computed delta. Apply renders the date from the injected `TimeProvider`'s UTC date at
  apply time; the receipt carries no date.
  `refresh-spec --verify` is the standing observational check.
- The source watch (`spec/source-watch.json`) pins, by path, SHA-256 and one or more content anchors, the
  upstream files the hand-written doors read as inputs, the two upstream lists the generator's
  secret masking follows (ADR-0028), the upstream rules the generator mirrors — Effect's union
  decode (ADR-0016), the trailing-wildcard codegen rule (ADR-0029), and the decode schemas that
  query parameter type rows quote (ADR-0037) — and the upstream files that hand-written family code mirrors;
  each watched behaviour names the product that mirrors it (`opencode-sdk-dotnet` or `opencode-agents-ai`),
  so a refresh routes a changed file to its owner. It is a refresh-time review trigger that never reaches
  ingestion or emission; generation reads it only to refuse a type row whose evidence it does not
  watch (ADR-0013, ADR-0037).

## Construction pipeline

- The SDK has a hand-written behavior core. Generated models and operation methods come from the
  repository's own generator (ADR-0003, ADR-0008).
- The pinned `Microsoft.OpenApi` reader owns OpenAPI parsing. The generator owns a minimal,
  fail-closed semantic projection into SpecIR; it does not maintain a second OpenAPI parser
  (ADR-0003). The generator's reader runs the library's default validation rule set.
- Roslyn syntax trees own emission. The generator is repository tooling under `tools/`; output is
  committed under `src/OpenCode.Sdk`, reviewed as source, and regeneration-verified (ADR-0003).
- Generated output passes the analyzer wall on merit. The same tool owns deliberate spec refreshes
  and their generated diffs (ADR-0003).
- Generated files are changed through the generator, never by hand. The output manifest, not a
  folder or filename convention, identifies generator-owned files. After validation, the writer
  atomically publishes ownership of the old and new paths together before installing sources
  individually by temporary file and rename, then deleting stale sources. It formats in place in
  the real project, atomically installs the marker, attributes and reach files (or deletes optional
  files with no content), and atomically writes the new-only manifest last as the final commit point.
  An interrupted generation can be rerun because every touched source path is already manifested;
  an absent manifested path passes provenance validation. The writer does not adopt arbitrary
  unmanifested files. A formatter-interrupted file with a damaged provenance header still refuses;
  this sequence promises restartability, not filesystem-wide atomicity, concurrent writers or
  power-loss durability.
  The generated project must be restored before formatting so the formatter can remove redundant
  usings; the generator refuses otherwise and never restores the real project itself.
  `--verify` runs the same writer in a staging mirror of the repository root in the temp directory,
  never modifying the working tree; it restores its own staging project offline from the global packages folder.
- The repository tool forwards Ctrl+C, and on Linux and macOS SIGTERM, to the running command as
  cancellation and returns the configured cancellation exit code. Its composition root maps tool refusals to an unwrapped `Refused: <message>`
  diagnostic and exit code 1; other failures retain the CLI framework's error rendering and exit code.
- Generated and hand-written files share the slice folders (ADR-0033). One placement rule maps
  each generated file's kind and owning slice to its folder: models under the family's `Models/`
  (Sessions models in their curated area subfolders), body requests, operation records and
  clients at the family root, route tables, adapters, envelope DTOs, converters and internal-raw
  clients under the family's `Internal/`, the shared error spine under `Common/Errors/` and
  `Common/Internal/`, and the serializer registry under the root `Internal/Serialization/`. The
  writer reserves the folder names `Common`, `Internal`, `Hosting` and `Properties` for the shared
  homes, and `Models` and `Pagination` because the slice layout has no such root folder and a
  family may never recreate one; it marks every manifest entry `linguist-generated` in a
  writer-owned `.gitattributes` beside the manifest.
- A writer-owned `.generated-reach.txt` beside the manifest lists each generated type's owning
  slice and the families whose operations reach it, so a refresh shows reach changes in its
  diff; reach never moves a file. Neither file ships in a package.
- Pending (unselected, not transport-owned and not declined) operations are recorded in the
  committed `.generation-incomplete` marker, each carrying the bindability the same selection-path
  binder finds today — `[bindable]`, or `[refused: <verbatim wall messages>]` — so wall-free drift
  among pending operations surfaces as a reviewed diff instead of accumulating silently; the marker
  also lists the fingerprint-pinned transport-owned operations beside them while it exists. Declined
  operations are listed with their reason and bindability. A decline rests on a standing wall, so a
  bindable declined operation refuses; the one exception is a row naming the operation's own
  endpoint key that both of upstream's first-party client omit lists carry, and a pinned test
  re-proves that membership at every refresh. Selected
  operations are listed in `tools/generation-profile.txt`; admitting an upstream operation adds its
  id there, along with its naming and owner curation rows.
- `dotnet pack` reads the pending count of that marker (`Directory.Build.targets`): it refuses when an
  operation is pending, when the count cannot be read, and when the marker is missing.

## Curation boundary

Curation may:

- choose .NET names and placement for represented OpenAPI constructs — handle placement
  follows ADR-0019. Every curation row, group rows included, carries its reason and passes one
  registered row contract that checks key presence, reason presence, and duplicate keys before
  per-kind existence, selection, redundancy, and stale checks. This includes the name of the
  carrier interface a hoisted union member is declared with, where the mechanical name is correct
  but graceless, the member name of one enum value where the mechanical casing is (an
  `enumMemberNames` row), and the C# parameter name of one route value where the mechanical one
  says less than the rest of the surface (a `parameterNames` row; a handle family's parameter
  takes one name across the family). Brand spellings (`OAuth`) are fixed in the name policy, so
  a word that spells one, in any case, is written the brand's way;
- name an operation the closed verb grammar cannot name, or names gracelessly, through a
  reason-bearing `operationNames` row. The closing segment is a verb only when the grammar lists
  it; a `GET` without one reads as `Get<Subject>Async`, and any other operation without one
  requires a row. The HTTP method supplies no name segment and removes none. Lists pluralize the
  last subject word, including the group fallback, for methods and envelope payload members by
  the regular rule and closed irregular table; a list naming row that restates that output
  refuses. A list whose last subject word ends in a single `s` requires an `operationNames` row,
  unless it is a handle method with no subject, and an `envelopePayloadNames` row for a derived
  payload member. Request, response, and operation-derived payload type names follow the
  operation identity, never an `operationNames` row (ADR-0008);
- declare that a family emits an internal raw layer rather than a public surface, where
  hand-written code owns that family's public doors (ADR-0021);
- project session ownership through `sessionScopedEvent`: its configured unions (`IEvent` and
  `ISessionEventDurable`) and member path (`data.sessionID`) qualify an event only when the
  identifier is required and references the configured schema (`Session.ID`), not merely a
  string-shaped schema. A qualifying event's payload must be required and non-nullable and its
  identifier must bind to a non-nullable string, or generation fails. A row with no qualifying event
  refuses as stale. Qualified records implement
  `ISessionScopedEvent.SessionId` explicitly through that path, leaving serialization unchanged;
- document a generated type or one of its members where the wire says too little, through a
  reason-bearing `descriptions` row keyed by the generated C# type and optional member: its summary
  replaces the generated one and its remarks join any the type already carries; a row on an
  operation method may omit its summary when it carries remarks, so upstream's summary stays and the
  remarks follow the route remark. A row wins over a schema description, which wins over the summary
  the generator derives from an unambiguous wire role (an event, its exclusive payload, an
  operation's exclusive body, response or query record, an error of the error spine); a record with
  two roles keeps the plain placeholder. A row whose type or member is gone, a duplicate, or an
  empty summary or reason fails generation. A documentation-only `descriptions` row documents either
  an upstream fact or behaviour the SDK owns. An upstream fact (a unit, sentinel, default, format or
  meaning) cites upstream's explicit declaration as `packages/<path>:<line>` with a verbatim
  excerpt, proven against the pinned tree. Where upstream declares nothing, a line of its
  implementation may be the source under two conditions: the cited line alone shows the fact, and the
  text promises nothing beyond it. The proof sees that the cited line changed or moved; it does not
  see a change beside the line that makes the text wrong, so such a text states a unit, a prefix, a
  default or where a value comes from, never what the code around the line guarantees. Any other fact
  inferred from the implementation is reported upstream, and stated in the consumer guides where
  consumers need it.
  Behaviour the SDK implements itself, such as the event stream's reconnect contract, cites the
  canon section that owns it as `docs/architecture/<file>.md#<heading>` with a verbatim excerpt from
  that section, proven against the repository. A row may target a generated type, one of its
  declared members, or a generated client's operation method. Two committed inventories list the
  rows whose target upstream describes in the OpenAPI projection, and the rows whose cited
  declaration upstream does not describe; a refresh that changes either fails the Tools tests until
  the list is reviewed. A `descriptions` row never changes protocol semantics (ADR-0013). A curated
  interface member's documentation reaches each implementing public property without its own row
  through `<inheritdoc cref>`; different curated documentation from two owners for such a property
  refuses generation. A row on a union can also name a member that only the variants have: each
  variant that has it gets the text, unless upstream or a row of its own describes it there. A member
  that always holds one literal shows that value as its text. In a curated summary or remark, a paired single-backtick span denotes inline
  code and renders as XML `<c>` text; all text remains XML-escaped;
- place a model in a slice where its name carries no family prefix, through a reason-bearing
  `modelOwners` row; a family's prefixes are its name, its singular, its group key and the
  group's `prefixAliases`, and a model with no prefix and no row fails generation. A
  `modelOwners` row whose model a family prefix or alias already places in the same family
  refuses as redundant. A reason-bearing `sessionAreas` row names a Sessions model area by name
  prefixes; a Sessions model no row matches stays in the family's `Models/`. A row, pattern or
  alias that places nothing refuses as stale (ADR-0033);
- collapse OpenAPI shapes proven structurally equivalent, ignoring the order in which an object
  declares its properties and emitting the surviving schema's order;
- fingerprint exclusions already evidenced by the pinned document; and
- map an operation whose upstream identity violates upstream's own conventions onto its intended
  identity through a reason-bearing operation-identity row carrying the upstream report; the row
  retires when upstream's fix makes it stale (ADR-0013).

A request-body or stream-cause claim renames a key only when its claiming edges, and references from
the keys the claim itself names, are its sole reachable referrers. A request body that is exactly a
reference to a nominal component that another reachable root also references makes no claim: the
body binds as that component, under the component's own name. Any other claim on a key with another
reachable referrer refuses at that key, naming the referrers, and no curation row overrides the
refusal.

A route value whose mechanical name is a C# keyword requires a `parameterNames` row; a declared
header with such a name refuses.

The structurally-equivalent collapse is mechanical wherever upstream's stabilize suffix names it: a
reachable `<base>_<N>` component folds into `<base>` when the two are structurally identical. A
non-equivalent candidate remains distinct only through an explicit, reason-bearing `schemaNames`
row, and only when it is a nominal schema outside the response spine — an envelope wrapper or
operation-inline root is never a model, and a non-nominal shape has no model identity to
distinguish; every other non-equivalent candidate refuses by name, with or without a row. The
ordinary curation validity and resolved-name collision checks still apply. Naming never changes
either shape or prevents an equivalent pair from folding: a row naming a candidate that folds is
refused as redundant, so the refresh that makes a pair equivalent surfaces the dead row instead of
carrying it, and a `schemaAliases` row remains only for a duplicate no convention recognizes. This
distinction handles upstream identifiers reused for different public and event projections without
treating the numeric suffix as evidence of structural equivalence.

Curation may not add a wire type, format, constraint, cross-field rule, or runtime validation
absent from the pin, apart from ADR-0037's gated type exception. Descriptions generate
documentation, not executable semantics. Projection loss remains faithful or fails closed and is
reported upstream rather than repaired from private implementation knowledge (ADR-0013).

## Generated model shape

- Models are sealed records with `init`-only properties (ADR-0004).
- A numeric member keeps its schema type: `number` binds `double` and `integer` binds `long`, epoch
  timestamps included; neither the name nor the meaning of a member changes its type.
- OpenAPI presence and represented null are independent. A required schema member emits C#
  `required`; an optional property is nullable so omission and explicit JSON null share one absent
  state, except on a schema a selected request body reaches, where an optional-and-nullable
  property emits `Optional<T?>` and keeps absence, an explicit null, and a value apart (ADR-0004,
  ADR-0014).
- A tri-state request property emits `[JsonIgnore(Condition = WhenWritingDefault)]` beside a
  property-level `[JsonConverter]` naming the public `OptionalJsonConverter`, which creates the closed
  converter emitted for its instantiation: the wrapper is generic, so no type-level converter can
  name it; a special-number instantiation's
  converter reads and writes the named literals `NaN`, `Infinity` and `-Infinity` itself, because
  `[JsonNumberHandling]` is invalid on the wrapper member. A member-level converter costs the
  containing type its serialization fast path, which makes `JsonSourceGenerationMode.Metadata` on
  the emitted registry load-bearing rather than a performance preference (ADR-0004, ADR-0014).
- An object schema that declares named properties beside an unrestricted additional-properties
  schema — Effect's `StructWithRest` over `Record(String, Any)`, which the document encodes as a
  single-element `allOf` carrying only the rest's `additionalProperties` — emits its named members
  plus a public `AdditionalProperties` view, an init-only `IReadOnlyDictionary<string, JsonElement>`
  holding every other wire member by name (empty, never null, when the body carried none), so no
  member the server sent is lost. The serializer fills that view through an internal
  `[JsonExtensionData]` bag the model also carries: System.Text.Json deserializes extension data
  only through a settable member and refuses an init-only one, so the settable member is internal
  and the public surface keeps the init-only rule above; the bag is created on the first open
  member, so a body without one allocates nothing. A typed additional-properties schema beside
  named properties still refuses: no member could carry it without loss.
- An open JSON object that the SDK returns, an `IReadOnlyDictionary<string, JsonElement>`, cannot be changed whatever a caller casts it to
  (maintainer's decision, 2026-12-25). Up to eight entries it is a `SmallJsonMap`, 72 bytes for one entry instead of
  240; above that it is .NET's `ReadOnlyDictionary`. The `AdditionalProperties` view above wraps
  the serializer's bag at each look, because keeping the wrapper would cost every open model more than one look.
- An untyped `allOf` containing exactly one reference and one or more annotation-only elements
  projects as that reference. Description precedence is host, reference's own, then first non-null
  annotation description. Only `description`, `title`, `examples`, `deprecated`, `readOnly`, `writeOnly`
  are annotations; any other keyword the projected schema carries refuses, including an unrecognized keyword beside the reference.
  Default-valued keywords the reader drops, such as `additionalProperties: true`, constrain nothing
  and are not seen. Typed validation-only and `StructWithRest` wrappers keep their separate rules.
- A required or present value uses nullable C# only when the selected representation needs CLR null
  to materialize JSON null. A source-generation-proven in-band null carrier remains non-nullable;
  `JsonElement` currently carries JSON null through `JsonValueKind.Null` (ADR-0004, ADR-0014).
- A string declaring `contentEncoding: base64` materializes as `ReadOnlyMemory<byte>` — a
  represented token conversion the serializer performs natively; any other content encoding fails
  closed (ADR-0014).
- Optional collections remain nullable. Generated collection properties expose shallow
  `IReadOnlyList<T>` or `IReadOnlyDictionary<string, T>` references without defensive copies,
  read-only wrappers, empty normalization, or recursive child validation. Callers retain ownership
  of supplied collections (ADR-0004, ADR-0014). Two exceptions stand above: an open
  JSON object that the SDK returns, and the open-model `AdditionalProperties` view, which copies on init and
  answers an empty view for an absent bag.
- A model with a secret member overrides `ToString()` and prints that member as `[REDACTED]` (empty
  when absent), every other member in the compiler's own shape. The floor is upstream's HTTP
  recorder field list with its matching rule; reasoned `redactedMembers` rows add or lift a mask;
  every open model's `AdditionalProperties` is decided by a reasoned `redactedOpenMembers` row
  (`redact: true` masks it, `redact: false` states it carries no credential), and the bind refuses
  an undecided one;
  a member whose wire name carries one of upstream's secret-marker words refuses the bind until a
  `redactedMembers` or `secretLookingNames` row decides it; a union whose known arms reach a masked
  member at any depth prints its unknown arm's preserved payload as `[REDACTED]` (ADR-0028). A
  reasoned `redactedQueryParameters` row, keyed by operation ID and wire parameter name, masks one
  property of a standalone, non-derived query record in `ToString()` only. It prints a present value
  as `[REDACTED]` and an absent value empty. The bind rejects a row that does not identify exactly
  one such emitted property.
- Only literals used to dispatch a union become constants or get-only properties. A prefix-tagged
  arm's discriminator is not a literal: it stays a required string property, proven on read to
  carry the prefix. Other fixed values in model properties remain ordinary primitives so a
  representable server value is preserved rather than revalidated locally (ADR-0004, ADR-0014).
- An envelope payload is accepted when its ingested schema binds to a supported type plan: named
  models, lists, dictionaries, inline objects promoted under deterministic operation-scoped
  names (reasoned naming rows override), and represented-nullable payloads — distinguished
  from the error path by response state, never by treating CLR null as an unset backing field.
  Location-envelope data may reference an array component or promote an inline object; the
  cursor-list item stays nominal (ADR-0017). Unsupported nodes fail closed, and no
  family-specific shape exception exists. A success body the operation declares inline as an
  object requiring exactly one property that is not `data` is envelope spine too: the payload
  flattens onto the response under that key's PascalCase name and the wrapper is never emitted
  as a model, while a named component with one property keeps its own identity. Requiredness is
  the binder's wall, not the classifier's: an inline object whose sole
  non-`data` property is optional still classifies this way but refuses at bind time
  (`EnvelopeFacetBinder.SingleKeyMember`, "must reference an object requiring exactly one
  property") rather than falling back to a promoted bare-body model — fail-closed, and not
  exercised by any operation in the pin today.

## Runtime materialization boundary

The runtime validates transport and framing, parses JSON, and performs the checks needed to
materialize the declared .NET shape or dispatch a protocol union. It does not replay server-side
OpenAPI validation for a value already representable in that shape (ADR-0014).

Required members, top-level payload presence, represented token conversion, the string token kind
of a generated enum, union dispatch, response-status selection, SSE framing, and source-generated
serializer metadata remain hard walls. A generated string enum is extensible (ADR-0035): an
extensible readonly struct whose pinned values are static properties, whose pinned spellings are
`const string` members of a nested `Values` class that a `case` label or a property pattern matches
against its `Value` property, whose generated converter
reads any string as a value and writes it back unchanged, refuses a non-string token, and refuses
to write a default value, and whose equality is ordinal. Declared no-content responses drain and ignore unexpected bodies; ordinary one-shot JSON
success decoding preserves `HttpContent` charset, BOM, and replacement-decoding behavior while
materializing valid UTF-8 directly (ADR-0014).

For stream payloads only, a `JsonException` from normal materialization can instead be represented
by the union's existing unknown arm when its converter accepts the frame (ADR-0038). The known
attempt still performs the checks above; one-shot results and failure causes keep their failures.

The exact standalone `not: {}` applicator is the dialect's never schema. The exact standalone
`not: {"type":"null"}` is how Effect renders a struct with no declared fields: nothing says what
the content is, so it binds as an object of unspecified content. Other `not` shapes refuse at
their applicator pointer rather than approximating general JSON Schema negation. A required never
member makes its object branch uninhabitable. Tagged unions preserve such a branch as a known
impossible tag in their bound plan, emit no dead public variant for it, and refuse that tag during
dispatch instead of routing it through ADR-0009's unknown carrier (ADR-0015). An optional never
member is a must-be-absent marker: the key may not appear, so it generates no property.

An unmarked union of a free-form object and an array of unrestricted values binds to
`JsonElement`, so both the object and the array that Effect's object keyword admits remain
materializable.

## Version-skew tolerance

- Every tagged union deserializes an unrecognized discriminator into that union's explicit unknown
  carrier, preserving the tag and raw `JsonElement` payload. A discriminator is recognized when it
  equals a declared literal tag or, where the union carries a prefix-tagged arm, starts with that
  arm's prefix; the carrier refuses a tag the prefix claims. Unknown frame names are not payload
  variants and remain framing failures (ADR-0009).
- Known tagged-union arms scan a copied UTF-8 reader for the first top-level discriminator.
  Recorded divergence: with two of them, upstream's `JSON.parse` takes the last. Its server writes with
  `JSON.stringify`, which cannot write two. Reason: a search for the last one reads every payload to its
  end, once for each union around it, which was a third of the time of a session's messages (maintainer's
  decision, 2026-12-25). Revisit when a server of upstream's can send two.
  Generated record readers materialize, once each, every known variant of
  `ISessionMessageToolState`, `IToolContent` and `ISessionMessageAssistantContent`; the ten record
  variants of `ISessionMessageInfo`; and 38 of `IEvent`'s literal variants: the four prompt-stream
  variants (`SessionTextDelta`, `SessionReasoningDelta`, `SessionToolInputDelta` and
  `SessionTextEnded`) and the 34 that captured real traffic carries, which the generator's
  record-reader rollout lists. `ISessionMessageInfo`'s `compaction` variant, which is itself a
  union, the other known variants, and these records where another union lists them use their own
  source-generated metadata converter. Beneath those `IEvent` variants, their `Data`, `Durable` and
  `Location` records, and beneath the assistant's tool and reasoning parts, their `Time` records,
  are read by generated readers too, and so are records one level deeper: the event data's
  `ModelRef`, `LocationRef`, `TokenUsageInfo` (with its `Cache`) and `PermissionSourceTool`; the
  `Time` of an assistant, a user and an idle message; and the assistant message's `ModelRef`,
  `TokenUsageInfo` and `Snapshot`. Every other nested record retains its metadata converter. The
  scan remains safe when serializer stream entry points supply a partial reader, and known arms do
  not build a JSON DOM.
  Unknown arms retain the DOM needed by their lossless carrier, including a stream payload recovered
  after its known arm could not materialize. Direct union deserialization keeps the known-arm
  failure; only the stream adapter and reader retry through concrete unknown-arm metadata
  (ADR-0038). Public unknown-carrier construction requires the payload's discriminator (and any
  fixed outer marker) to agree with the exposed marker properties; serialization remains
  payload-only replay (ADR-0009). Dispatch order is fixed: declared literal tags, then the single
  prefix-tagged arm, then the unknown carrier.
- Every tagged union dispatches on one marker property. The error union's is `_tag`, which every
  error the pinned contract declares carries. An error response that references a schema without
  exactly one required `_tag` literal refuses by name; one that carries a required `name` literal
  instead is the `{name, data}` error dialect, which the generator does not admit, and refuses as
  that dialect (ADR-0007, ADR-0009).
- A tagged union may carry at most one prefix-tagged arm: a direct component object branch whose
  discriminator property is a string constrained by exactly Effect's TemplateLiteral projection
  `^<prefix>[\s\S]*?$`. The arm is the branch whose prefix marker sits on the union's
  discriminating property; a prefix marker on any other property — a templated identifier
  beside a literal tag — is inert, and that branch stays a literal variant. The literal-tagged
  branches fix the discriminator, so a marked union needs at least one; a union of prefix arms
  alone refuses as sharing no discriminating marker property. No literal tag of the union may
  start with the prefix, and the arm may not sit inside a nested union or be uninhabited; every
  other shape refuses by name. The live event union's `rpc.` arm is the only such arm today.
- A marked union is emitted as an interface declaring its discriminator and every property its
  members already agree on. One wire schema remains one sealed record implementing every marked
  union to which it belongs (ADR-0011).
- A property is hoisted onto that interface when every member the union dispatches to declares it
  with the same wire name, required-ness, nullability, and represented type, where identity
  ignores the value of a literal that discriminates nothing. No property any union in the chain
  dispatches on is hoisted, a nested union inherits what its outer union promises, and members
  that each promote their own record for one identical shape get a single generated carrier
  interface those records implement — deterministically named from the declaring interface and
  the wire property, overridable by a reason-bearing curation naming row. The records are not
  collapsed. Every hoisted member of a union interface is nullable because that union's unknown
  carrier materializes none of them; carrier interfaces have no unknown arm and keep the records'
  own nullability. Hoisting emits no converter, registers no serializer metadata, and leaves the
  wire shape unchanged: a member a record cannot satisfy directly is implemented explicitly, and
  an explicit implementation is not a public property (ADR-0009, ADR-0011).
- A token-distinct structural union emits one sealed carrier record with a `Kind`, guarded typed
  accessors and factories, an explicit raw unknown arm for unclaimed non-null value tokens, and a
  source-generated converter. Pinned
  branch order resolves subset overlap. Named object branches may share the object token: each
  gets a first-match claim — its required keys, and the values its literal- or enum-constrained
  properties admit — and the converter tries the claims in declaration order, deep-parses the
  first that holds, and keeps an object no claim holds as the raw unknown arm, which mirrors
  upstream's Effect union decode (`Union.getParser`). A branch an earlier claim always claims,
  and any other branch competing for an already claimed token, fails binding.
  `tools/oracles/first-match-union.ts` runs upstream's own decoder over a checked-in corpus, and
  a parity test holds the converters to its verdicts. Same-primitive refinements collapse without
  emitting dead branch models, except that a string enum beside a free string is an open enum and
  binds the generated extensible enum (ADR-0016).
- The interfaces and carriers above are the representation of every union. No generated type
  carries a C# union declaration. C# union types, when they come, are generated as additional
  sibling types over the same records, and the SDK never returns one where an interface value is
  expected (ADR-0036).
- Known objects skip additive unmapped fields, including when the pinned schema is closed. Required
  shape and represented token types remain materializable. Pure dictionaries retain their value
  schema; a named object combined with a typed additional-properties schema fails binding until both
  sides can be represented without loss, while an unrestricted one binds as the open model above
  (ADR-0012, ADR-0014).

## Operations, streams, and exclusions

- Every HTTP operation method, including streaming operations, is generated as a short delegation
  into the hand-written behavior core (ADR-0008). The PTY families' and Events family's public
  doors and the client-MCP token extension are the ownership exceptions (ADR-0021); their raw
  endpoints stay generated. The client-MCP token uses an accessor-free `internalRaw` subgroup
  beneath Experimental; its public extension supplies the fixed header without changing unrelated
  Experimental methods or adding a second protocol-semantic input.
- Bound root payload-union identity supplies a stream adapter's optional concrete unknown-arm
  metadata and scopes its carrier documentation; an adapter without such a union emits null.
  A stream payload union that reaches known-impossible tags, directly or through a nested union,
  refuses binding by root union, offending union, and tag name, so fallback cannot bypass
  impossible-tag dispatch. The behavior core learns no generated model name or operation identity
  from this wiring (ADR-0038).
- Every generated operation member, `Enumerate*Async` companions included, documents its operation
  identity and its HTTP method and route template in `<remarks>` as text only; no emitter branches
  on the identity (ADR-0008). A cursor-enumeration companion also links to its page operation and
  includes that operation's effective summary: the curated summary; otherwise the upstream summary
  or description, joined when both exist; otherwise the route fallback. The companion's remarks
  contain the route remark, the page operation's curated remarks, a link to the page operation,
  and the effective summary, in that order; its documentation has no separate curation target.
- An internal-raw family emits its clients sealed and internal — internal operation methods and
  handle factory — under raw type names, while the root client keeps the public family accessor its
  hand-written door answers. An internal-raw family may opt out with `"rootAccessor": false`: the
  root client then declares no accessor for it, and its hand-written owner constructs its raw
  clients. These clients carry no mocking seam: no mocking constructor, non-nullable fields, plain
  accessors, and no `PipelineOrNull`, since nothing can construct them without a pipeline. Only such
  a family may carry a document-declared request header: an optional, non-deep-object, unformatted
  string, plain or null-wrapped. It emits as an optional trailing method parameter and travels the
  declared-header channel into the pipeline. The value stays a caller concern and never enters
  curation or generated code; a header-bearing operation forgoes the cursor-enumeration companion
  (ADR-0013, ADR-0021).
- A query binds the `ListRequest` base by inclusion: it must carry the admitted optional `limit`
  (typed `int` by its row), `order`, and `cursor` parameters in their admitted shapes, and every
  further optional parameter binds beside them as its own request property. A missing spine member,
  or one whose schema is not the admitted shape, keeps the request flat and unpaginated.
- A cursor-list operation emits an additive `Enumerate*Async` companion only when binding proves the
  admitted `ListRequest` query, `ListCursor` response, item collection, and operation signature, and
  the query declares no required parameter — a continuation must be constructible from no request at
  all. Generated response adapters project page items, the opaque next cursor, and the continuation
  request into one hand-written traversal core. Method names, descriptions, and upstream source do
  not independently confer pagination semantics (ADR-0013, ADR-0017).
- A query parameter binds by shape. For a supported query shape, a required parameter becomes a
  `required`, non-nullable request property and makes the request itself a required method and
  route argument; an optional parameter binds nullable and is omitted from the wire when unset,
  whether or not its schema admits JSON null. A query member's description is the parameter's own,
  then the parameter schema's, then its resolved target's, so an optional parameter documents itself
  the same with or without a null arm.
  A plain string binds as the integer its `queryParameterTypes` row names, where upstream's server
  decodes it as a number and upstream's generated client takes one, or as a string under a
  reason-bearing `stringQueryParameters` row; a plain string with neither row fails generation, and
  a row whose parameter the document now declares as a number, or no longer carries, fails it too
  (ADR-0037). The integer travels as its invariant decimal text and the server enforces its range.
  The spine's own value sets (list order, the parent-session filter) and the optional deep-object
  location selector, plain or null-wrapped, bind their spine types. The exact true/false text binds
  `bool?` for an optional parameter and `bool` for a required one, and the route builder writes
  lowercase `true` or `false`; an unset optional is omitted. Any other supported string enum
  becomes a generated extensible enum. The route builder writes its spelling as given and refuses a
  default value with no spelling. A value-or-list of such an enum binds a read-only list, written as
  one key per element and nothing for an unset or empty list. A single-value string `enum` binds
  this way only as the query parameter's own inline, unformatted `type: string` schema. A `const`,
  a reference to that single-value schema, a wrapper around it, or a list of it does not qualify
  for this rule. Every other unsupported query shape refuses by name.
- The SSE engine remains hand-written runtime behavior; generated stream methods bind their route,
  payload, frame, declared failure event, typed cause, and statuses from the pin. Cause models,
  converters, array metadata, and adapter metadata pass through the same emitted registry and
  System.Text.Json source-generation compile proof as payload models (ADR-0008, ADR-0015).
  The Events door captures local selection instead of forwarding its request/options to a raw
  subscribe call. Its attempt source uses the generated route without Types and the generated
  adapter directly on StreamPlane, retaining every status, framing and materialization wall.
  Reconnecting operations are refused by the generic stream entry; no alternate one-shot Events
  stream is exposed. Other generated streaming operations keep their existing one-shot semantics.
- Exclusion is reserved for transports the HTTP pipeline cannot carry, such as a WebSocket upgrade.
  Every excluded operation is fingerprint-pinned so protocol drift forces review (ADR-0008).
  The client-MCP attach is transport-owned and fingerprint-pinned; its connect-token POST is
  generated internal-raw HTTP, exposed through the hand-written extension rather than excluded.
- Unknown response media types fail generation. Supported non-JSON response bodies follow the
  fail-closed content-type-to-payload mapping recorded by ADR-0008. An `application/octet-stream`
  success whose schema is `string` with `format: binary` binds a binary envelope: the buffered
  bytes as `Content` (`ReadOnlyMemory<byte>`) and the server's `Content-Type` as `ContentType`,
  materialized without a charset decode; its error statuses keep their JSON bodies (ADR-0029). A
  required `application/octet-stream` request body with the same schema binds as the caller's
  `Stream`, which a standalone query record never absorbs: after the record when the record has a
  required member, and before it when the record has none.

## Serialization and Native AOT

System.Text.Json source generation is mandatory. The generator emits the single serializer
registry used by product code; reflection fallback is not a product path. `IsAotCompatible` is
enabled on every modern target the packages build (`net10.0` and later), where the platform supports
that contract, as a target-framework range rather than a named target (ADR-0003).

**A model works in an application's own JSON context.** An internal converter cannot be named by the
source generator of another assembly, so an enum, a union and a structural union carry
`[JsonConverter(typeof(OpenCodeJsonConverter))]` and, beside it, an internal `[ModelConverter]` that
names the real one. The public converter creates the internal one. The internal attribute stands on the
model, so trimming keeps only the converters of the models in use; one table of all converters would
keep them all. `OptionalJsonConverter` does the same for `Optional<T>` members through a generated
table, because an attribute on a member cannot be read there. The two are the only public converters,
and they are hidden from the editor's suggestions, because no user has to type them.

The converted union variants' generated readers preserve the registry's materialization rules.
Their concrete-record metadata remains registered for writes and canonical failure reporting.
Prefix-tagged variants, open-model records, unconverted variants and unconverted nested records
continue to use metadata; generated readers add no reflection fallback or public API.
Each reader dispatches its members through fixed groups of twelve over a state struct, so `Read`
grows by one group call per twelve members and no other method grows with a record's width except the
construction: the object initializer that sets every required member keeps a reader within the
analyzer wall up to 65 members.
A base64 binary member reads a JSON null through its registered converter, as the metadata path does.

A success body that wraps one non-nullable payload is read without materializing its envelope:
`EnvelopePayloadReader` finds the payload's member and hands it to the payload's generated reader, or
to its own converter when it has none. The five small answers that `AnswerReaderPolicy` lists have
generated readers for every closed record inside them (ADR-0039), and any other answer that holds one
of these records uses the same reader. The policy also lists records that a large answer holds many
times: `ConfigModelCost`, the price of a model. An arm of a structural union that holds one such record,
or a list of them, calls the reader instead of starting the serializer again. A body that a reader
refuses is read again through the metadata, so
every refusal keeps that path's exception, message and path. Envelopes with a cursor or a location
beside the payload, and those whose payload may be null, keep their metadata.
