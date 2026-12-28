# Client Runtime Architecture

Date: 2026-12-23

Canonical current rules for client construction, transport ownership, API errors, streams, and the
local server launcher. Protocol and generated-model rules live in
`protocol-and-generation.md`.

Every behaviour in this document that the SDK implements by hand follows upstream's first-party
behaviour at the pin as a north star, with the Bun build as the reference runtime; a fix takes the
shape upstream's behaviour has. A divergence is the maintainer's decision, never an implementer's:
work that finds upstream's behaviour wrong or unworkable stops and brings the evidence to the
maintainer (`docs/engineering/deviation-protocol.md`). An approved divergence is either the
idiomatic .NET form of the same contract, measurably safer or more robust, or a superset of
upstream's behaviour. Each one is listed, with its reason, in the section it concerns (ADR-0031).

## Construction and transport ownership

- `OpenCodeClient(OpenCodeClientOptions)` is the only public construction path (ADR-0010).
- By default the SDK owns a singleton-friendly transport and disables automatic redirects on every owned
  handler. A surfaced 3xx is an undeclared protocol response, never a route, authority, method, or
  credential transition the SDK follows implicitly. Modern targets use `SocketsHttpHandler` with a
  120-second pooled connection lifetime and a 3-second pooled idle timeout. Downlevel targets
  configure the endpoint-and-proxy `ServicePoint` with an effectively unbounded connection limit,
  the same 120-second connection lease and the same 3-second `MaxIdleTime` before construction and
  before an owned send, unless one that went out less than a second ago did so. That avoids both
  long-lived stream starvation and stale endpoint retention without mutating process-global defaults.
  The platform drops a `ServicePoint` whose last connection ended its `MaxIdleTime` ago, and the next one
  starts with the platform's defaults, two connections among them; a second is shorter than that. The
  endpoint-scoped `ServicePoint` itself is process-shared, so this policy also governs other process
  traffic to the same endpoint-and-proxy pair (ADR-0010). For up to a second a call can go out without
  these settings when other code changes them, when the default proxy changes and with it the
  `ServicePoint`, or when a call falls into the moment in which an idle one is dropped.
  - Recorded divergence: upstream's client leaves fetch's default `redirect: "follow"`
    (`packages/client/src/promise/generated/client.ts:370-382` at the pin), and the SDK-owned handler follows no
    redirect (`CreateOwnedHttpHandler` in `src/OpenCode.Sdk/Internal/Transport/TransportPolicy.cs`). Reason: .NET's redirect handling removes `Authorization` on every redirect, a
    same-origin one included (observed on .NET 11 with `SocketsHttpHandler`), while upstream's
    reference runtime keeps it on a same-origin redirect and removes it only across origins
    (observed on Bun 1.4.4). A redirect the SDK followed would reach its target without the
    credential and surface there as a misleading 401. Reversal trigger: .NET keeps `Authorization`
    on a same-origin redirect.
    A caller's handler decides redirects instead: following them matches upstream's fetch, but a
    surfaced 3xx is still refused. Disabling redirects is recommended.
  - An address on this machine never goes through the environment's proxy: not in the owned transport, not in the
    discovery probe, and not in a `ClientWebSocket` that the SDK creates (maintainer's decision, 2026-12-25). This
    machine is what `Uri.IsLoopback` says from the letters of the address, `localhost` or a loopback IP address,
    without a lookup. Upstream's CLI and desktop do the same: the CLI adds `127.0.0.1,localhost,::1` to `NO_PROXY`
    when it starts (`packages/cli/src/index.ts:22-33` at the pin), and the desktop's client takes no proxy for such an
    address (`packages/desktop/crates/opencode-kit/src/client/http.rs:168-192`). Upstream's client library leaves it
    to its application; the SDK decides for its own connections, because a library does not change
    its process's environment. .NET Framework skips the proxy for this machine by itself. A caller's `HttpHandler` or
    `WebSocketFactory` keeps its own proxy.
- `OpenCodeClientOptions.HttpHandler` is read once at construction. Null keeps the owned transport;
  otherwise every HTTP request and event-stream connection uses it through an SDK-owned
  `HttpClient` with infinite `Timeout`. Disposal releases that wrapper, never the caller's handler.

  | Concern | Owner with a caller's handler |
  |---|---|
  | Connections, pooling, proxy, TLS, certificates, HTTP version | Caller, as upstream's fetch |
  | Redirects | Caller; surfaced 3xx responses remain refused |
  | Connection lifetime / idle timeout | Caller; 120 s / 3 s are recommended |
  | Windows loopback connect / downlevel `ServicePoint` setup | Not applied |
  | Progress window, cancellation, disposal, status walls, errors, SSE framing/reconnect, buffering, headers | SDK |

  Terminal and default client-MCP upgrades use the same handler on `net10.0` and `net11.0`, through
  a non-owning invoker. A socket from a caller's `WebSocketFactory` keeps its own transport on every
  target. Terminals, client MCP and the browser tunnel take one, as upstream's clients let the caller
  supply the socket (`packages/client/src/solid/pty.ts:52,79` and `packages/client/src/mcp.ts:11,72` at
  the pin); upstream's `fetch` option has no effect on a socket either. Without a factory, `net472` and
  `netstandard2.0` keep the socket's own transport because they cannot accept an invoker; revisit if
  those assets gain that API.
- The idle timeout keeps the transport from reusing a socket the server has already closed. The
  pinned server sets `keepAliveTimeout` to 60 000 ms (`packages/server/src/process.ts:262-264` at
  the pin) and advertises the HTTP/1.1 hint `Keep-Alive: timeout=60`
  (`packages/server/test/process.test.ts:371-408` at the pin). The SDK configures its owned
  transport's pooled-connection idle timeout as 3 seconds where the handler honors the setting.
  That value is the SDK's current behaviour; it is not derived from the hint. Reads and writes
  share the pool. Keeping a short idle timeout preserves the margin for writes to servers that
  advertise a 5-second idle timeout, at the cost of reconnecting sooner on relayed links. Revisit
  it if the server's hint changes or the transport can set a separate write limit. The SDK's live
  test pins the exact header on the uncredentialed response, which is a `401` from the SDK-owned
  test server, so a pin refresh that changes the hint asks for a review of the value. Upstream's
  first-party clients bound idle reuse by different mechanisms:
  - The JS client sets no idle limit of its own and uses the runtime's `fetch`; a `fetch` or agent
    the caller supplies can behave differently. By default undici, the `fetch` under Node, sets its
    idle timer to the server's hint minus a 2-second threshold, clamped by its maximum keep-alive
    timeout (nodejs/undici v7.30.4 `lib/dispatcher/client-h1.js:671-682` and
    `lib/dispatcher/client.js:253-255`). Bun's `fetch` ignores the hint, because its
    response-header loop has no `Keep-Alive` branch, and evicts a pooled socket when the server's
    FIN arrives (oven-sh/bun bun-v1.4.4 `src/http/lib.rs:5010-5103`,
    `src/http/HTTPContext.rs:333-342` and `:1605-1643`).
  - The native desktop client (`ureq`) sets fixed idle limits of its own. It reuses an idle
    connection for at most 30 s for reads and 4 s for writes
    (`packages/desktop/crates/opencode-kit/src/client/http.rs:89-97`, applied at `:167-171` and
    `:685-686` at the pin). A `GET` or `HEAD` whose first attempt fails with a stale-socket error
    is retried once on a fresh socket, only before response headers arrive and only when no timeout
    is set or its timeout still has time left (`:114-143`, called at `:315-325`).

  The .NET handlers and the SDK's setting:
  - **.NET Framework**: the SDK applies the value as `ServicePoint.MaxIdleTime`. `HttpWebResponse`
    decides whether to keep a connection from the HTTP version and its `Connection` and
    `Proxy-Connection` headers (microsoft/referencesource ec9fa9ae
    `System/net/System/Net/HttpWebResponse.cs:335-380`); `ServicePointManager`'s default idle queue
    is 100 seconds (`System/net/System/Net/ServicePointManager.cs:67`).
  - **Modern .NET**: `SocketsHttpHandler` applies the configured idle timeout when it scavenges the
    pool. Separately, when it checks a pooled connection out, it rejects one past the hint minus one
    second and checks whether the server has already closed it (dotnet/runtime v10.0.16
    `src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/ConnectionPool/HttpConnectionPool.cs:964-986`,
    `src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/HttpConnection.cs:1349-1360`
    and `:126-189`).
  - The `netstandard2.0` asset running on a modern .NET runtime can't take the setting, because its
    `HttpClientHandler` exposes no idle timeout and ignores `ServicePoint`. It keeps the runtime's
    own limits. No CI leg runs that combination.
- The `(HttpClient, options)` constructor is internal friend-assembly surface for this repository's
  tests and benchmarks. There is no public transport-injection constructor (ADR-0010).
- `OpenCode.Sdk.Extensions` registers one singleton root client and every sub-client, each only when
  the container does not already hold that service type, so a consumer's earlier registration wins.
  Default sub-clients resolve from the registered root. It does not use `IHttpClientFactory` or
  depend on `Microsoft.Extensions.Http` (ADR-0010).
- An option upstream's first-party client declares, including transport and request headers, is admitted as parity
  without a consumer request, and lands as an option (ADR-0040). Any other seam requires a concrete
  consumer need and a deliberate design; omission is reversible because a future public seam is
  additive (ADR-0010).
- Pipeline retry, telemetry and hooks are not part of `1.0.0`; each can land later as an addition
  through the policy roster (ADR-0018) under two rules. A new capability is off by default, so an
  existing call behaves as before until the consumer opts in; retry in particular never starts
  retrying a call that did not ask for it. `OpenCodeClient(OpenCodeClientOptions)` stays the only
  public construction path, with today's transport and server ownership, so a capability arrives
  as a new option or a new type and never as a changed constructor. The two waits,
  `Plugins.WaitForPluginsAsync` and `LanguageModels.WaitForDefaultAsync`, are described under
  [Error channels](#error-channels).
- Client options are snapshotted at construction. Explicit-endpoint construction reads no process
  environment variable; consumers resolve their own configuration. The path lookup used by
  `OpenCodeServer.DiscoverAsync`, `OpenCodeServer.FindIncumbentAsync`,
  `OpenCodeServer.ShutdownPersistentPtyAsync`, `OpenCodeServer.StopAsync`,
  `OpenCodeServer.EnsureAsync`, the non-explicit paths of `OpenCodeServer.ResolveAsync`, and the
  `OpenCodeServiceConfiguration` operations uses `XDG_STATE_HOME`, `XDG_CONFIG_HOME`,
  `OPENCODE_CONFIG_DIR`, and the user profile (`USERPROFILE` on Windows, `HOME` elsewhere, with the
  platform profile folder as fallback). Those roots locate the registration and service-config
  files. For discovery the registration is the complete endpoint-and-credential contract;
  `FindIncumbentAsync` takes its endpoint from the caller's `url` and only the id, credential, pid
  and version from the registration. This lookup does not select credentials from an `OPENCODE_*`
  variable. Configuration operations also compose the launcher seams, which snapshot the whole host
  environment; `EnableRemoteAsync` passes that environment, with its `Environment` option layered
  over it, to the CLI. Its command lookup uses the process's `PATH` and `PATHEXT`, as the standalone
  launcher does. The CLI environment overlay does not redirect the SDK's own config lookup.

`Pipeline` owns construction, the policy roster, the one-shot plane and disposal orchestration.
Its Events-neutral `RegisterOwned(IDisposable)` hook lets a hand-written family door register a
root-owned resource. Registration and disposal share one atomic start boundary: later registration
throws, and a later or concurrent disposal returns immediately, even while the first cleanup is held.
The first disposal takes the owned list and disposes it once in reverse registration order, before
beginning lifetime cancellation and the existing transport/lifetime cleanup chain. Nested finally
blocks preserve cleanup when an owned dispose fails; a later failure masks an earlier one.
`ClientLifetime` owns root admission state and the saved lifetime token; `PipelineExchange` creates
messages and dispatches them through that roster. `StreamPlane` owns a single stream's opening,
status and media walls, framing and response lifetime. The Events door composes one `SharedEventFeed`
and registers it with the pipeline. The feed owns source generations, subscriptions, coalescing state
watchers and the runner ledger. `EventSourceRunner` reads physical attempts independently of consumer
pulls, using `StreamAttempt` for their windows. Every source callback is identity-fenced under the
feed gate; cancellation and resource cleanup run after the gate. Retired runner and worker-cancel
tasks remain observed, and a source's CTS is released only after both complete. A retired cancel
failure is recorded and dropped. Synchronous root disposal fences mutation, not runner completion.
`OperationTraits` supplies per-operation rules once through `OperationRequest.Describe`; the exchange
resolves the message's network window from those carried traits.

### Request headers

- `OpenCodeClientOptions.Headers` is a pre-created, empty, ordinal case-insensitive dictionary,
  copied and validated once at construction. `OpenCodeRequestOptions.Headers` is an optional
  read-only dictionary, validated and copied at the call's start before sending; each cursor page
  is a separate call with its own snapshot (ADR-0040). The event subscription refuses a per-call set
  (Event feed, below).
  Case-equivalent names within a per-call set join in insertion order with `", "`.
- Later steps replace a name: (1) SDK `User-Agent`; (2) client-wide headers; (3) SDK `Authorization`
  from credentials, `x-opencode-directory` from merged location, and operation-declared headers;
  (4) per-call headers. This follows upstream's `prepare` merge
  (`packages/client/src/promise/generated/client.ts:363-369` at the pin).
- Construction refuses `Authorization` with a non-null `Password` (not `Username` alone), and
  `x-opencode-directory` with a non-null `Location`, with an `ArgumentException` naming both
  members. Names compare ordinally, case-insensitively. Without those conflicting members both
  headers are accepted; a per-call `Location` can replace the client-wide directory header.
- Invalid HTTP token names, null values, and values containing NUL (U+0000), CR, LF or any character
  above U+007F are refused with `ArgumentException`. Each entry's name is validated before its
  value; a value refusal names
  the header and the zero-based position of its first refused character, never the value. A null
  value refusal names the header without a position.
  Upstream builds a fetch `Headers` object from every header set
  (`packages/client/src/promise/generated/client.ts`, `prepare`, at the pin); fetch `Headers` refuses
  NUL, CR and LF in values, so refusing those matches upstream.
  - Recorded divergence: upstream admits U+0080-U+00FF as Latin-1, but on `net10.0` and `net11.0`
    `SocketsHttpHandler` sends ASCII-only header values by default and fails such a request
    mid-send. The SDK refuses them at the option, on every target. Reversal trigger: if the SDK gains a header-encoding option, values above 0x7F are admitted per that option.
- Content headers from either caller set replace the content's values when content exists.
  - Recorded divergence of form: on a request without content they are dropped, because
    `HttpRequestMessage` cannot carry content headers. Upstream's fetch headers can carry them.
    Reversal trigger: if `HttpRequestMessage` can carry a content header without content.
- The client-wide set reaches every HTTP operation, stream open (each attempt of the shared event
  feed included) and cursor page; the per-call set reaches the same except the event subscription.
  Neither reaches terminal WebSocket upgrades (as upstream's terminal sockets carry no caller
  headers), which send only the `Password` credential, nor the background-service info probe,
  which is not a client.
- `OpenCodeClientOptions.MediaReferences` is an experimental, construction-time opt-in, off by
  default. On `session.message.list` (every cursor page included), `session.message.get` and
  `session.inbox.list` only, decoration sets `X-OpenCode-Capabilities: experimental-media-uri`
  after per-call headers, replacing rather than appending any caller value. The operation trait
  rides the message, not the document-declared header channel. `OpenCodeRequestOptions.InlineMedia`
  omits this automatic write; it never removes a caller's own header. The session location's
  `experimental.media_blob` setting decides whether stored media actually stays a reference.

### Location

- `LocationSelector` addresses a directory only. `OpenCodeClientOptions.Location` is the ambient
  default, snapshotted at construction into a precomputed `x-opencode-directory` header.
- `OpenCodeRequestOptions.Location` overrides that directory per call. A set `Directory` wins;
  a null selector or directory inherits the ambient value. Blank values are refused, so a caller
  can inherit or replace the ambient directory but cannot clear it for one call.
  `event.subscribe` is the exception: it accepts a per-call Location but does not send it; its
  shared source sends only the client's ambient header snapshot.
- The directory is percent-encoded before it rides the header; the server percent-decodes it.
  This applies to both the ambient snapshot and per-call overrides, including Unicode paths.
- An operation's declared `location[directory]` query is a separate channel, emitted by
  `QueryStringBuilder.AddLocation`. It does not participate in the ambient/per-call header merge.
- The server ignores the directory header on operations that resolve location from a session
  or do not resolve location. Apart from the shared event source's ambient-only rule, the SDK sends
  the merged header uniformly and adds no per-route validation.
- The pinned server has no workspace targeting channel, so none exists in the public selector or
  in the header/query serializers. A generated wire model may still contain a workspace ID
  when its own pinned component declares one; that is not a request-targeting channel.

## Internal-raw family ownership

- The normal PTY family's **public** surface is hand-written:
  `PtysClient` and `PtyClient` live in `src/OpenCode.Sdk/Ptys/` as ordinary hand-written code,
  and the generator emits `PtysRawClient`/`PtyRawClient` internally beside them under the
  `internalRaw` curation emission. Everything else the family needs — routes, query shapers,
  response adapters, status verdicts, wire models, envelopes, and serializer metadata — stays
  generated, so route, status, and schema drift still breaks compilation locally (ADR-0021).
- The hand-written client classes keep the protected mocking constructor, `virtual` members, and the
  `MockSeam` guard. The PTY doors delegate once into their raw twins and add the knowledge generation
  may not import. The Events door owns sharing and local selection over a generated route and adapter.
  The client-MCP token extension constructs its raw client from the Experimental client's pipeline;
  its public composition belongs to [Client-hosted MCP](#client-hosted-mcp).
- `CreateConnectTokenAsync` and `CreateClientMcpConnectTokenAsync` carry that knowledge.
  The server's connect-token handler requires a
  fixed `x-opencode-ticket` value that exists only in upstream implementation source, which
  ADR-0013 forbids importing into generation; the constant therefore lives in the hand-written
  door alone and is never a caller's argument, never in curation, and never in generated output.
  The request's `location` query — not the ambient directory header — fixes the scope the ticket is
  minted for.
- **Declared headers are the runtime channel that carries it.** An operation's document-declared
  header parameters ride `PipelineMessage.DeclaredHeaders` (`IReadOnlyList<DeclaredHeader>?`),
  written by `Pipeline` from the value the generated raw method collected and read by
  `RequestDecorationPolicy`, which adds absent request headers with `TryAddWithoutValidation` and
  removes an existing name before adding its replacement, as for the directory header. The policy
  never learns a family or a header name, so no operation's knowledge leaks into it. This is not a
  general header facility: the channel is assembly-internal,
  only generated internal-raw methods feed it, and only a parameter the pinned document declares
  ever becomes an entry.
- The Events family also follows this pattern: `EventsClient` is hand-written over the generated internal
  `EventsRawClient`, under the same `internalRaw` emission (ADR-0021). Its subscription signature is
  unchanged; the shared feed opens the generated route and adapter directly through `StreamPlane`.
  `Pipeline.ExecuteStreamAsync` refuses reconnecting operations, after disposed/argument/options
  checks and before any request, so the raw method cannot become a one-shot alternative. The
  `event.subscribe` traits row remains. The raw endpoint, routes, adapters, wire models and serializer
  metadata remain generated (ADR-0041).

### PTY WebSocket session

- `PtyClient.ConnectAsync` opens `PtySession`, the family's live working object: `ReadAsync`
  enumerates `PtyFrame` values, `WriteAsync` sends input, and `DisposeAsync` closes. The caller
  owns disposal of the session; peer closure and transport failure can also end the connection.
- **Transport divergence.** This is one of the three public SDK doors that do not ride the HTTP
  pipeline (the persistent PTY session and client-hosted MCP connection are the others;
  the background-service info probe is an internal fourth). The upgrade uses `HttpHandler`, when
  set, on modern targets, but the socket's own transport downlevel, as specified under Construction
  and transport ownership. The pipeline's
  progress window does not govern a PTY session. Its construction-time `ConnectionSnapshot`
  carries the normalized endpoint, Basic credential, ambient location, and caller's handler.
- **Authentication.** The Basic credential rides the upgrade request's `Authorization` header. The
  API's authentication middleware skips credentials only for a URL carrying a non-empty `ticket`
  query, so a header-authenticated upgrade is the designed non-browser path. The SDK never mints a
  ticket for its own connection — a single-use 60-second credential in a URL that reaches logs is
  strictly worse than the header the client already holds. `CreateConnectTokenAsync` stays the
  public door for handing a browser one, and `PtyConnectOptions` deliberately has no ticket member.
  - Recorded divergence, for both terminal families: upstream's terminal client mints a ticket for
    every socket and sends it in the URL (`packages/client/src/solid/pty.ts:65-73` at the pin),
    because the browser `WebSocket` API cannot set request headers. Reason:
    `ClientWebSocket.Options.SetRequestHeader` exists on every shipped target
    (`src/OpenCode.Sdk/Internal/Terminal/ClientTerminalWebSocket.cs:26`), so the SDK sends the
    header and keeps the credential out of URLs; the ticket door stays public for browser callers.
    Reversal trigger: the server stops accepting header authentication on an upgrade.
- **Address.** `http`/`https` become `ws`/`wss`; the path is `/api/pty/{ptyID}/connect`. The query
  carries the merged location as `location[directory]` plus `cursor` when
  set, built through the same `QueryStringBuilder` every generated route uses. The connect scope
  must resolve identically to the scope the token door resolved.
- **Location merge.** `PtyConnectOptions.Location` merges over the ambient location member by
  member, with exactly the sealed semantics `RequestDecorationPolicy` applies on the header
  channel: per-call wins, null inherits, no clearing. `LocationMerge` states that rule once for
  the query channel; the policy keeps the equivalent fused form so the ambient directory's escape
  stays computed once.
- **Cursor.** Omitted replays the full retained buffer, `-1` attaches live-only, and a value at or
  above zero resumes from that absolute output cursor. The server accepts only JavaScript safe
  integers at or above `-1` and silently coerces anything else to omitted, so `PtyConnectOptions`
  refuses an out-of-range value rather than letting a resume become a full replay.
- **Failed upgrade.** A missing PTY, or a `Location` naming a directory that does not exist, answers
  plain HTTP 404 before upgrading; a rejected credential or origin answers 401/403. A failed upgrade
  has no response spine, so it cannot ride ADR-0007's envelope machinery: the transport plane is the
  honest channel and every case throws `OpenCodeTransportException` naming the PTY and the cause.
  Modern targets read the status from `ClientWebSocket.HttpStatusCode` (enabled by
  `CollectHttpResponseDetails`), and .NET Framework carries it in the inner `WebException`. The
  `netstandard2.0` asset on .NET cannot read it, so there the failure names the connect context
  instead of guessing a status. `platform-and-packaging.md` owns the target-framework detail.
- **Frames.** Server output rides text frames and decodes as `PtyOutputFrame`. The one binary
  control frame is a `0x00` marker byte followed by UTF-8 JSON `{"cursor": n}`, sent once after
  replay, and decodes as `PtyCursorFrame`; a control body that is not a JSON object carrying an
  integer `cursor` is a protocol failure. A binary message that does not start with the marker is
  ordinary output. Output is decoded with **replacement**, never fatally: the server chunks its
  replay at 64Ki UTF-16 code units, so a chunk boundary can split a surrogate pair.
- **Input.** A terminal's Enter key is carriage return (`\r`); `WriteAsync` sends exactly the
  bytes it is given, so a caller that uses the raw door must end the line with `\r` — `\n` renders
  the text but never submits it on the Windows console host . `SubmitAsync` is
  the door for one command: it sends the line plus `\r` through the same serialized send path, and
  refuses a line carrying `\r` or `\n`, because one submit is one Enter and an embedded break
  would submit a command the caller did not write. An empty line is a bare Enter, and nothing else
  about the line is transformed.
- **Close.** 1000 ends the enumeration normally — the process exit code is not on this wire, so a
  reader that needs it calls `GetAsync`. 4404 means the session was not found or had already
  exited and throws with the reason; because an exited PTY still upgrades cleanly, that failure
  surfaces on the first read rather than on connect. Any other close is an abnormal close, and a
  socket fault maps through `FailureClassification`'s PTY WebSocket phases.
- **.NET Framework close-code limit.** There, a server close with 1012, 1013 or 1014 raises a
  `WebSocketException` (native error `0x83760002`) and leaves the socket `Aborted`; .NET 10 and
  later receive the close normally. Both terminal families still end in
  `OpenCodeTransportException`, but on .NET Framework it is the socket-fault mapping, which carries
  the `WebSocketException` instead of the close code and reason. Client-hosted MCP retries either way.
- **Concurrency and reading (both terminal families).** One active public read enumeration is
  allowed; a concurrent second reader throws `InvalidOperationException`. A connection-owned
  receiver assembles complete messages into an unbounded `Channel<TFrame>` independently of
  public enumeration. Canceling or disposing an enumerator ends only that consumer; another
  enumeration may continue on the same otherwise healthy connection. The queue retains only
  undelivered frames, and can grow when consumers are absent or slow. It is unbounded, as
  upstream's live path is: an unbounded per-connection outbox. The normal PTY replay buffer is
  bounded at 2,097,152 UTF-16 code units, not bytes. A queued frame of either family retains about
  1 byte per byte of output: a `PtySession` frame keeps the received UTF-8 and decodes `Text` on its
  first read. So an absent consumer of a verbose build (about 250,000 mostly ASCII characters a
  second) grows by about 15 MB a minute.
  Connection termination delivers the valid queued prefix before normal completion or the recorded
  transport/protocol error. Later readers observe the same terminal outcome; consumer cancellation
  does not erase it.
  A frame already selected for delivery may win a race with cancellation.
- **Explicit disposal (both terminal families).** The session owns its socket and receiver.
  Disposal rejects new sends, wakes waiters, attempts bounded graceful close, then tears down
  the socket and awaits owned I/O completion. It releases unread queued references without
  waiting for consumer processing. Concurrent disposal calls await the same cleanup. Reads
  after disposal are empty; writes after disposal throw `ObjectDisposedException`. A pending
  read ends normally unless its own cancellation was already observed first. Expected graceful
  close failures do not prevent hard cleanup. The graceful-close bounds are separate waits
  for send admission and close-output; they are not one total budget or the send-timeout setting.
- **Send timeout (both terminal families).** `PtyConnectOptions.SendTimeout` and
  `PersistentPtyConnectOptions.SendTimeout` configure a fixed total budget for each WebSocket
  input or resize send, including serialization wait. Their default is 30 seconds. The option
  accepts 1 millisecond through `TimeSpan.FromMilliseconds(int.MaxValue)`, inclusive, is captured
  at connect, and never travels on the wire. Progress does not restart the budget. Expiry before
  socket entry fails only that call; interruption during physical send terminates the attachment
  because delivery is uncertain. Caller cancellation reports `OperationCanceledException`;
  SDK expiry reports `OpenCodeTransportException` with a timeout cause. No send is retried.
  This setting does not govern connection establishment, HTTP operations, idle time, command
  execution, or disposal.

### Persistent PTY family

- The persistent PTY family carries the same ownership: `PersistentPtysClient` and
  `PersistentPtyClient` live in `src/OpenCode.Sdk/PersistentPtys/` as hand-written code over the
  generated `PersistentPtysRawClient`/`PersistentPtyRawClient` beside them, under the same
  `internalRaw` curation emission, with routes, adapters, verdicts, wire models, envelopes, and
  serializer metadata all still generated (ADR-0021). Placement follows ADR-0019 over the group's
  `ptyID` handle parameter: the id-keyed operations sit on the bound handle, while the
  session-keyed `list`, `create`, and `read` and the unkeyed `handoff` and `shutdown` sit on the
  collection client with their route values as arguments, exactly as upstream flattens the group.
- **The doors.** `PersistentPtysClient` carries `ListPersistentPtysAsync(sessionId)`,
  `CreatePersistentPtyAsync(sessionId, request)`, `ReadAsync(sessionId, …)`, `HandoffAsync`,
  `ShutdownAsync`, and `GetPersistentPtyClient(ptyId)`; the handle carries `GetAsync`,
  `UpdateAsync`, `RemoveAsync`, `GetSnapshotAsync`,
  `CreateConnectTokenAsync`, and `ConnectAsync`. `HandoffAsync` and `ShutdownAsync` are
  server-lifecycle doors rather than terminal doors: the first prepares the daemon to outlive this
  server until a replacement claims it, the second stops the daemon and every terminal it owns.
  `CreateConnectTokenAsync` applies the `x-opencode-ticket` sentinel through the internal
  `PtyTicketHeader` both families share, since both connect-token handlers require the same value.
- **Connect and attach.** `PersistentPtyClient.ConnectAsync` opens `PersistentPtySession` and
  returns only after the server's `attached` frame, so `PersistentPtySession.Attachment` is always
  known: the attachment identity, the negotiated input protocol, the terminal as it stood, the
  granted role — which is not necessarily the role the request asked for — the resize generation,
  and the replay bounds. That frame is consumed at connect and never yielded to a read, and a
  server negotiating any input protocol but the framed one is a connect-time protocol failure. The
  upgrade is the same transport divergence the normal family's is; the address is
  `/api/experimental/persistent-pty/{ptyID}/connect` and its query carries no location, because
  this family's terminals are keyed by id alone. The wire spells exactly two roles, `controller`
  and `observer`; any other value — a JSON null included — is one of those member-level frame
  failures, never a default: the attachment reports the negotiated role faithfully. Observer input
  can take control, as described under Input below.
- **Bytes, not text.** Output rides binary messages, so `PersistentPtyOutputFrame.Data` is
  `ReadOnlyMemory<byte>` and nothing is decoded: a frame is free to split a multi-byte character,
  and a caller feeding an emulator writes the bytes as they are. A screen checkpoint — the
  terminal-escape stream that repaints a screen state — is bytes for the same reason, on
  `PersistentPtySnapshot.Checkpoint` and on the resize frame alike: base64 on the wire,
  `ReadOnlyMemory<byte>` in the SDK.
- **Frames.** `ReadAsync` yields a closed `PersistentPtyFrame` hierarchy — one named
  `PersistentPty*Frame` type each for the attached, output, replay-complete, resized, exited,
  controller-changed, title-changed, and foreground-process-changed messages — plus
  `PersistentPtyUnknownFrame`, which carries a control `type` this SDK does not know together with
  its raw body instead of failing the read, because the socket is an experimental surface that may
  grow kinds. The one exception is `keepalive`, which the server sends on an idle connection
  (`packages/server/src/handlers/persistent-pty.ts:332`): the receiver drops it before the queue,
  before and after `attached`, as upstream's clients ignore it. A body that is not a JSON object
  carrying a string `type`, and a known frame whose members cannot be read, are both protocol
  failures, reported apart because they mean different things.
- **Input.** `WriteAsync(ReadOnlyMemory<byte>)`, `SubmitAsync(string)`, and
  `ResizeAsync(cols, rows)` each send one binary message in the framed input protocol's layout —
  `[type u8][cols u16 BE][rows u16 BE][data]`, type 1 for input and type 0 for a viewport change —
  which the SDK negotiates on every connection and is the only protocol it writes. `SubmitAsync`
  carries the same one-line rule both families share: it UTF-8 encodes the line plus the carriage
  return a terminal's Enter key sends into one type-1 frame, refuses a line carrying `\r` or `\n`,
  and treats an empty line as a bare Enter. The outbound viewport expresses this attachment's local
  size intent. It starts at the attachment's size, and a successful `ResizeAsync` send changes
  the size carried by later input. An inbound resize report remains available to the consumer
  for rendering but does not overwrite that local intent. Header preparation, socket send, and
  successful resize-state publication share one serialization boundary, so each input carries
  a coherent size in send order. Input sent on a connection the server attached as an observer is
  accepted, and the server makes that attachment the controller.
- **Cursor.** `PersistentPtyConnectOptions.Cursor` is a relay to the connect query and nothing
  more. There is no live-only mode here: null replays from the oldest retained byte, and zero means
  the same rather than "replay nothing". The server accepts JavaScript safe integers at or above
  zero and answers HTTP 400 before the upgrade for anything else, so the option refuses an
  out-of-range value rather than spending a round trip on it. Per-frame offsets are not on this
  wire, so a resume anchors on the previous connection's replay-complete `EndOffset` or on the
  terminal's `Info.Output.Tail`; a cursor pointing at trimmed output is advanced by the server,
  which reports the gap through the attachment's replay bounds.
- **Close.** 1000 ends the enumeration normally. 4404 means the terminal does not exist, the
  `opencode-pty` daemon is unavailable, **or** a `Controller` attach without `Takeover` met another
  controller — one application code for all three causes, which a caller cannot tell apart from
  the wire — and because this family runs no pre-upgrade existence check it arrives before the
  `attached` frame, so `ConnectAsync` surfaces it rather than the first read. Any other close is
  abnormal.
- **Failed upgrade.** The connect query and the credential are checked before the upgrade: 400
  names the rejected query (the cursor is the value that can produce it), 401 and 403 name the
  rejected credential or origin, and any other status is named as the answer it was. There is
  deliberately no 404 arm even though the pinned document declares one — a missing terminal
  upgrades and then closes 4404.
- **Daemon facts a caller must know.** These terminals belong to the `opencode-pty` daemon rather
  than to the server process: the server spawns it as its own child, and the terminals survive a
  server restart through `handoff`. At the accepted pin the daemon ships darwin, linux and win32
  platform packages. Where it can't start, `create` — the one route that starts it — answers the
  declared 503 whose `service` is `opencode-pty`, while the rest take their daemon-absent arms:
  `list` an empty list, `read` and `handoff` a null payload, the id-keyed reads and writes a 404
  they share with an unknown id, `shutdown` a 204, and `connect` a 4404 close. `ShutdownAsync`
  ends every terminal the daemon owns, not one.
- **Shared core.** Both families' sessions run on the internal, family-neutral
  `TerminalSocketCore<TFrame>` — a connection-owned receiver with fragment reassembly, an
  unbounded consumer queue, serialized sends with per-call deadlines, bounded graceful close, idempotent disposal,
  and one active public read enumeration — and differ only behind
  three named seams: `ITerminalFrameDecoder<TFrame>` for what a message carries and
  `ITerminalClosePolicy` for what a close status means, both consumed by the core, and
  `ITerminalUpgradeFailurePolicy` for what a refused upgrade means, consumed by the shipped
  adapter at connect — before a core exists at all. The pipeline publishes the client's
  `TimeProvider` in `ConnectionSnapshot`; both connect paths pass it through their sessions to
  the core's send deadlines and send queue. Send admission and close-output each arm their own
  independent graceful-close budget on that same clock.

### Client-hosted MCP

- **Public door and ownership.** `ExperimentalClientMcpExtensions.ConnectClientMcp` extends
  `ExperimentalClient` and returns a caller-owned `ClientMcpConnection` immediately, without an
  upgrade, readiness or registration acknowledgment. The application opens the socket but is the
  MCP server; opencode is the MCP client. Root disposal does not own attachment disposal. The
  connection, options, tools, content, result, context, schema helper and extension methods carry
  `OPENCODE001`.
- **Responder.** The hand-written responder answers only `initialize`, `ping`, `tools/list` and
  `tools/call`, following `packages/client/src/mcp.ts` at the pin, not a general MCP implementation.
  It runs over `TerminalSocketCore<ClientMcpMessage>`, sharing fragment assembly, serialized sends,
  bounded close and SDK-owned I/O cleanup with the terminal doors. MCP sends have no deadline;
  neither terminal family's 30-second default changes. MCP failure text uses the shared core's
  `"MCP"` label; terminal diagnostics retain `"PTY"`.
  Each text WebSocket message carries one JSON-RPC value; binary messages, invalid JSON, non-object
  values and batches are ignored. A string or number id and a string method admit a request,
  without validating `jsonrpc`; notifications and responses receive no reply.
  - Recorded divergence: the client-MCP frame decoder accepts JSON nested at most 256 levels deep;
    deeper frames are ignored as invalid (`src/OpenCode.Sdk/Experimental/Internal/ClientMcpFrameDecoder.cs:16`).
    The bound keeps the responder's recursive formatting within a safe stack depth; upstream's
    parser has no limit.
- **Answers.** Initialize echoes any string protocol version, including empty, otherwise
  `2025-11-25`, advertises only `tools: {}`, and reports the supplied name with server version
  `1.0.0`. Ping returns `{}`. Tool listing preserves declaration order, omits unset descriptions,
  and merges manual schema fields over a default `type: "object"`; a caller's type wins.
  A supplied schema must be a JSON object; admission refuses other value kinds synchronously.
  Calls select the first exact-ordinal matching tool name. Only missing/null arguments become `{}`;
  other values pass unchanged, and `ai.opencode/sessionID` contributes context only when a string.
  Ordered text/image content and an explicitly false `IsError` are preserved; unset `IsError` is
  omitted. Handler exceptions and null results, content collections or content elements become
  message text with `isError: true`, not JSON-RPC errors.
  Unknown tools answer `-32602` with `Unknown tool: <name>` using JavaScript string conversion;
  unknown methods answer `-32601` with `Method not found: <method>`.
- **Work and capture.** Handlers take `(JsonElement args, ClientMcpToolContext ctx)`, with no
  cancellation token, and may overlap. Physical sends serialize; a reply stays fenced to its
  original socket, never transfers to a replacement, and an executed call is never replayed.
  Arguments and captured manual schemas are independently owned JSON values. Supplied collections
  remain shallow caller-owned references and must not be mutated while connected.
- **Reconnect and failure channels.** Peer closes, including 1000, 1011 (`attach failed`) and
  1012 (`location shut down`), and ordinary transport failures retry until local disposal.
  Delays are 500, 1000, 2000, 4000, 8000, 10000, 10000… milliseconds, as in
  `packages/client/src/mcp.ts:82-95` at the pin. Only `notifications/initialized` resets the delay,
  before request filtering; neither socket open nor the initialize answer resets it.
  Initial URI, factory and setup failures are synchronous; a supplied socket is cleaned up when
  setup fails. A later synchronous retry-factory/setup failure terminates retry, is observed on the
  internal loop completion and rethrown from the timer callback, not deferred until disposal.
  An uncaught callback exception can terminate the process. Ordinary asynchronous upgrade failures
  instead follow the retry schedule; failed upgrades dispose their socket before ownership transfer.
- **Close.** `DisposeAsync` stops admission and retry, retires the response gate and closes only
  this socket with 1000, joining SDK-owned I/O through the shared core's bounded graceful close and
  hard teardown. Concurrent disposals share cleanup completion. It performs no name-keyed HTTP
  removal. Neither disconnect nor disposal cancels or joins application handlers; their eventual
  result or fault remains observed, and late replies are dropped. Application work and the
  references needed to observe it may outlive disposal.
- **Address and credentials.** `ClientMcpOptions.Url` is an absolute base URL, defaulting to the
  root endpoint. The builder retains its base path and query, appends
  `api/experimental/client-mcp`, removes the fragment and sets `name`. It maps `https`/`wss` to
  `wss`, otherwise to `ws`; `http`, `https`, `ws` and `wss` are supported without changing root
  `EndpointPolicy`. With no override, `Location` merges over ambient location. With explicit `Url`,
  ambient location is not injected: only an explicitly supplied `Location.Directory` replaces
  `location[directory]`. Unrelated query entries, including tickets, retain order and multiplicity.
  Setting name/directory replaces its first occurrence and removes duplicates.
  Root Authorization is the default even for an explicit destination; `Headers` overrides it.
  An explicit `Url` therefore selects where that credential is sent. Neither client-wide nor
  per-call HTTP headers are copied into the handshake. `WebSocketFactory` supplies a fresh
  unconnected socket per attempt, owned by the SDK once returned; its transport is left untouched.
  Default sockets follow the handler rule under Construction and transport ownership.
  Options printing includes only the name, never URL or header credentials.
  Recorded divergences:
  - Root Authorization is supplied even to an explicit URL, unless overridden in `Headers`, so
    this door inherits its root client's authentication context like the terminal doors.
    Upstream's helper instead requires headers to be supplied explicitly.
  - Without an explicit URL, per-call location merges over the root's ambient location, preserving
    the SDK's inherit-or-replace location contract. Upstream's helper has no ambient client context.
  - Downlevel default sockets retain their own transport because their `ClientWebSocket` cannot
    accept an HTTP invoker. Modern targets reuse the root client's handler, as described under
    [Construction and transport ownership](#construction-and-transport-ownership).
- **Browser token door.** `CreateClientMcpConnectTokenAsync` extends `ExperimentalClient` and
  delegates once to generated `ClientMcpTokensRawClient.CreateConnectTokenAsync`, an accessor-free
  `internalRaw` subgroup, with `PtyTicketHeader.Sentinel` supplying `x-opencode-ticket: 1` through
  the declared-header channel. No public token subclient, root accessor or DI singleton exists.
  Its `ExperimentalMcpClientTokenRequest` carries required `Name` and optional `Location` in the
  query; that query, not the ambient directory header, fixes token scope. The normal HTTP pipeline
  targets the root endpoint with root credentials and retains request options, cancellation,
  declared API errors and `NoThrow`. The generated `ExperimentalMcpClientTokenResponse` retains the
  normal response spine and resolved `Location`; `ConnectToken` is the shared `PtyTicketConnectToken`
  with `Ticket` and `ExpiresIn`. Tickets are single-use, short-lived (60 seconds by default) and
  scoped to the name and resolved directory/workspace on the minting server. A ticket goes in the
  attachment base `Url` query, not a separate options member. Ordinary .NET attach uses headers;
  attach and retry never mint or refresh tickets, and an overridden attachment destination does
  not redirect token HTTP.
- **Metadata helper.** `ClientMcpSchema.FromType<T>(JsonTypeInfo<T>)` exports caller-supplied
  source-generated object or dictionary metadata through System.Text.Json's schema exporter.
  It sets only the root type to `"object"`, retaining nested nullability, required members,
  references and additional properties, and returns an independently owned `JsonElement`.
  Other metadata kinds are refused. It adds no dependency, reflection fallback, name validator
  or runtime argument validation.

### Browser tunnel

`ExperimentalBrowserTunnelExtensions.ConnectBrowserTunnelAsync` opens the tunnel of a browser that the
application has attached to a session, and returns a caller-owned `BrowserTunnelConnection`. It carries many
byte streams over one WebSocket. The connection, options, stream and extension methods carry `OPENCODE001`.

- **Opening.** As upstream's desktop does (`browser_rpc/tunnel/client.rs`): the browser plugin's
  `tunnel.ticket` RPC issues a single-use ticket, and the upgrade carries it in a header, never in the URL.
  Both requests name the same merged location, because the ticket is bound to it. A ticket for another
  protocol or path is not followed. `attach` stays with the application, because it changes what the agent
  can do.
- **One attempt.** The desktop makes up to six, but only after failures of the transport. The SDK reports
  the first failure, and the application decides (maintainer's decision, 2026-12-23). The ticket and the
  upgrade have 15 seconds each, as in the desktop.
- **Upstream.** `BrowserTunnelMultiplexer` follows `createClientMux` in
  `packages/plugin-browser/src/stream-mux.ts`, and the frames follow `stream-wire.ts` beside it, with the
  same windows, limits and refusals. The heartbeat has the same times, but sends only the tunnel's own PING,
  because .NET's `ClientWebSocket` has no ping to call. Control frames go first; then each stream sends one data
  frame in turn. A message that breaks the protocol ends the tunnel.
- **Socket.** It runs over `TerminalSocketCore<BrowserTunnelFrame>` with the label `browser tunnel` and no
  send deadline, because the heartbeat finds a server that takes nothing any more.
- **Bytes.** Received bytes stay in one rented array per frame until they are read. `WriteAsync` ends when
  its bytes are in frames, so the caller's buffer is copied once and a write waits as soon as the server
  gives no credit; upstream queues up to 256 KiB first. The wire is the same.
- **Streams.** They are asynchronous only. A clean end reads as 0 bytes, a broken stream throws
  `IOException`. Disposing a stream before both halves have ended tells the server to cancel it, as
  upstream does.
- **End.** `Completion` ends well only through `DisposeAsync`. Every other end, a close by the server
  included, fails it with an `OpenCodeTransportException` that names the reason. Upstream's `closed` never
  fails (maintainer's decision, 2026-12-23).
- **Older way.** A server with `browser_stream_tunnel` off, the default of a release, refuses the ticket
  with "Browser stream tunnel is disabled.". Only then, `BrowserTunnelCalls` makes one RPC call per step
  (`tunnel.open`, `read`, `write`, `close`) behind the same public types, with the desktop's limits of 15,
  no, 30 and 5 seconds. The server drops a connection whose write was interrupted and reports a clean end to
  its reader, so a write without an answer fails the whole stream here, and an end that arrives during a
  write waits for it. A read that its caller canceled stays, and the next read takes its answer, because
  those bytes have left the server; the desktop can lose them. Disposal waits for the closing calls, but
  does not detach the browser. `Completion` does not learn of a takeover.
  Recorded divergence: after a clean end the SDK sends one `tunnel.close` with an ID that no connection has. The
  server also answers a waiting read with a clean end when another browser takes over
  (`packages/plugin-browser/src/tunnel.ts`, `read`), and then refuses every call of the old one, so the refusal turns
  that end into a failure. Upstream's desktop does not ask. Reason: a cut answer must not look complete. Revisit when
  the server tells the two ends apart (maintainer's decision, 2026-12-24).

### Machine link

`OpenCodeMachine` in the `OpenCode.Sdk.Machines` package owns `experimental.machine.link`: the application is the
connecting side of upstream's `core/src/machine/link.ts` and answers the messages of `wire.ts` at protocol 3.

- **Handshake.** `Noise_XX_25519_AESGCM_SHA256` with Ed25519 identities. The server proves the key of the join string or
  the pairing first; only then does the machine send its own key and the join secret. Each step works once.
- **Cryptography.** X25519 and Ed25519 are our own on every target, and AES-GCM on those without `AesGcm` (ADR-0042). A
  peer key that gives the secret zero is refused, as upstream refuses it (`x25519.ts`). The check of a signature is stricter than
  upstream's: canonical encodings only, and no key of small order.
- **The rule for `Internal/Cryptography/`.** A secret decides no branch, no index and no address, so there is no lookup table.
  Choices are made with masks. Factors have 32 bits, both signed or both unsigned, and constants are multiplied by shifts,
  because a 32-bit process multiplies two 64-bit numbers in a runtime helper whose time depends on them. The checks of public
  data (`Ed25519.Verify`, decoding a point) may branch. When an operation ends, and when it refuses a text, its temporary secrets
  are wiped with `Secret.Wipe`, in `Internal/Link/` too. An exception that no caller can cause does not wipe, and managed code
  cannot reach a copy in a register.
- **The last message number,** 2^64 - 1, belongs to the change of the key. `LinkCipher` refuses it for a message, as upstream's
  `noise.ts` does.
- **What a change there needs besides the tests,** and so does a new major version of .NET. None of it runs in CI, because
  shared machines are too noisy and each compiler version writes other code. (1) List every conditional jump of these methods in
  the machine code: from `DOTNET_JitDisasm` on each modern target, where the files for the old targets are compiled for it without
  their `#if`; from a disassembler for a native build; and on .NET Framework, which prints no listing, by decoding each method
  from memory after `RuntimeHelpers.PrepareMethod`, in a 64-bit and a 32-bit process. Each must be a loop counter, a bounds check
  or a check of the runtime. In a 32-bit process, look also for calls of the 64-bit multiplication helper. On the old targets the
  comparison of tags comes from Polyfill (`FixedTimeEquals`): list it too. (2) Time X25519, signing, and AES-GCM with one fixed
  secret and with random ones, in mixed order and through the same buffer, at least 20,000 times: Welch's t between the two
  groups stays below 4.5, and a control with a deliberate branch goes far above it. (3) Compare 100,000 fresh random cases
  (`tools/oracles/link-cryptography.ts`).
- **Addresses.** Those of the join string, in their order, as WebSocket only. An address can be the server's, or the link
  itself, as upstream's CLI writes it. Upstream's Iroh is not offered (maintainer's decision, 2026-12-23).
- **Sending and receiving.** One loop receives. Each call answers for itself, one whole message at a time. The first frame
  or message that cannot be trusted or read ends both directions for good.
- **Limits.** 160 MiB of frames that wait, 320 MiB of messages whose calls have not ended, and eight reads at once. More
  ends the link.
- **Files.** `MachineFiles` answers with upstream's file contract (`core/src/environment/files.ts`). A path goes to it as the
  server sent it. The five changing methods refuse by default. Programs, direct copies between two machines and updates
  are refused with a text; the hello names the ability `output-file`, because without it the server answers a command by
  itself with a misleading text.
- **End.** Both directions stop, the changes that had started end, then the keys are wiped, and `Completion` ends. The end of
  the connection cancels reading but not a change. `Completion` fails unless the application disposed the machine;
  upstream's library ends without a word (maintainer's decision, 2026-12-23). The SDK does not connect again by itself.
- **`CreateHandler()`.** `SocketsHttpHandler` with `ConnectCallback`, and without a proxy, which would get the target's
  requests. The older assets have no such hook, and .NET Framework skips a proxy for local addresses without a word. There
  `BrowserTunnelHandler` sends each request to a `BrowserTunnelForwarder`, a port on `127.0.0.1` for one target, and keeps
  the target in the `Host` header, which .NET Framework also checks a certificate against. Redirects and cookies are its own,
  because the transport below would follow an absolute redirect to the caller's own machine. A connection that did not end
  well is reset, never closed, so that a cut answer does not look complete.

## Error channels

- API failures throw through `OpenCodeException` -> `OpenCodeApiException` by default. Tagged
  protocol error payloads remain generated, typed data on the exception (ADR-0007). A typed plugin
  RPC call throws its RPC failures as the subtype `OpenCodeRpcException`
  ([Typed plugin RPC](#typed-plugin-rpc)).
- A one-shot call may select per-call `NoThrow`, returning the same typed error data on its response
  spine. There is no client-level error-behavior switch (ADR-0007). Streams, cursor traversals,
  both waits, the session cost total and the typed RPC call refuse it at the call.
- `Plugins.WaitForPluginsAsync` follows the CLI's one-shot wait (`plugin-startup.ts:6-13`): it
  lists the location's plugins until non-empty, waiting 25 ms after each empty answer for about five
  seconds. The schedule limit is checked after each answer, not a deadline that interrupts
  requests. A failed plugin list is ignored and ends the wait early; a non-empty plugin list is not
  a completion barrier: a catalog can still grow after the method returns. `LanguageModels.WaitForDefaultAsync` runs the same wait and then reads the default model
  once. Every failure of the default read propagates, including `ServiceUnavailableError`, with no
  further attempt. Both skip the poll on a mocking instance (the protected constructor); the
  default-model wait still reads once. They are the two one-shot doors that wait; the plugin wait
  reads no catalog after it. They are methods the consumer calls, not a pipeline policy.
- Throwing API errors retain the raw response body. `NoThrow` responses retain it on the shared
  response spine, including when typed error parsing fails (ADR-0007). A response's printed form
  (`ToString`) leaves the raw body out, because a server can echo request data into it; the status,
  the error flag, and the typed error still print.
- Transport, status/framing, unrecovered JSON or materialization, dispatch, and cancellation-wrapping
  failures throw `OpenCodeTransportException`; stream payload tolerance is scoped below. `NoThrow`
  applies only to declared API errors and never suppresses transport failures. Undeclared 3xx
  responses are protocol failures on both one-shot and streaming paths (ADR-0007, ADR-0014).
- Caller cancellation of a public asynchronous operation or enumeration throws
  `OperationCanceledException` carrying the caller's token, not an SDK-owned linked token. The rule
  applies to HTTP operations, SSE, cursor traversal, both terminal families, and `StartAsync`,
  `DiscoverAsync`, `FindIncumbentAsync`, `EnsureAsync`, `ShutdownPersistentPtyAsync`, `StopAsync`,
  `ResolveAsync`, `ServiceOperations.ReconnectAsync`, `ServiceOperations.RestartAsync`, and the
  `OpenCodeServiceConfiguration` operations.
  This identity guarantee applies when one caller token is supplied, including the
  same token supplied at both enumeration entry points; two distinct cancellable entry tokens
  are both observed but have no token-identity guarantee.
- Disposing the root client interrupts its in-flight HTTP operations and SSE streams and reports
  `ObjectDisposedException`; caller cancellation already observed for the same failure takes
  precedence. Event subscriptions already ended by a source fault are detached and retain their
  queued prefix and fault; root disposal does not replace those endings. A terminal session owns
  its connection separately: its session-disposal rules apply.
- Streaming operations take `OpenCodeRequestOptions` and return a stream rather than a response
  envelope. Per-call `Location` applies to other streaming operations; `event.subscribe` accepts but
  ignores that override. `NoThrow` and an undefined `ErrorBehavior` are refused at the call, before
  enumeration. Declared errors on ordinary streams throw; ordinary event-attempt failures appear on
  connection state while the shared source retries (ADR-0007, ADR-0041).
- Network progress is bounded by a per-read window: the send and every buffered body read must
  progress inside it, and each read that progresses re-arms it, so a slow-but-flowing body
  survives while a stalled one fails. Its length is the call's `OpenCodeRequestOptions.NetworkTimeout`
  when set; otherwise an ordinary operation takes `OpenCodeClientOptions.NetworkTimeout`, or 100 s,
  the .NET convention. The operations that answer only when work ends —
  `experimental.session.wait`, `session.shell`, `session.command`, `session.generate`,
  `experimental.generate.text`, `experimental.generate.image`, `experimental.generate.transcription`,
  `experimental.generate.decisions`, `rpc.call` — run with no window
  unless the call sets one, so the caller's token is their deadline, as upstream's client bounds
  them; a client-wide value does not reach them. A hand-written table keyed by operation id names
  them; a Tools test holds its ids to the pinned document, and the source watch pins the upstream
  lines that block. Both members accept a value above zero and at most `int.MaxValue` ms, or
  `Timeout.InfiniteTimeSpan`, refused when set. On `net472`, .NET 10 and .NET 11, a JSON request body
  is serialized into an array from the response pool, with the bytes `SerializeToUtf8Bytes` would
  produce. The array goes back cleared only when no write can still be reading it: a write that
  faulted, was still running at disposal, or overlapped another leaves the array to the garbage
  collector. The `netstandard2.0` asset keeps `SerializeToUtf8Bytes`, because `HttpContent` there has
  no sync `SerializeToStream` to override. On HTTP/2 and HTTP/3, .NET treats this content as duplex,
  so `SendAsync` can return on response headers while the body is still writing, and that write gets
  no caller token; the SDK sends HTTP/1.1, so only a caller's handler that sets the request version
  reaches this, and an unfinished write leaves its array to the garbage collector. A raw-byte
  request body is the caller's `Stream`: it is read once from its current position to its end, never
  disposed, rewound, or buffered whole, declares a `Content-Length` only when the stream can seek,
  refuses a second send, and restarts the window with each chunk written, so the upload is bounded
  by progress as well. The pipeline owns this timer — the owned transport is an
  `HttpMessageInvoker`, which has no limit of its own, so two mechanisms cannot race, and a
  caller-supplied client's own timeout bounds only its send. A connection error after the interruption
  counts as the interruption, as `HttpClient` has it. On .NET 10 and later, calls over the SDK's own
  transport take one progress window after another call has finished with it: a cut window, an event
  stream's, one that a raw-byte request body can still restart, and one over the caller's `HttpHandler`
  are never used again. An injected `HttpClient` (this repository's tests and benchmarks) counts as the
  SDK's own transport, because its handlers get a linked token and never the window's. There the
  window's timer keeps no execution context, since it can outlive the call that made it. A stalled read
  no token can reach is interrupted by disposing the content. `experimental.generate.speech` uses the ordinary window for the send and each buffered body read.
  The SDK returns the audio bytes and content type after reading the whole body.
  An error body returned while opening a stream buffers under the same window; a successful SSE body remains live
  until caller cancellation, server completion, or failure, except `event.subscribe`, which runs
  under its reconnect windows (Server-sent events, below). Caller cancellation uses the public
  cancellation contract above; an exhausted progress window maps to `OpenCodeTransportException`.
  On streams other than `event.subscribe`, a per-call `NetworkTimeout` overrides the client value
  only while opening, including buffering an opening error body; it does not bound reads of the
  successful live body. `event.subscribe` refuses any non-null per-call `NetworkTimeout`, including
  `Timeout.InfiniteTimeSpan`, because its connection and idle windows govern it instead. Automatic
  cursor traversals apply the options to every page fetch, so each page's send and buffered reads
  receive their own progress window, not one deadline for the whole walk.
  Successful JSON bodies materialize directly from validated UTF-8 bytes when possible. One decoding
  policy applies the modern `HttpContent` charset/BOM and malformed-UTF-8 replacement algorithm on
  every target framework and on both success and error planes. Error bodies stay decoded strings so
  throwing and `NoThrow` paths retain exact `RawBody`. Declared no-content successes drain an
  unexpected body with the buffered response and ignore it (ADR-0007, ADR-0014).
- A schema-valid reserved failure frame throws `OpenCodeStreamFailureException`, a subtype of
  `OpenCodeTransportException`, with typed causes on its non-null `Causes` collection. Invalid cause
  JSON, null materialization, and declared-but-impossible cause tags remain base transport/protocol
  failures rather than partially typed exceptions (ADR-0015).

## Server-sent events

- Streams are exposed as `IAsyncEnumerable<T>` and open lazily on the first move. Other streaming
  operations remain one-shot, pull-driven streams; only `event.subscribe` has a shared background source.
- Other streams close their owned response on caller cancellation or root disposal, including while
  a consumer holds an item. Response disposal also interrupts downlevel reads that ignore a read token;
  failures follow the cancellation and disposal ordering in Error channels.
- Each enumeration is an independent subscription to one shared background source per client.
  Calling `SubscribeAsync` captures and validates Types, but neither the call nor `GetAsyncEnumerator`
  admits a subscription or opens I/O. The first live move admits it under the same gate as publication.
- The first `server.connected` marks admission, not liveness; earlier business events are not replayed.
  From admission on, every selected event fanned out by the feed is offered in source read order until
  the subscription ends. An event read before admission but published through the gate afterwards is
  included, unless no subscription selected its type when it was read. A cached marker is handed over before later publications and may share its Id with other
  subscriptions; it is the latest marker published by the source. A join during a drop waits for
  the next validated marker. No business history is replayed.
- A later marker announces a possible gap: refresh authoritative state. Event objects are shared references; treat them as read-only.
  Payload graphs are not deep-frozen, except open JSON maps, which nobody can change. Sharing also shifts the wire cost to
  the whole bus, once per client. An event that no subscription selects is walked as JSON and never made
  (ADR-0041). Invalid JSON in unselected traffic fails the shared attempt for every subscriber; an
  unselected event of an unexpected shape does not. Tolerated payload skew in a selected event still
  arrives through the existing unknown arm.
- Short strings that repeat in a connection's events, such as its session and folder, are one object each.
  The table (`SharedStrings`, 128 places, at most 64 characters a string) belongs to the physical attempt
  and its one reader; a string leaves it only after every byte was compared. A JSON answer of 16 KiB or more
  gets a table of its own while it is read (`ResponseMaterializer`), and nothing keeps the table afterwards. The
  body is complete before the read, so its length is known however the server sent it.
- EventSubscribeRequest.Types is local selection captured and validated at the call. Null or an
  empty list selects everything; comparisons are exact ordinal spellings, RPC names have no wildcard,
  and typed or drifted server.connected markers are always selected. No physical attempt sends types.
  A per-call Location is accepted but not sent: every attempt sends the ambient client snapshot.
- A subscription retains at most 4,096 queued selected events. Overflow ends only that subscription and discards its backlog.
  Direct handoff to a pending move, including admission-marker replay, consumes no queue slot.
  After 4,096 queued events the next refused selected offer stores one
  `OpenCodeEventSubscriberOverflowException` with message
  `Event subscriber exceeded its 4096-event capacity`. Capacity always reports the SDK's 4,096 bound,
  including on consumer-constructed exceptions. Unselected events consume no capacity. Subscriber count
  and payload size are unbounded; the count bound is not a byte or client-wide memory bound.
- The source retries ordinary attempt failures forever, 1 s apart without backoff; connection state reports the last classified failure.
  The transport windows follow upstream's first-party client at the pin:
  - Each attempt has 2 s to answer and deliver `server.connected` as its first event, or it fails.
    The first open runs the same check. If the connect bound passes before response headers arrive,
    the failure says "The opencode server did not answer the event stream request within 2 seconds."
    If headers arrived but no first event followed, it says "The opencode server answered the event
    stream request but sent no event within 2 seconds."
  - A connected stream that receives no byte for its idle window is cut: 45 s, or
    `OpenCodeClientOptions.EventStreamIdleTimeout`, as upstream's `idleTimeout` option sets it. The
    option accepts any window above zero and at most `int.MaxValue` milliseconds, but no window
    that never ends, since upstream has none; it is read once, when the client is built.
     Any byte re-arms the window, including the server's keepalive comment every 15 s. The source
     keeps reading, so idle detection continues while a consumer holds an event. Pre-marker bytes
     do not extend the connect bound.
  - Every failure is followed by a new attempt 1 s later, with no backoff. That covers a refused
    connection, any HTTP error status (a 401 or a 404 included), an undeclared success, a body that
    is not an event stream, malformed framing or JSON, a payload neither its primary nor its
    unknown-arm metadata can materialize, a failure frame, the server ending the stream, and either
    window passing. Tolerated payload skew is not a failed attempt.
- GetConnectionState returns a gate-selected EventConnectionState without opening I/O.
  WatchConnectionAsync selects the initial snapshot atomically with registration and then coalesces
  to the latest unread state; it is not a transition log. Watchers never start or keep a source alive.
  SDK snapshots are Idle(0, null) before admission, after last leave and after an escaping source fault;
  Connecting(0, null) on first admission; Connected(0, null) after a validated first marker; and
  Reconnecting(attempt, error) after failure. The loop counter resets when a connection lived at
  least one monotonic second, then increments to 1 on its drop; a shorter connection retains the
  counter even though Connected publishes 0. Error is retained through the next opening and cleared
  on Connected or Idle. State is source-level, not a subscriber position or a liveness guarantee.
- An escaping source fault preserves each subscription's queued prefix, then throws the same exception.
  The current generation detaches first and watchers receive Idle with no error. Any still-current
  runner completion, including cancellation or normal return, takes this path with a synthesized
  exception when necessary. A new admission starts a fresh generation and counter. Retired completions
  are observed without changing the replacement's state, marker or registry.
- Live cancellation wins over unread data and stored endings, but never changes an already settled move.
  Selection under the gate is: an already settled move; live entry-token cancellation; unread data;
  the first stored ending; otherwise install a pending move or hand over an offered item. A settled
  move clears its pending slot, and only SourceFault preserves a backlog. Cancellation, overflow,
  enumerator disposal and root disposal discard it. A later cancellation also discards a preserved
  fault prefix and wins on all later pulls, with the public token-identity rule in Error channels.
- Enumerator disposal discards unread data and later pulls end false unless an entry token is cancelled.
  A move settled before DisposeAsync keeps its item or error. An ordinary unsettled move ends false;
  a live cancelled token gives OCE. Explicit disposal never revives a stored overflow/fault/root
  ending on a later pull. Concurrent moves are refused without ending the first one. Root disposal
  closes admission and ends registered subscriptions/watchers with ODE; an already fault-ended
  subscription retains its prefix and fault unless explicitly disposed or cancelled.
- Caller cancellation and enumerator disposal end only that subscription. Last leave detaches and
  clears the cache/state under the gate, then requests worker-based cancellation. Its failure is
  recorded and dropped after retirement; CTS disposal waits for both runner and cancellation tasks.
  Response disposal interrupts downlevel reads that do not observe an async read token. Root disposal
  fences the feed before beginning pipeline lifetime cancellation and transport cleanup.
- OpenCodeClientOptions.NetworkTimeout does not reach event.subscribe. Any non-null per-call
  NetworkTimeout is refused, including Timeout.InfiniteTimeSpan. A non-null per-call `Headers` is
  refused too, an empty set included: upstream's shared feed takes no per-call headers
  (`packages/client/src/shared-events.ts:10-15`, `SubscribeOptions`, wired at
  `packages/client/src/promise/client.ts:12`), and client-wide headers reach every attempt. NoThrow and undefined ErrorBehavior
  values are refused at the call. Ordinary API, transport and failure-frame errors are connection-state
  errors, not enumeration endings; a consumer that needs a deadline owns its token and reads state.
- Overflow recovery is resubscribe, await admission, then refresh authoritative state while the new
  tail buffers, then apply that tail idempotently. Restart at admission if the replacement overflows;
  refresh again on a later marker. This assumes ordinary reads reflect a change no later than its event
  is published. There is no verified cross-operation snapshot or exactly-once merge guarantee.
- The [source watch](protocol-and-generation.md#snapshot-production) pins
  `packages/client/src/shared-events.ts` and its upstream test, so a refresh that changes the
  shared-feed model is reviewed before the pin moves. Recorded divergences and omissions (ADR-0041):
  - Upstream's shared layer ends subscribers on a source failure and Solid retries above it; the SDK
    composes retry inside its one shared source. Revisit if upstream changes those layer boundaries.
  - Upstream abort ends with done and, after source completion or subscriber overflow, no longer
    overrides the stored ending. The SDK's public cancellation contract requires OCE and live
    cancellation over a fault-preserved prefix or a stored overflow ending.
    Revisit only with a change to that SDK-wide contract. Prefix preservation on source fault itself
    follows upstream and is not a divergence.
  - Error is an Exception rather than a message, Idle explicitly represents no source, and overflow
    has a typed SDK exception with the upstream message and capacity. These are idiomatic .NET forms
    of the same facts; revisit if the corresponding upstream contract changes.
  - There is no onActivity callback: the source already runs the byte watchdog independently of
    consumers. Solid's error history, resync, page lifecycle, server re-resolution and flush batching
    are application responsibilities, not a second SDK control plane. Revisit with a concrete
    consumer need or a change in upstream's first-party shared-feed contract.
- Durable continuation is requested explicitly through `experimental.session.log`'s `after` parameter, an
  exclusive aggregate sequence read from a durable envelope or from the sync marker. One
  `log.synced` marker reports the watermark the replay was captured at, and the server sends every
  stored event up to that watermark before it, so a read that continues from the marker misses none;
  it is a boundary rather than a durable event, and under `follow` the events committed while that
  replay was in flight arrive after it. Sequences are not contiguous, so a gap is ordinary and no count is derived from
  two of them. A cursor past the aggregate's tail is accepted rather than refused and then
  suppresses live delivery until the aggregate overtakes it. A cursor belongs to the same aggregate
  and retained database, not to one process lifetime: an embedded host with `events.persist`
  enabled and a file-backed database can resume across restarts against that store. A persisted
  sequence alone provides no replay or follow events; the distributed CLI's persistence limit below
  still applies.
- That log has no retention policy: nothing expires, prunes, or caps it, compaction and revert
  rewrite projections rather than the log, and rows are deleted only with their session.
  Persistence is itself a server option that is off unless the process starting the server turned it
  on, and no distributed `opencode` build exposes a way to turn it on: the CLI's serve command
  declares no such flag, bridges no environment variable to it, and reads no configuration key for
  it. The live part of `follow` reads the same persisted store as the replay, so a replay and a
  follow from such a server are both contract-valid and empty of history — one `log.synced` marker
  at the aggregate's current sequence, with no durable events before or after it — which is the
  detection signature a caller can test for. Only a host that embeds the server library with
  `events.persist` enabled replays and follows history; this repository's own simulation host is
  that host for the live tests.
  `tests/OpenCode.Sdk.Tests/Sessions/SessionLogCliProfileLiveTests.cs` holds the reversal
  triggers: when one fails, upstream changed what a CLI-started server's log delivers, and this
  sentence, `docs/guide/streaming.md`, and the README's known issue change together.
- The SSE event name is a framing signal. An ordinary payload uses the default `message` name;
  the operation's declared failure event materializes its cause through generated metadata and
  throws; any other explicit name is refused. Unknown payload and cause discriminators remain
  governed by ADR-0009 and are not confused with unknown frame names. A known tag whose schema is
  impossible is a protocol failure, not an unknown variant (ADR-0015). A stream payload union that
  reaches one is refused at generation, so the tolerance below never reaches it (ADR-0038).
- On `event.subscribe` and `experimental.session.log`, a payload whose normal materialization throws
  `JsonException` arrives as its union's existing unknown arm when that arm's converter can hold
  the same frame; the connection or request continues (ADR-0038). Invalid JSON and refused carriers
  keep the malformed-payload transport failure with the original decode exception as inner. A null
  primary result keeps its distinct null-payload failure. Only `JsonException` is caught; other
  converter exceptions propagate. Both streams have this scoped tolerance because the pinned
  first-party promise SSE reader parses JSON and casts without schema decoding, not because every
  valid JSON value is representable by the SDK.
- A body cut in the middle of an event is reported as a transport failure rather than dispatched
  as malformed payload data.

## Typed plugin RPC

- A consumer declares a plugin's RPC definition once as descriptor objects, upstream's
  `makeRpc` over a definition (`packages/client/src/promise/rpc.ts:53-148`,
  `packages/schema/src/rpc.ts:43-47` at the pin). `RpcDefinition` holds the RPC id;
  `Method(name, input, output)` makes an `RpcMethod<TInput, TOutput>` and `Event(name, data)` an
  `RpcEventDefinition<TData>`, each carrying the consumer's source-generated `JsonTypeInfo<T>`.
  No member takes a reflection-based serializer path, so the API is the same on every target and
  under native AOT. An id or name that is null, empty or whitespace is refused where it is
  declared; a dot-segment id or name is refused by the route at the call.
- `client.Rpc.CallAsync(method, input, location, requestOptions, cancellationToken)` is an
  extension over the generated `RpcClient.CallAsync`, so a mocking `RpcClient` drives it. The
  input is serialized with the method's input metadata, null included: a null input sends
  `"input": null`, as upstream's `JSON.stringify` keeps a null input
  (`packages/client/src/promise/generated/client.ts:3003`, `:376-381`). A typed call has no
  omitted input; upstream omits only an `undefined` input, which a typed .NET call cannot
  express. `location` is the operation's `location[directory]` query, upstream's
  `options.location`; `OpenCodeRequestOptions.Location` stays the header channel. `NoThrow` is
  refused at the call, because the call returns the output rather than a response envelope.
- The output is read with the method's output metadata and returned as `TOutput?`. An absent
  output (the server's `{}`, `packages/server/src/handlers/rpc.ts:12`) reads as JSON null, like
  an output of JSON null. Whether null is accepted follows that metadata: a reference or
  nullable type reads it as null, a value type's built-in converter refuses it, and a custom
  converter can accept null for a value type. Upstream's goal plugin declares a nullable output
  (`packages/schema/src/goal.ts:38`).
- An `RpcError` (400) or `RpcInternalError` (500) failure throws `OpenCodeRpcException`, an
  `OpenCodeApiException` subtype: its `ErrorType` is the failure's type (an internal error's as its
  wire string), its message is the failure's message, its `ErrorData` the
  failure's data, and `Status`, `Error` and `RawBody` are the response's. Upstream's fields
  are `type` and `data`; .NET names them `ErrorType`, because `Type` trips CA1721 against
  `Exception.GetType()`, and `ErrorData`, because `Data` would hide `Exception.Data` (CS0114)
  (maintainer's decision, 2026-11-15). These are the two RPC
  error models the raw door admits for `rpc.call`, unwrapped into upstream's shape
  (`promise/rpc.ts:119-124`). Canon states it as: the facade recognises upstream's error
  model and, additionally, the second RPC error model the raw door already admits; it refuses
  nothing upstream accepts, so it is not a divergence (the lead's ruling, 2026-11-15). Every other failure propagates unchanged, as the same instance:
  other declared errors, an error body that did not parse, transport failures and
  cancellation. Upstream's facade tests only the body's `_tag`
  (`packages/client/src/promise/generated/types.ts:3254-3264`); the raw door reads tags by
  status ([Error channels](#error-channels)), so an RPC-tagged body on another declared status
  arrives as `UnknownOpenCodeError` and propagates as an `OpenCodeApiException`.
- `client.Events.SubscribeAsync(rpcEvent, cancellationToken)` is one more subscription on the
  shared feed ([Server-sent events](#server-sent-events); ADR-0041), entered on its first move as
  upstream subscribes inside its generator. It selects its own `rpc.{id}.{name}` type at the
  feed, as upstream's facade does (`promise/rpc.ts:75`), so unrelated events consume none of its
  queue bound ([Server-sent events](#server-sent-events)); the shared source still sends no types
  query. The feed also admits `server.connected` markers, so it yields only `EventRpc` events
  whose type is ordinally `rpc.{id}.{name}` and skips every other event, those markers included
  (`promise/rpc.ts:77`). A consumer that needs every gap marker reads `server.connected` on a
  separate subscription and applies the feed's admission and refresh rules above; connection
  state coalesces and is not a transition log, so watching it can miss a reconnect. Each item
  is an `RpcEventPayload` whose `Data` is the definition's data type, the .NET projection of
  upstream's payload, which is the envelope itself with typed `data` (`promise/rpc.ts:36-47`):
  the feed's shared `EventRpc`, read-only, beside its data read with the event's metadata.
  Cancellation, overflow, source faults and root disposal end the enumeration as the door ends
  it; leaving the enumeration disposes its subscription.
- An output the consumer's metadata cannot read faults the call with
  `OpenCodeTransportException`, the `JsonException` as its inner exception. Event data
  the metadata cannot read, or reads as null, throws the same exception from the subscription's
  enumeration and ends that subscription, so `RpcEventPayload<TData>.Data` is never null. Any
  other exception from that metadata propagates unchanged.
- Recorded divergences (ADR-0031):
  - Upstream's promise facade returns the output and event data undecoded (`promise/rpc.ts:118`,
    `:78-80`); a typed .NET result must decode, and the SDK follows the Effect facade, which decodes
    and fails its call or stream on a decode failure (`packages/client/src/effect/rpc.ts:57`,
    `:80`). Reason: the idiomatic form of a typed result. Reversal: consumers ask to receive
    unreadable data instead of a failure.
  - No `on(name, handler)` callback. Upstream's promise helper has one
    (`promise/rpc.ts:131-143`); its Effect helper does not (`effect/rpc.ts:27-31`). A background
    loop that reports failures only to the console hides them; a consumer runs `await foreach`
    in its own task instead. Reason: the idiomatic .NET form (maintainer's decision,
    2026-11-15, #846). Reversal: a consumer need that `await foreach` cannot meet.
  - Cancellation throws `OperationCanceledException` carrying the caller's token, where
    upstream's subscription ends quietly on abort (`promise/rpc.ts:76`, `:82-83`). Reason: the
    SDK-wide cancellation contract ([Error channels](#error-channels)). Reversal: a change to
    that contract.
  - No `Unknown RPC event` refusal. Upstream looks an event name up in its local definition's
    event map and refuses a missing one (`promise/rpc.ts:66`). The SDK has no name-based
    lookup: building a descriptor with `RpcDefinition.Event` is the consumer's declaration, and
    nothing checks it against the events the plugin registers on the server. Reason: the
    descriptor is the definition, so there is no map to look a name up in. Reversal: an SDK
    surface that names an event by string.

## Pagination

- A supported cursor-list operation has two generated doors: `List*Async` returns one endpoint-
  specific page envelope, while `Enumerate*Async` returns a `CursorSequence<TPage, TItem>` that
  lazily yields the items across pages and, through its `Pages` property, the same traversal's page
  envelopes. Explicit pages retain per-call `NoThrow`; automatic traversal takes
  `OpenCodeRequestOptions`, applies location and network timeout to every page fetch, and refuses
  `NoThrow` at the call before enumeration. API errors always throw when their page is reached
  (ADR-0007, ADR-0017).
- `CursorSequence<TPage, TItem>` is a recipe, not a buffer: the item door and the page door each
  drive the one traversal core independently, so enumerating either performs its own requests, and
  enumerating both performs both walks. Its `TPage` is the generated response type — no page
  vocabulary and no page-size contract is introduced. The token given to `Enumerate*Async` and the
  token given to `GetAsyncEnumerator`/`WithCancellation` are both observed.
- `ListRequest` carries the `limit`, first-page `order`, and opaque `cursor` channels, and a derived
  request may declare its own filters beside them. `limit` is an `int?`, by curation: the pin
  declares it a string, but the server decodes an integer and upstream's client takes a number.
  `ListCursor` preserves the response's optional `previous` and `next` values. The first automatic request is sent unchanged,
  including an order-plus-cursor pair. Each continuation is that request again with `order` dropped
  and the returned `cursor.next` put in place, so `limit` and every filter travel every page and a
  filter added to the pinned query needs no generator change.
- A missing `next` cursor is the only normal end signal. An empty page with `next` continues;
  `previous` remains available through explicit page calls. Cursor values are never normalized,
  incremented, compared, or cycle-checked. Cancellation reaches each request and is checked between
  buffered items.
- Automatic pagination is a finite pull sequence over ordinary buffered HTTP calls, not SSE. A
  different pagination dialect does not inherit these rules from naming or prose; it requires a
  mechanically proven binding of its own (ADR-0013, ADR-0017).
- `Sessions.GetTotalCostAsync` follows upstream's client data store
  (`packages/client/src/solid/data.ts:2006-2014` at the pin): a session with a parent returns its
  own `Cost`; any other session returns its own `Cost` plus the `Cost` of every descendant session,
  the subtree upstream's store converges on as it loads them. It reads the descendants depth-first,
  each level through the children traversal with `ParentId`, descending order and pages of 200, as
  upstream's family sync reads a level, and counts each session once. It refuses `NoThrow` at the
  call, and every failure propagates. The data store's total is the one opencode's app and TUI show.
  Upstream's ACP server (`packages/cli/src/acp/turn.ts`) also adds a child session's descendants;
  this method keeps the data store's total.
  - Recorded divergence: upstream's store returns 0 for a session it has not loaded, and the SDK
    fails with the server's not-found error for an unknown session. Upstream reads a local cache,
    where an absent session is one not loaded yet; the SDK asks the server, where an absent session
    is a wrong identifier, and returning 0 would hide it. If upstream's client starts treating an
    unknown session as an error, this follows.
  - The cost is the server's recorded amount; the SDK never prices tokens. Upstream's clients do
    not reprice recorded usage from token counts and catalog prices. The data store sums each
    session's `cost` (`data.ts:2006-2014`). The CLI's JSON output forwards the `cost` of each
    `session.step.ended` event the run renders
    (`packages/cli/src/run/noninteractive.ts:167-186,534-539`); for an assistant message with
    `finish` and `tokens` whose step end it did not emit, it reports the message's `cost`, or 0 when
    the message has none (`noninteractive.ts:663-669`). The TUI uses catalog prices, for example,
    to display model prices (`packages/tui/src/component/model-options.tsx:58-63,83-101`), compare
    input prices across a model's speeds (`packages/tui/src/context/local.tsx:573-589`), omit free
    models from local usage-limit reporting and estimate a prospective full-context request against
    a remaining budget (`packages/tui/src/util/usage-limits.ts:40-46,65-71`). It does not reprice
    completed work. The SDK returns the server's cost as it is: a reported 0 stays 0, and an
    assistant message whose cost the server omits has a null `SessionMessageAssistant.Cost`; the
    SDK substitutes neither 0 nor an estimate. `GetTotalCostAsync` only adds the server's
    `SessionInfo.Cost` amounts across the session family.

## Launcher

`OpenCodeServer.StartAsync(OpenCodeServerOptions?, CancellationToken)` is the standalone door
(upstream `Standalone.start` parity), hand-written with no process-management dependency
(ADR-0001): over the SDK's own spawn, job, exit-status, and tree-kill seams on Windows, and over its
own spawn, group signal, and exit-status seams on Linux and macOS (ADR-0032). The readiness wait, the
failed-start and disposal flow, and the order of the release are one flow both platforms share; the
platforms differ in how the server is created and placed, how its exit is observed, and the rungs of
its ladder. Every call is always a fresh private
server on port zero: the caller's `Command` — `opencode serve` by default, the command the
`@opencode/cli` package installs (the package also installs a transitional `opencode2` alias
pointing at the same executable) — plus `--stdio --port 0` is the argv, and a freshly generated
lease credential is injected into the child environment as `OPENCODE_PASSWORD`, after any
caller-supplied `Environment` entries so it can never be shadowed. Readiness is the single JSON
stdout line the child prints once fully booted; stdin stays open as the ownership lease for as long
as the server runs, and every later stdout line plus all of stderr is drained continuously (stderr
into a bounded tail kept for failure diagnostics) so a chatty child can never wedge the pipes. The
launcher creates the pipes itself on every OS, and their reads are asynchronous and hold no thread:
on Linux and macOS a pipe read is socket-backed, and on Windows the parent's ends are overlapped
named pipes whose reads complete on the I/O completion port, on every target, .NET Framework
included. A host with several servers therefore holds no thread per server, where `Process`'s
synchronous pipes before .NET 11 (dotnet/runtime#81896) would hold two pool threads per server for
its whole life. Every reader ends before the child's handles are released: disposal with a
collector and a failed start drain for at most one second, and the release then cancels the pending
reads — a descendant can keep a write end open — and closes the pipes; on .NET Framework, where no
token reaches a pipe read, closing the pipe is what ends it. The background-service contender spawns
through the same Windows spawn, with the same pipes (ADR-0027).

`Command[0]` is resolved once per start, before the process is created, the way a shell resolves
it, and the resolved path is what the process starts and what a failure names. A command carrying
a directory separator or a rooted path is used as written, except that on Linux and macOS a
relative path is made absolute against the caller's current directory, because the child may start
in another `WorkingDirectory`; a bare name is searched through the PATH entries in order, skipping
empty entries and resolving relative entries against the current directory. On Windows a bare
name with no extension is tried with each PATHEXT extension in PATHEXT order — falling back to the
conventional `.COM;.EXE;.BAT;.CMD` when PATHEXT is absent — and a name already carrying an
extension is tried as written; on Unix the name itself is probed for existence and the operating
system still decides executability at spawn. `CreateProcess` with `UseShellExecute=false` appends
only `.exe` and never consults PATHEXT, while an npm install on Windows writes shim files
(`opencode`, `opencode.cmd`, `opencode.ps1`) and keeps the binary inside `node_modules`, so the
shell-style search is what lets a bare name start there. A bare name that matches nothing fails
before anything is spawned, naming the command, the number of directories searched, and the
extensions tried.

A resolved Windows batch target (`.cmd`/`.bat`) is launched explicitly through the system
`cmd.exe` — located the way the tree kill locates taskkill — with `/d /s /c` and a
command line whose script path and every argument are double-quoted inside one outer quote pair,
which is the single documented `/s` parse. Determinism is the reason: `CreateProcess` will run a
batch file implicitly, but through a rule nothing in the SDK controls. Because `cmd.exe` re-parses
that line, any caller-supplied leading argument containing `&`, `|`, `<`, `>`, `^`, `%`, `!`, `"`,
CR, or LF is refused with `OpenCodeServerException` naming the offending argument, never escaped —
the fail-closed stance Rust and Node took for BatBadBut (CVE-2024-24576). The SDK's own
`--stdio --port 0` carry no such character; the resolved script path itself is not screened,
because `&`, `^`, and `%` are legal in Windows paths and a false refusal would break legitimate
installs. The batch line is composed as one string, because `cmd.exe` does not follow the MSVCRT
rules; any other target's command line is its argv composed with the MSVCRT rules
(`ProcessArgumentComposer`), which the child's runtime parses back. The stdin ownership lease and
the stdout readiness line pass through the interpreter to the child unchanged, and `ProcessId`
reports the launcher-owned root — for a batch shim, the `cmd.exe` host rather than the server
process. The job holds that root: the real server, `cmd.exe`'s child, is outside it, so when the
owner dies without disposing, the server ends only through its stdin lease, as it does under
upstream's own launch of a `.cmd` file. The npm install's bare `opencode` resolves to exactly such a
shim; the full owner-crash guarantee needs `Command` to name `opencode.exe`, and a shim of another
installer is safe only if it ties its child to itself. The tree kill reaches the grandchild whenever
it runs; when `cmd.exe` has already exited, no tree kill runs (see the disposal ladder below).

On Windows the server is placed in a process-wide job that ends it with its owner, the job libuv
gives upstream's server: one job per process, created on the first start and never closed by the
SDK, with exactly libuv's four limits — kill on close, so the kernel ends every server when the
host's handle to the job closes, which it does when the host ends, however it ends; breakaway
allowed and silent breakaway, so no process a server creates joins the job by inheritance and its
detached descendants outlive it; and death on an unhandled exception, so a crashing server ends
without an error-reporting dialog. A server built on libuv (Bun, Node) places its other children in
a job of its own, which nests under the launcher's, so those children end with the owner too. The
job handle is not inheritable, and the host itself is not added. The server is created suspended
with `CreateProcessW`, assigned to the job, and only then resumed: it runs no instruction outside
the job. An assignment refused with `ERROR_ACCESS_DENIED` is tolerated, as libuv tolerates it (a job
of the host's that cannot nest), and the server then ends with its owner through the stdin lease
alone; one refused with `ERROR_INVALID_PARAMETER` is tried once more in a fresh job, which serves
every later start while the old job stays held once it takes the server, and is closed, the old job
staying in use, when it refuses too; any other refusal, a job that cannot be created, and a main
thread that cannot be resumed end the suspended server with code 1 and fail the start.
The spawn passes an explicit inherited-handle list (`PROC_THREAD_ATTRIBUTE_HANDLE_LIST`), so the
server receives its three standard handles and nothing else the host holds. Every handle the SDK
creates for a child is non-inheritable; under one lock every Windows spawn of the SDK takes (the
launcher, the background-service contender, and the tree kill), the spawn duplicates the child's
ends as inheritable, creates the child, and closes the duplicates, and the parent then closes its
own copies of the child's ends. A `Process.Start` on another thread of the host can still inherit a
duplicate inside that call, on every runtime: it passes every inheritable handle under the runtime's
own spawn lock, which the SDK's spawn does not take. That lock is private; reaching it through
reflection was considered and rejected, because it breaks with any runtime change and under
trimming.
Stdin, stdout, and stderr are local named pipes under `\\.\pipe\LOCAL\` (the one namespace an
AppContainer host can create pipes in), created with a fresh name, as the first and only instance,
refusing remote clients: the parent's end is overlapped, the child's end synchronous, each one
direction with libuv's attribute rights. Every child is created with `SW_HIDE`, and with
`CREATE_NO_WINDOW` unless a standard handle is the host's own, libuv's rule for a hidden child: a
server whose stdio the launcher pipes has a hidden console of its own. Environment names compare
ignoring case, so a caller entry spelled in another case than the host's replaces it. With
`OPENCODE_PRINT_LOGS=1` in the host's environment the server's stderr is the host's own stderr, as
upstream's is, so no stderr is collected or quoted, and the server then shares the host's console,
as upstream's does: a Ctrl+C in that console reaches the server, even when the host handles it,
which is diagnostics-mode behaviour, and a batch-shim root answers it with `cmd.exe`'s "Terminate
batch job (Y/N)?" prompt. A NUL is refused before the spawn, as the launcher's failure contract
states, and a spawn failure in a working directory names the directory. Three residuals are
recorded, not handled: the named pipes carry the default access rules, so a local process that
connects to one first makes the start fail (it can read nothing); an owner that crashes between the
server's creation and its assignment leaves that one server suspended until logoff; and on a Windows
edition without `taskkill.exe` in System32 (possibly Nano Server, not verified) every tree kill
fails, so disposal ends the root alone, through the fallback.

On Linux and macOS the server is placed the way upstream places it: `posix_spawnp` with
`POSIX_SPAWN_SETSID`, so it leads a session and a process group of its own, out of reach of a
Ctrl+C or a hangup aimed at the host's terminal, and its pid names a group the launcher can signal
whole. Every signal starts at its default disposition with an empty mask, libuv's child state,
which `posix_spawn` alone and `Process` do not give a signal the host ignores (the .NET runtime
ignores `SIGPIPE`). Standard input, output, and error are pipes wired by file actions. The pipe ends
are close-on-exec from their creation on Linux; macOS has no atomic close-on-exec pipe, so the
spawn adds `POSIX_SPAWN_CLOEXEC_DEFAULT`, as libuv does, and the child receives no descriptor its
file actions do not name. Pipe creation and spawn share one SDK-wide lock for the launcher and the
background-service contender, so two SDK spawns never overlap; a `Process.Start` on another thread
that forks inside a macOS pipe's creation can still inherit its ends, and nothing in managed code
can prevent that. A `WorkingDirectory` is applied by `posix_spawn_file_actions_addchdir_np`;
where the C library predates it (glibc before 2.29, so RHEL 8 among supported hosts), the child is
started through `/usr/bin/env -C <dir> <absolute command> <args>`, which keeps the pid across
`exec` and leaves the signal state alone, and a missing directory then fails the start as an exit
with code 125 whose stderr names the directory. A blank `WorkingDirectory` counts as none, as it
does for `Process`. A spawn failure in a working directory names the directory, because a missing
directory and a missing executable fail with the same errno. POSIX systems other than Linux and
macOS are refused before anything is spawned. Every binding has a fixed, non-variadic signature,
because a variadic function's arguments are passed differently on Apple arm64. With
`OPENCODE_PRINT_LOGS=1` in the host's environment (read from the host, as upstream reads it, not
from the child's entries), the server's stderr is the host's own stderr instead of a pipe, so no
stderr is collected or quoted.

The server's exit, on Linux and macOS, is observed by one background thread per child that blocks
in `waitid` without reaping, then reaps the child under the lock the pid fallback of the ladder
takes and decodes the wait status into an exit code or a terminating signal. Under the same lock,
the pid fallback first asks `waitpid` without hanging whether the pid is still an unreaped child:
it signals only a child that has not exited, keeps the status of one it reaps there instead, and
sends nothing to a pid that is no child any more because something else reaped it. A signal sent to
the pid therefore cannot reach a process that reused it, unless a reaper outside the launcher takes
the child between that check and the signal, as the .NET runtime does when it runs as pid 1. Apart
from the probe described next, nothing polls, and no process-wide signal handler is installed. An exception on that thread reports the exit as unknown rather than
ending the host. When the host ignores `SIGCHLD`, or its
action carries `SA_NOCLDWAIT`, the kernel reaps children itself and a blocked wait could sleep until
every child of the host is gone (macOS); the launcher reads the disposition at start and then
probes for the exit instead, at most 100 ms apart, with `kill(pid, 0)` and a `waitpid` that does
not hang. On Linux, and on macOS when the host set the ignore itself, something other than the
launcher reaps the child, and the exit is reported with an unknown status. On macOS an ignore the
host inherited across `exec` still leaves a zombie; the probe reaps it and reports its real status.
macOS also ends the blocked wait when the child only stops or continues, as .NET's
`Process.Kill(entireProcessTree: true)` stops a tree before it kills it; the reap then finds no exit,
and the watch probes the same way until the child is reaped, so a stop is never reported as an exit.
A runtime that reaps every child first (the .NET runtime does when it runs as pid 1) leaves no
status to read either, and that exit is also reported as unknown rather than invented.

On Windows the server's exit is observed through a native registered wait on a duplicate of its
process handle, as libuv observes it (`WT_EXECUTEINWAITTHREAD | WT_EXECUTEONLYONCE`), so no thread
is held per server. The callback runs on the operating system's wait thread itself, never in the
.NET thread pool's queue, so a busy pool cannot delay an exit the kernel has already reported: the
readiness verdict, the ladder's check for an exited root, and `OpenCodeServer.Exited` all read the
one exit the callback completes. The code is
`GetExitCodeProcess`'s in its full 32 bits, the bits `Process.ExitCode` gives: an access violation
is reported as `-1073741819 (0xC0000005)`. The launcher holds the process handle until the server
has exited and its release ran, whichever comes second, so the root's pid names no other process
while either rung can reach it.

An optional caller-created `OpenCodeServerOutput` collector, supplied through the start options,
retains a bounded tail of both streams, including the first stdout line, for pull snapshots. It
invokes no caller code on the process readers and survives a failed start. Each snapshot reports
whether either stream was truncated; the launcher's startup exception tail remains independent.
A line longer than a stream's character bound keeps its end, and that cut never splits a surrogate
pair: it moves one code unit later, so a retained line never begins with half a character. The
stderr tail a startup failure quotes is cut the same way.
Output finalization is best effort under the existing bounded diagnostic drain and never extends
process ownership. Disposal keeps collecting while it ends the server, so a server writing during
its shutdown never blocks on a full pipe, then drains the output inside its bound before the
collection closes: the final snapshot holds what the server wrote until it ended. That drain is at
most one second, after the ladder.

The readiness wait ends at the first stdout line, at the caller's cancellation, at the readiness
timeout when the caller set one (by default there is none, as upstream's standalone start sets none,
`packages/cli/src/services/standalone.ts:49`), or when the child shows it never will be ready: the
root's exit, observed by the exit watch rather than by end-of-stream, or stdout reaching end-of-stream
while the server keeps running, which upstream also fails at once. The output is then drained once,
for at most one second — a descendant holding stdout open costs that second and no more — and a
readiness line already in the pipe still wins, because the first line wins whatever follows it.

At a canceled readiness wait, caller cancellation is captured before failed-start cleanup. Without
that caller cancellation, a recorded readiness line wins over a recorded root exit, then stdout
completion; only the absence of those outcomes is a readiness timeout. An early-end diagnostic
drain still gives the first readiness line priority. Cancellation arriving during cleanup does not
replace the failure already selected.

Readiness, drain, both disposal ladders, background reap, reader release and tree-kill bounds run
on `LauncherSeams.Time`, chosen once by the standalone launcher's composition root.

Disposal is a ladder, bounded at every step so it never hangs the caller. On Windows it follows
upstream's rungs and timing: the grace (`GracefulShutdownTimeout`, default 3 seconds — the
reference client's own force-kill window) starts with the first rung and bounds it.

1. A root that already exited is left alone: `taskkill` finds only live processes, so on an exited
   root it reaches none of the root's descendants and costs a run of about 300 ms.
2. At once, the tree kill: `taskkill /pid N /T /F`, upstream's own Windows group kill, which ends
   every live descendant by parent pid, detached ones included. It runs from its absolute System32
   path rather than resolved through `PATH` and `cmd.exe` as upstream runs it, so a writable `PATH`
   entry cannot substitute the executable, through the SDK's own spawn with no handle of the
   host's, and its exit is awaited without a thread. When it cannot start or exits non-zero,
   `TerminateProcess` ends the root with code 1, upstream's fallback. A kill the grace overtakes is
   ended, and the next rung follows at once.
3. Within what is left of the grace, the root's own exit, observed by the exit watch, not by
   end-of-stream on its output.
4. When the root outlived the grace, the same pair again, the tree kill bounded at 10 seconds,
   unless the root exited meanwhile; then a bounded wait of 10 seconds for the root.
5. With a collector, the output drains for at most one second, and the collection closes.
6. Stdin closes, the readers are released, the pipes close, and the exit watch is released once
   the root has exited.

Stdin is not closed first: upstream never closes it in its release, and the server tolerates being
ended by force, because upstream ends it that way on Windows. A disposal therefore takes at most the
grace plus 20 seconds, the drain, and the release; a failed start runs the same ladder. A tree kill
that does not complete is a result the ladder continues from, never an exception out of disposal.

Ownership is structural: the returned `OpenCodeServer` is the only owner of its child, disposal ends
exactly that child, and coexistence with any other running server is safe by construction, since a
started door never discovers or attaches to one. When the owner dies without disposing, the job
ends the server on Windows, however the owner died; the stdin lease, which the operating system
closes with the owner, remains the fallback for a server the job does not hold (a tolerated refusal,
a batch shim's child).

`OpenCodeServer.Exited` reports the end of an owned server, upstream's `exited`: a
`Task<OpenCodeServerExit>` that completes once the root's exit is observed and its output has
ended, or one second after the exit when a descendant still holds a pipe open, which is upstream's
`close`, or `exit` plus one second. The task starts that wait at the exit itself, so it completes
after a natural exit with no disposal, and disposal's release of the readers ends the wait at once.
It never faults and is never canceled. The end is an exit code, a terminating signal, or unknown:
`Kind` names which, and exactly its members are set. A code is the one the exit watch reads, in
full 32 bits on Windows. A signal carries its standard name for the host's numbering, such as
`SIGTERM`, as upstream reports it, and its number. A signal number with no standard name, such as
a Linux real-time signal, keeps the number with no name, and no name is made up. Unknown is an
exit whose status could not be read, such as one something else reaped. A handle from
`DiscoverAsync` or `EnsureAsync` owns no process, so its `Exited` throws
`InvalidOperationException`: upstream's attach endpoint carries no exit either.

On Linux and macOS the ladder follows upstream's rungs; where the two end in a different place, the
difference is one of the recorded divergences below.

1. A root that already exited on its own decides by its status. With a non-zero code and no
   signal, its group's survivors are ended by the rungs below, as a live root's group is. With an
   unknown status, the group is probed with `kill(-group, 0)`, and any member left is ended the
   same way. With code 0 or on a signal, the ladder stops and the group is left alone. Signalling
   the group cannot reach an unrelated process while the group still has members, because its id
   cannot be reused until then.
2. `SIGTERM` to the server's process group, falling back to the root's pid while the root is not
   yet reaped. When both fail, nothing is escalated.
3. Within `GracefulShutdownTimeout`, the root's exit, then the group's end: `kill(-group, 0)` until
   no member is left. A descendant that moved into a session of its own (the persistent-terminal
   daemon, PTY shells) is not a member and is left to the server, as upstream leaves it.
4. `SIGKILL` to the group (with the same pid fallback) when a member is left, then a bounded wait
   of 10 seconds for the root.
5. With a collector, the output drains for at most one second, and the collection closes.
6. Stdin closes, the readers are released, and the pipes close.

The pinned server answers the `SIGTERM` by shutting down, and exits with code 143. A failed start —
timeout, cancellation, an early exit, closed stdout, or a
non-contract first line — runs the same ladder with the configured grace, as upstream's scope close
does. A canceled or timed-out start can therefore take up to that grace plus 16 seconds to throw:
at most 10 for the root's exit after `SIGKILL`, 1 for draining the output, and 5 for releasing the
readers. Disposal is bounded the same way, its drain running only with a collector. The ladder
runs once per server, and releasing a server's handles runs it first when nothing has yet, so a
start that an unexpected failure ended still ends its server. A server whose readers or exit watch
cannot start is killed with its group at once and reaped by the failing start
itself, which asks `waitpid` without hanging for at most 10 seconds and then leaves the asking to a
background loop that holds no thread and ends with an unknown exit on an unexpected fault, because the
failed start already threw to its caller, no caller remains to receive the fault, and the system
reaps an orphaned child when the host exits; the watch, once it started, is the child's only reaper. Stdin is
the ownership lease on Linux and macOS too, and it is the only channel left when the owner dies
without disposing: the session the server leads takes the hangup and interrupt paths away, so the
server exits on the lease's end-of-stream.

The launcher's recorded divergences from upstream on Linux and macOS (ADR-0031, ADR-0032):

| Divergence | Upstream | Launcher | Reason |
|---|---|---|---|
| Forced-exit wait | Waits on the root's exit alone after `SIGKILL` | Bounds it at 10 seconds | Disposal never hangs on a process the kernel cannot end. |
| Signal end | Fails `exited` with `KilledBySignal`, carrying the signal's name | Completes `Exited` with the signal as a value: its name and its number | A task that never faults is the idiomatic form, and the number is a superset. |
| Stderr | Discards it | Drains it into a bounded tail for startup diagnostics, and honours `OPENCODE_PRINT_LOGS=1` by handing over the host's stderr | A superset of upstream's behaviour. |
| Signals to the owner | Closes the scope on `SIGINT` and `SIGTERM` | Installs no process-wide signal handler | A library does not take over its host's signal handling; the host ends the server through `DisposeAsync`. |
| Readiness bound | Awaits the readiness line with no timeout | Waits until the caller's token fires by default; an optional `ReadinessTimeout` bounds the wait | A superset: a caller can ask for a failed start instead of an indefinite wait, and the default is upstream's behaviour. |
| Children at exit | A synchronous exit hook sends `SIGKILL` to the group of every detached child still running | Installs no process-exit hook | The hook covers a process's own detached children, and the SDK's only child is the server. When its stdin lease (`src/OpenCode.Sdk/Hosting/Launcher/Internal/OwnedServerProcess.cs:13`) ends, the server exits normally, and its own exit hook sends `SIGKILL` to the detached tool groups it still tracks (`packages/util/src/cross-spawn-spawner.ts:415-419` at the pin), so nothing the hook exists for is left to the SDK. |
| Waiting for the group | Waits for the root's own output pipes to close | Waits for the root's exit, then probes the group until it is empty | No dependency on who holds the pipes. Three consequences at the edges: a same-group member that ignores `SIGTERM` but holds none of the root's pipes is ended by `SIGKILL`, where upstream leaves it running; a detached descendant that holds the root's stdout does not delay the close beyond a collector's one-second drain, where upstream waits the full grace and then sends `SIGKILL` to the group; a root that exits with code 0 while its stdout is still open leaves the group untouched, where upstream sends `SIGTERM` to it within its one-second output deadline. |

The launcher's recorded divergences from upstream on Windows (ADR-0031, ADR-0032):

| Divergence | Upstream | Launcher | Reason |
|---|---|---|---|
| Already-exited root | Can run `taskkill` on the dead pid while it waits for the output deadline | Runs no tree kill | `taskkill` finds only live processes, so the run reaches none of the root's descendants and only costs time. |
| Waiting for the root | Waits for the root's own output pipes to close | Waits for the root's own exit | No dependency on who holds the pipes: a detached descendant that holds the root's stdout does not hold the close open. |
| Exit code | Bun truncates it to 8 bits | Reports the operating system's code in full, as a signed 32-bit value | The exact value. |
| Stderr | Discards it | Drains it into a bounded tail for startup diagnostics, and honours `OPENCODE_PRINT_LOGS=1` by handing over the host's stderr | A superset of upstream's behaviour. |
| Job assignment | Assigns the server right after creating it, the server already running | Creates the server suspended, assigns it, then resumes it | The server runs no instruction outside the job, and the launcher's job always nests under the host's chain, never under a job a libuv server creates for itself before the assignment, which would make every later assignment of the host fail with `ERROR_ACCESS_DENIED`. Residual: an owner that crashes between the creation and the assignment leaves that server suspended until logoff. |
| Job creation failure | Aborts the process | Fails the start with `OpenCodeServerException`, keeps no record of the failure, and the next start creates the job again | A library does not abort its host, and a transient failure must not fail every later start. |
| Inherited handles | Passes every inheritable handle; the child's ends are inheritable from their creation | Passes an explicit list; the child's ends are inheritable only around `CreateProcessW`, under one SDK lock | The server receives only its own standard handles, so a parent capturing the host's output sees it end. The handles the host inherited from its own ancestors, which upstream passes on, are not passed either. Residual: a concurrent `Process.Start` of the host can inherit a duplicate inside the call on every runtime, because the SDK's spawn does not take the runtime's private spawn lock. |
| Assignment refused with `ERROR_INVALID_PARAMETER` | Never meets it: libuv adds the calling process to its job first, the workaround its own comment describes; a refusal would kill the server and fail the spawn | Tries once more in a fresh job, which serves later starts only when it takes the server, keeping the old one held | libuv's comment records a job whose first assignment was a Windows Store program refusing every later one this way. The launcher does not add the host (ADR-0032), so it can meet that, and one retry keeps every later start working. |
| Tree kill | Runs `taskkill` through `cmd.exe` and `PATH`, and leaves a run that hangs | Runs it from System32 with no handle of the host's, and ends a run its bound overtakes | No substituted executable, and nothing outlives disposal. |
| Forced-exit wait | Waits on the root's exit alone after the second rung | Bounds it at 10 seconds | Disposal never hangs on a process the kernel cannot end. |
| Signals to the owner | Closes the scope on `SIGINT` and `SIGTERM` | Installs no process-wide handler | A library does not take over its host's signal handling; the host ends the server through `DisposeAsync`. |
| Readiness bound | Awaits the readiness line with no timeout | Waits until the caller's token fires by default; an optional `ReadinessTimeout` bounds the wait | A superset: a caller can ask for a failed start instead of an indefinite wait, and the default is upstream's behaviour. |
| Batch-shim arguments | Spawns through cross-spawn 7.0.6, the version its lockfile pins (`bun.lock:2813`, used at `packages/util/src/cross-spawn-spawner.ts:30`), which runs a `.cmd` or `.bat` target as `cmd.exe /d /s /c`, quotes each argument and caret-escapes its own metacharacter set (CR and LF are not in it), and escapes a second time only when the resolved path matches `node_modules/.bin/*.cmd` (cross-spawn `lib/util/escape.js:4-44`, `lib/parse.js:40-59`) | Refuses a leading argument that carries `&`, `^`, `%`, `!`, `"`, the pipe character, the less-than or greater-than sign, CR or LF (`src/OpenCode.Sdk/Hosting/Internal/BatchCommandLine.cs:23-25`, `:77-79`) | `%VAR%` and `!VAR!` expansion cannot be escaped reliably on a `cmd.exe` command line: whether an escape survives depends on percent and delayed expansion and on how many times the target re-parses its arguments, which the launcher cannot know for an arbitrary batch file (BatBadBut: CVE-2024-24576, CVE-2024-27980). |

The forced-exit wait observes the directly owned process. A whole-tree kill is asynchronous: the
direct process exiting does not guarantee that every descendant has finished exiting at that
instant. Launcher acceptance separately proves bounded descendant termination after a failed
start, before any test fallback cleanup.

`CreateClient(Action<OpenCodeClientOptions>?)` pins the connection identity fail-closed: the
delegate receives fresh options whose `Endpoint` and `Password` must remain null and whose
`Username` must remain the default `opencode`; other values cause `InvalidOperationException`.
On success the door leaves that instance unchanged and builds distinct options with its own
endpoint and credential (a started server's lease, a registration's password, or none), copying
the configured non-identity options, including headers and the handler. Every call builds a new
client for the caller to dispose.

Handler ownership follows
[Construction and transport ownership](#construction-and-transport-ownership).

The local lifecycle failures of every local-server door, standalone start, the background-service
doors and the service configuration alike, use `OpenCodeServerException : OpenCodeException`;
refused arguments are `ArgumentException`, the caller's cancellation is
`OperationCanceledException`, and a request a door sends to a running service
(`ShutdownPersistentPtyAsync`'s shutdown) fails on the API and transport planes.
A bounded stderr tail rides every startup
failure that reaches a running child: an exit before readiness (naming the exit code — on Windows in
its full 32 bits, a negative status code with its hexadecimal form — or on Linux and macOS the
terminating signal), a stdout that closed before readiness, a readiness timeout (naming the
configured bound), and a non-contract first stdout line (quoting it) all carry it. The pre-spawn
failures carry none, because nothing ran: an unresolvable command (naming the command, the
directories searched, and the extensions tried), a refused batch argument (naming the argument and
the shim), an unsupported POSIX platform, a spawn or pipe-creation failure (wrapping the underlying
`Win32Exception` or `IOException`, naming the caller's spelling and, when they differ, the resolved
path, and the working directory when one was set), and on Windows a server that could not be placed
in the job or resumed (wrapping the `Win32Exception`; the server was ended before it ran). A NUL in
a command entry, an environment entry or the working directory is refused with `ArgumentException`
for `options` before the command is resolved, because the spawn would silently cut the text there. An
environment entry whose value is null is refused the same way, and the message names the variable.
A caller token canceled before the launch boundary prevents process creation. Caller cancellation
observed during the readiness wait is reported through the public cancellation contract after the
child is torn down; cancellation during teardown does not reclassify an earlier failure.

Launcher acceptance is real-process and three-OS. Platform-specific behavior is tested on the
platform it represents; a successful compile is not a lifecycle proof.

## Connection modes

The SDK targets all three upstream connection modes, named after upstream's own verbs — no
invented method names, and every variation rides options arguments rather than a new door.

**Standalone start** (`Standalone.start` parity, upstream `packages/cli/src/services/standalone.ts`;
CLI `--standalone`) → `OpenCodeServer.StartAsync`, above: always a fresh private server on port
zero with its own generated lease credential, never discovering or attaching to another server, so
coexistence with any running server is safe by construction. The returned working object is the
only owner of its child. Process isolation is not state isolation: the child resolves the same
user data, state, cache, and config roots as any other opencode process on the machine unless the
caller redirects `XDG_DATA_HOME`, `XDG_STATE_HOME`, `XDG_CACHE_HOME`, and `XDG_CONFIG_HOME`
through `Environment` — observed on Windows as well as on Unix.

**Explicit endpoint** (CLI `--server` parity, `server-connection.ts:34-50`) →
`OpenCodeServer.ResolveAsync` with `Endpoint`. It probes `Server.GetInfoAsync` under a five-second
total deadline on the probe pipeline's clock, not the inactivity-only `NetworkTimeout`. A tagged
unauthorized response says either “requires a password; set OpenCodeServerResolveOptions.Password”
or “rejected the password”; transport failures and the deadline say “Could not reach server”, while
a protocol-status refusal, API error or malformed success body says “did not provide a compatible V2 health response”.
Those failures are `OpenCodeServerException` with the original exception inside; caller cancellation
propagates unwrapped with the caller's token and wins over the deadline. The explicit server's
version is compared ordinally with the SDK's internal pinned-release comparand, equal to the
receipt's release tag without `v`. A mismatch invokes the synchronous `OnServerVersionMismatch`
callback once and resolution continues; a null callback is silent and a callback exception
propagates. `ServerVersion` carries the probe's version. Unused `Service`, `Launch` and `Autostart`
options are neither read nor validated. Plain `OpenCodeClient` construction remains the no-probe form.

**Resolving a connection** (`ServerConnection.resolve`) → `OpenCodeServer.ResolveAsync`: explicit
Endpoint first; otherwise validate and copy Service, then use a standalone server when `Standalone`
is true or the channel config's `disabled` flag is true; otherwise locate the service and capture
its saved environment overlay once. `Endpoint` plus `Standalone`, and a non-null `Password` without
`Endpoint`, are refused before I/O. `Launch` is snapshotted only if Start is reached. With
`Autostart = false`, discover any version and start standalone on a miss; otherwise ensure with the
caller's policy, version and OnStart. The pin is never a managed version default. The returned
`OpenCodeServerConnection` composes the process-backed handle (ADR-0024), rather than replacing it:
disposal ends only its owned standalone server, and never stops an explicit server or a shared
service. `ServerVersion` is the registration's version in Service mode. In Standalone mode the readiness
line supplies no version, so it is null unless `OnServerVersionMismatch` is set: every standalone path
then asks the started server with the explicit endpoint's probe and compares the version the same way.
A 404 means a server older than opencode 2.0.6, which has no info route: the start goes on, the
callback is not called and `ServerVersion` stays null. Any other probe failure, a callback exception
and caller cancellation end the started server before they propagate. Without the callback no request
is sent. Only Service mode exposes `ServiceOperations`.

**Background service** (`Service.discover/ensure/stop`, public export `@opencode/client/service`)
→ the registration-file mode. The first-party CLI's `opencode serve --service` publishes `url`,
`pid`, `password`, `version`, and `id` in a registration file under the XDG state root, and
`OpenCodeServer.DiscoverAsync` reads that file, checks the daemon's status, and
returns a non-owning handle: `OwnsProcess` is false and disposal is a no-op (ADR-0024). The
contract is not in the OpenAPI document; the SDK ports the accepted-pin first-party chain and
pins every file it reads in `spec/source-watch.json` (ADR-0025). The null channel reads the shared
release registration `service.json` with no legacy migration; a named channel follows the CLI's
filename, sanitization, and legacy-migration rules; a direct registration path bypasses all three.
The channel's service config is read the CLI's way: a document whose members do not decode —
`disabled` must be a boolean, `remote` an object holding a string `route` (or, in the legacy
shape, a boolean), and `remoteAccepted` the literal `true` when present — is refused, as
described for the config store below; a legacy-shape document still reads, and only the current
shape is migrated.
Legacy config and registration donors are written as the CLI's decoded UTF-8 text: one leading
byte-order mark is dropped and each invalid sequence is replaced by U+FFFD. A donor whose decoded
text still begins with U+FEFF is not migrated.
The CLI's read rewrites a legacy-shape document in place. Discovery, Ensure and Stop leave that
repair to the CLI or a later shared config-store read. The daemon's next read sees the same `env`
overlay Ensure reads. `OpenCodeServiceConfiguration` reads and changes the config through that
store, as described below. Remote access is turned on through the
installed CLI by `OpenCodeServiceConfiguration.EnableRemoteAsync` and turned off by
`DisableRemoteAsync`; legacy config repair can also generate a route. The service's remote URL
reaches callers in `ServerInfo.Urls` while its tunnel is attached. The CLI's pairing command also
reads the `disabled` key
(`opencode pair` needs the service). `ResolveAsync` reads the config's `disabled` key after the config migration and
before the registration migration, as `resolve` does. The pinned client's `Service.discover`,
`ensure` and `stop` do not read it; neither do `DiscoverAsync`, `FindIncumbentAsync`, `EnsureAsync`, `StopAsync` or
`ShutdownPersistentPtyAsync`. A direct registration path has no config file and is never disabled.
Resolution and `EnsureAsync` use the same migrating and repairing config-store read as configuration
administration and throw its refusal, as opencode v2.4.3's `resolve` and `start` fail on a config its
read rejects (`packages/cli/src/services/service-config.ts:159-179`).
The registration and service-config files are read the way libuv opens files, sharing read, write,
and delete, so a poll never makes the daemon's remove-on-exit fail on Windows, and a UTF-8
byte-order mark is skipped as the CLI's decoder skips it. A daemon bound to every interface
registers the unspecified address (`0.0.0.0` or `::`), which Bun connects to as loopback and .NET
refuses as a target: the connect target becomes the same family's loopback, while the registered
URL is kept verbatim for identity.
The info probe is a raw `GET /api/info` through an owned non-redirecting handler with a
two-second bound. It uses Basic authentication when the registration has a password and sends no
credential otherwise, as upstream does. It rides neither the pipeline's decoration policy nor its
progress window, and
`ServiceInfoProbe` owns its transport and path, while `ServiceProbeResponseClassifier` decodes
only the required first-party pid/version evidence. Every owned loopback connect on Windows
(.NET 5 and later), in both the probe's transport (`LoopbackTransport`) and the pipeline's owned
handler, disables SYN retransmission (`SIO_TCP_INITIAL_RTO`, the option libuv, Go, and the pinned
client's own runtime set for loopback), so a refused port is reported at once instead of after the
retransmissions that would outlast the bound. The probe and the client's owned transport take the
same proxy decision: none for this machine, the environment's for every other address.
The pipeline's owned handler on .NET Framework keeps Windows' default SYN
retransmissions, so a refused loopback port reports through the connect bound's "did not answer"
text, not as a refusal: `HttpClientHandler` has no connect seam, and a refusal check before each
attempt would add a second mechanism to the hot path. A failed exchange is classified refusal
first. The caller's cancellation propagates before anything else. A refused connection anywhere in
the failure's chain of inner exceptions is no service, whatever the bound says: the runtime keeps
the refusal as the inner exception of the cancellation it rethrows when the bound expired
meanwhile. Only a refusal counts, not a failed name lookup or an unreachable network. Any other
failure counts as a timeout exactly when the bound expired, whatever its type (the pinned client's
`timedOut: signal.aborted`). A dead daemon therefore classifies as no service on every host once its
refusal reaches the runtime; only a probe whose bound expires before its connect is refused reports
a timeout. On `net472` and `netstandard2.0`, where the platform handler has no connect seam, the
probe learns the refusal over a raw pre-connect with the same option before it sends the request.
That connect takes no token, because the downlevel connect that takes one reports a cancellation in
place of a refusal that completes while the token is being cancelled. The bound closes its socket
instead, so a refusal stands, after the caller's cancellation as any failure does, and a connect
the bound cut short is the bound's timeout. This
private discovery decoder is independent of the generated public `ServerInfo` model, whose required `Urls` does not constrain discovery. Discovery returns null for a missing, unusable, or not-ready
registration and throws only for refused input (`ArgumentException`), caller cancellation, and an
unresolvable user home (`OpenCodeServerException`).
Like upstream, discovery uses a ready compatible registration without a password; its handle's
`Password` is null, and `CreateClient` sends no credential.

`OpenCodeServer.FindIncumbentAsync` is the pinned client's `incumbent`
(`packages/client/src/effect/service.ts:33-43`), which `opencode serve --service` runs before it
binds, to learn whether a compatible service already owns the address it would bind
(`packages/cli/src/server-process.ts:72-78`). It takes a required `url` and discovery's own options.
It locates and reads the registration as discovery does, then probes the registered service at
`url`, not at the registered URL, with the registration's credential, pid and version, through the
same info probe and its two-second bound; the unspecified address in `url` is connected as loopback,
as a registered one is. A URL carrying userinfo (`http://u:p@host`) is probed, as the CLI's Bun
runtime does, even though Node's `fetch` refuses it; such a handle's `CreateClient` refuses that
URL, as the client refuses userinfo. A compatible answer whose version matches a set
`ExpectedVersion` returns an `OpenCodeServerIncumbent`: a non-owning handle at `url` with the
registration's password and pid, and the service's `OpenCodeServerState`, which is `Ready` for a 2xx
answer, `Failed` for 500 and `Waiting` for any other answer that identifies the registered service.
Null covers what upstream answers as none: a missing or undecodable registration, whatever `url`
is, because upstream reads the registration before it looks at `url`; an absolute `url` that can
serve as a base but is not HTTP or HTTPS, such as `ws://127.0.0.1:4096`, which upstream's `fetch`
rejects and the SDK answers without a request; an answer that does not identify the registered
service; a timed-out probe; an authenticated 404 (an incompatible service); and another version.
A null `url` throws `ArgumentNullException`. Once a registration reads, a `url` that cannot serve as
the base of the info route's address, a relative one or an opaque one such as
`mailto:owner@example.com`, throws `ArgumentException`, where upstream's `new URL("/api/info", url)`
throws (`packages/client/src/service-probe.ts:55`). Otherwise the call fails only as discovery does.
Subject to the client's endpoint rules, the handle builds a client in every state, as upstream
returns the endpoint in every state.

`OpenCodeServer.StopAsync` is the CLI's `service stop`. It resolves the registration the way
discovery does (channel rules, legacy migration, or a direct file) and reads it once;
by default removes the handoff sidecar the CLI keeps beside the registration (`<file>.pty-handoff`); then ends
the registered process the way the pinned client's `terminate` does — `SIGTERM`, the pin's own poll
for the process to leave (every 50 ms, up to 230 times: the service's 10 s shutdown deadline and
the 1.5 s log-flush allowance on its expiry, which `SIGKILL` must not cut short), `SIGKILL` when it
is still there, the same poll again. On Windows both rungs are a hard kill, which is what the pinned
client's runtime does with a `SIGTERM` there. The registration is re-read and its `id`, `version`, `url`, and `pid`
compared before the first signal and before the removal, so a record another service replaced is
never signalled or removed; between the rungs it is not read, because it can disappear or change
hands before the signalled process exits, so the kill rung follows that process alone, as the pinned
client's does. The process is identified as (pid, start time), compared immediately before every
send and at every look of the poll, so a pid the operating system reuses during the stop is never
signalled and reads as the registered process being gone (ADR-0026); a reuse before the stop runs is
not detected, because the registration records no start time. A daemon that is an unreaped child of
this process is waited for until it is reaped, so at return its pid names no process, as the pinned
client's `kill(pid, 0)` check requires; a zombie another parent leaks reads as gone.
A missing or corrupt registration completes successfully; a sidecar that cannot be removed is
ignored, as the pinned client's `stop` ignores it, so the process is still ended; a process still
running after the kill rung throws `OpenCodeServerException`, the registration then left in place;
cancellation before a signal prevents it and after one ends the wait. Stop targets exactly one pid,
never a tree, is never implied by disposal or host shutdown, and may end a service other clients
share. `OpenCodeServerStopOptions.Pty` matches the pinned client's
`pty: "clear" | "handoff"`: null and `Clear` remove the ticket and the terminals end with the
service; `Handoff` asks the old service for a ticket and publishes it before termination. This
preservation is best-effort: preparation must succeed and the next `EnsureAsync` that starts a
service must adopt the ticket before it expires. A failed preparation still stops the service.

`OpenCodeServer.ShutdownPersistentPtyAsync` is the CLI's `shutdownPersistentPty`
(`packages/cli/src/services/server-connection.ts:80-87`), which the CLI's uninstall runs for each
registration, ignoring its failure, before it stops that service. It discovers the service
exactly as `DiscoverAsync` does, with the same options. A set `ExpectedVersion` is the one
recorded divergence (below). When discovery answers no service, the call does nothing and
completes. Otherwise it sends one `POST /api/experimental/persistent-pty/shutdown` to the
registered endpoint with the registration's credential, no location, and no request bound of its
own, as upstream's call has none, so the client's default per-read network window applies:
the service's persistent-terminal daemon stops with every terminal it owns, in every session,
and a daemon that is not running answers 204, which is success. A failure of that request
propagates as `OpenCodeApiException` or `OpenCodeTransportException` and nothing is retried;
discovery's own failures apply unchanged.
The call ends no service and is not a stop mode: `Clear` only removes the handoff sidecar and
never asks the daemon to end its terminals. It carries `OPENCODE002`, because it calls an
experimental route (`protocol-and-generation.md`, Protocol authority and surface).

`OpenCodeServer.EnsureAsync` is the CLI's managed-service election (`Service.ensure`). Its options
are validated and copied before the registration is read or anything is spawned; `Replace` and
`Error` need `ExpectedVersion`. A NUL in a command entry or an environment entry is refused during that
validation with `ArgumentException` for `options`, because a spawn would silently cut the entry; so is
an environment entry whose value is null, and the message names the variable. It
reuses a ready compatible daemon, replaces a version-mismatched one according to
`OpenCodeServerEnsureOptions.VersionPolicy` (Ignore strips the expected version, Replace keeps it in
the loop, Error discovers twice and throws on a ready mismatch without entering the loop), and
otherwise spawns at most two detached contenders (`opencode serve --service` by default) until a
service registers or the 120-second wall-clock bound expires. A `--service` boot resumes every
session the shared data marks as suspended and that has no parent, including one another process is
still running, so both drive it; `StartAsync`'s `serve --stdio --port 0` doesn't take that path
(measured on 2.2.5). A daemon whose health protocol is
incompatible (an authenticated 404 on `/api/info`) fails the call while its version satisfies the
loop's requirement; only an unmet version requirement replaces it. A ready compatible registration
without a password is reused as upstream reuses it, and its handle's `Password` is null.
As upstream's contender does, the SDK drops inherited `APPIMAGE`, `APPDIR`, `ARGV0` and `OWD` before
applying `Environment`; exact uppercase caller values win, while mixed-case spellings are dropped
on Windows and remain separate variables on POSIX.
A nonzero exit or terminating signal is reported with its status and any retained stderr. An
illegal-instruction end (`SIGILL` on Linux and macOS, exit status `0xC000001D` on Windows) adds
upstream's advisory that the CPU may be too old, with its troubleshooting link; it is advice, not a
diagnosis.
The first contender failure is held: while it stands no further contender is recruited,
the call throws it once no contender is left live, and the bound expires with it rather than with
the timeout. Three consecutive probe timeouts on one registered daemon end it through the stop
ladder — like Stop, Ensure may end a service other clients share — after which a contender starts at
once. The replacement stop reads the registration afresh and acts on the service registered now,
as upstream's `stop` does; the terminator's identity check then skips a record that changed again
since. Its handoff or sidecar clear is best-effort and never skips the terminate, its
failures do not end the election, and when no contender failure is held the last one becomes the
timeout's inner exception. After a recovery or a replacement stop, contenders that are the stopped
process or have finished are released and a held failure is dropped. The spawned command registers
where its own compiled channel and environment say, so `Channel`, `Command`, and `Environment` must
agree with the registration the call reads, or the call waits out the bound. Contenders are reaped
by the SDK as they exit. A contender counts as finished at an observation error, at the end of its
stderr once its exit has been observed, or 100 ms after a poll first observes the exit, as upstream's
contender does (`service-contender.ts:13-15,50-57`): a process the server started can inherit
stderr and hold it open long after the server exits. The election then drops the contender, but its
stderr is still read until the pipe closes, so while the host runs such a process never writes into
a closed pipe. On Windows a contender starts the way libuv starts a Node child spawned `detached`
and `windowsHide` with no standard stream inherited: `DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP | CREATE_NO_WINDOW` with `STARTF_USESHOWWINDOW` and `SW_HIDE`, so it has no
console, roots a process group of its own, and any window it opens starts hidden. A batch shim,
such as npm's `opencode.cmd`, is the exception: its `cmd.exe` starts with `CREATE_NO_WINDOW` and
not detached, because a detached `cmd.exe` has no console to hand the program it runs, which would
then take a new console with a visible window and standard streams of its own in place of the
stderr pipe; that program inherits a console with no window, shared with no other process. `OnStart` fires
at most once. The returned handle is the same non-owning
shape discovery returns. Persistent-terminal sidecar I/O is behind `IServicePtyHandoff`: `prepare`
requests the handoff ticket under the request bound, raised to at least 3 s for this request only
(upstream's `HANDOFF_TIMEOUT`, `pty-handoff.ts:15,33`), through the SDK's own request pipeline and keeps
it raw, so it reaches the replacement exactly as the route answered it — the receiving daemon
decodes it with its own schema — and publishes it beside the registration through an owner-only
temporary file and a replace-on-success rename (on Windows the POSIX-semantics rename recorded
below). It reuses
a fresh matching sidecar and never fails the replacement, only the caller's cancellation propagates:
whenever the request fails or answers no usable ticket (no `handoff` member, a ticket missing a
member the pin knows, or an expired one), it first re-checks for a sidecar a concurrent caller
published, then shuts the daemon's terminals down, ignoring any failure, and publishes a null
sidecar with a 30-second expiry; a sidecar that cannot be published leaves the replacement without a
handoff. `environment` adopts an unexpired sidecar whose source still matches the current
registration (or whose registration is gone) as `OPENCODE_PTY_HANDOFF` and removes the variable
otherwise; `complete` clears only a sidecar a different source wrote, with no expiry check; and
`clear` removes it idempotently, the same seam Stop's handoff step routes through.

`OpenCodeServiceConfiguration` provides typed access to the CLI's `service get`, `set`, and `unset`
over the selected channel's config. `OpenCodeServiceConfigOptions.Channel` follows the channel rules
above, with null selecting the shared `service.json`; `InstalledVersion` is used only by the
registration migration of an SDK stop the operation runs. `ReadAsync` is `get` with no key: it
returns the saved settings without the password or remote route, represents remote access as on or
off, and stops nothing. `GetOrCreatePasswordAsync` is `get password`: it returns a nonempty stored
password, or generates 32 random bytes in unpadded base64url, stores them, and returns that
password. It stops nothing.

[SDK-managed writes](../../GLOSSARY.md#connection-modes) are defined in the glossary.

The store has one shared read. When the current config is absent, not merely unreadable, it
considers the legacy donor: a current-shape donor the strict reader can materialize is migrated
exclusively through the decoded-text migration above. A donor the CLI may copy but the strict
reader cannot materialize produces a refusal result instead. A present config that cannot be read,
or that the strict reader cannot materialize, also produces a refusal.
`ReadAsync` and SDK-managed writes turn that result into `OpenCodeServerException` naming the
refused file. A legacy boolean `remote` is repaired and written in place: true becomes a route
generated from eight random bytes in lowercase hex, and false drops the member. `ReadAsync`
otherwise writes nothing: a current-shape document or an absent file with no admissible donor
creates no config or directory. Resolution and remote-on consume the same read result with
the refusal handling described in their contracts.

SDK-managed writes serialize the whole decoded and merged document as the CLI's `write` does.
Decoded members start in schema order: `disabled`, `remote`, `remoteAccepted`, `hostname`, `port`,
`password`, `cors`, `env`. Unknown members and extra members inside `remote` are dropped. A remote
member repaired by that read follows the other members; assigning a present member keeps its
position, assigning an absent member adds it last, and removing a member drops it. Environment
names follow JavaScript object order: canonical array-index names from 0 through 4294967294 first,
numerically ascending, then other names in insertion order. Output follows `JSON.stringify` with
two-space indentation and a final newline.

The write creates the config directory, writes to the config path followed by a dot, this process's
pid and `.tmp`, then renames that file over the config. A new temporary file is owner-only where
the platform supports mode 0600; Windows inherits the parent directory's DACL. An existing
temporary file is truncated and overwritten without changing its access mode. The rename has one
initial attempt and up to 20 retries, 10 ms apart, on the injected clock.
Nothing serializes writers. Separate processes use separate temporary names; writes in one process
share a name and can interfere, and the last successful rename determines the published file. A
failed write or exhausted rename leaves any temporary file in place. Filesystem failures at
directory creation, temporary writing or final rename become `OpenCodeServerException` naming the
config and temporary file, with the filesystem exception inside.

The nine changing operations are `SetDisabledAsync`, `SetHostnameAsync`, `SetPortAsync`,
`SetPasswordAsync`, `SetCorsOriginsAsync`, `SetEnvironmentVariableAsync`, `DisableRemoteAsync`,
`UnsetAsync`, and `UnsetEnvironmentVariableAsync`. Each reads first. Every set and unset except
`SetDisabledAsync(false)` and `UnsetAsync(OpenCodeServiceSetting.Disabled)` then stops the
registered service as `StopAsync` does for the same channel and installed version, with the default
persistent-terminal clear, reads again, merges, and writes. The two exceptions merge and write
after their first read without stopping. Nothing restarts the service. A stop that throws prevents
the requested merge and final write; a donor copy or repair already made by the first read stays.
The second read may also refuse after the service has stopped. Every successful set and unset
writes, even when its value was already stored or no file existed.

`SetPortAsync` accepts 1 through 65535. Hostnames, passwords, and environment names and values may
be empty strings; null arguments and undefined unset settings are refused. `SetCorsOriginsAsync`
requires a nonempty list, trims each item with ECMAScript's WhiteSpace and LineTerminator set,
refuses commas inside an item, and preserves order and duplicates. Its `CorsOriginPolicy` accepts
an item only when it exactly equals the reconstructed HTTP or HTTPS origin. It uses .NET's `Uri`,
ACE-label validation through `IdnMapping`, and IP handling. When `Uri.TryCreate` refuses the whole
item, the fallback takes the host as the text after `://` up to the first `:`, or the end of the
item when there is no colon. It requires only lowercase ASCII letters, digits, dots, hyphens,
underscores, `!$&'()*+;=~"{}`, or grave accents. A fixed replacement host lets `Uri` parse the
scheme and port while reconstruction keeps the original host. This admits empty labels and ordinary
ASCII names without a DNS length limit; ACE (`xn--`) labels follow the recorded divergence below.
A numeric final label is checked after removing at most one terminal empty label. The oracle
`tools/oracles/service-config.ts` compares a checked corpus with the CLI's own WHATWG-based
validation, including these host classes; this bounded evidence does not establish full parser
equivalence. Invalid values are refused with an `ArgumentException` subtype before configuration
I/O, stopping, or CLI execution.

- Recorded divergence: upstream accepts valid ACE labels over 63 characters; the SDK refuses them.
  Reason: .NET's `IdnMapping` always enforces the 63-character label limit and has no switch to
  disable it. DNS limits a label to 63 octets (RFC 1035), so no resolvable host is lost
  (maintainer's decision, 2026-11-17, #945). Reversal: `IdnMapping` gains a way to skip its
  label-length check, or a consumer needs an ACE label over 63 characters. Pinned by
  `CorsOriginPolicyTests.IsOrigin_Should_Preserve_Recorded_Upstream_Differences`.

`DisableRemoteAsync` is both `set remote false` and `unset remote`: it stops the service, forgets
the route and records `remoteAccepted` when remote access was enabled, leaving that marker
unchanged otherwise. Setting an environment entry preserves its position when already present;
unsetting an entry removes `env` and appends the remaining map last, or drops it when empty.
`UnsetAsync` selects Disabled, Hostname, Port, Password or CorsOrigins through
`OpenCodeServiceSetting`; remote access and environment entries use their dedicated operations.

The public config view has no password or route property. Its default string representation and
the internal config document's do not print their members. Store diagnostics name paths rather
than stored credential fields. Within this administration surface, `GetOrCreatePasswordAsync` is
the result that returns the password and `EnableRemoteAsync` is the result that returns the route.

`OpenCodeServiceConfiguration.EnableRemoteAsync` is `set remote true`. It delegates tunnel setup
to the installed CLI's own OpenTunnel client rather than porting that client (maintainer's decision,
2026-11-15, #213). `OpenCodeServiceConfigOptions.CliCommand`, defaulting to `opencode`, supplies the
executable and leading arguments; the first entry is resolved as the standalone launcher's command,
and `service set remote true` is appended after the leading arguments. Only `EnableRemoteAsync`
reads `CliCommand` and `Environment`. It captures both before resolution and layers the environment
entries over the host environment for the child. A null environment value is refused by the
variable's name, as at the two starts. No SDK-generated password is injected; inherited or
explicitly supplied credentials remain. Standard output is drained and discarded, and standard
error is retained as a bounded tail even when the host sets `OPENCODE_PRINT_LOGS=1`.

The CLI creates or resumes the device's tunnel, which can take up to five minutes, then stops its
own channel's registered service and stores or reuses its route. Nothing restarts the service.
There is no SDK config read before the CLI run, no pre-run administrative refusal, and no SDK
service stop or config write during that run: the installed CLI uses its own read and write
behavior, including on documents SDK-managed writes refuse.

After CLI success, the SDK obtains the selected config's route through the store's shared read.
That read may migrate a donor or repair and write a legacy remote value; it is not a separate
read-only route parser. A refused document is unavailable for this purpose rather than an
administrative write refusal. If the shared read yields no readable route, the operation throws
`OpenCodeServerException` naming the selected config; roots and repair failures can also propagate.
The returned route is the secret part of the remote address, hidden by the CLI's own `get`.
Treat the route as a credential (maintainer's decision, 2026-11-15, #213).

For the CLI runner, exit code 0 is success; every other end, an unknown status included, throws
`OpenCodeServerException` carrying the exit description and bounded stderr tail. That tail is
external CLI text and can contain whatever the CLI printed, including secrets. An unresolvable
command throws before a child starts. Caller cancellation during the run ends the child through
the launcher's cleanup ladder. The subsequent shared read receives the same caller token;
cancellation after CLI success can throw while remote access remains enabled.

The CLI writes its own compiled channel's config under its environment's roots, while the SDK
reads under its process's roots and selected Channel. The SDK reads the config that `CliCommand`,
`Channel` and `Environment` select together. It does not check that they agree. A mismatch is not
checked before the run. A missing readable route is reported afterward, but a readable route
already present in the wrong selected config can leave a mismatch undetected.

The background service's recorded divergences from upstream on Windows (ADR-0031):

| Divergence | Upstream | SDK | Reason |
|---|---|---|---|
| Sidecar and service-config publish | The pinned client's `publish` (`packages/client/src/pty-handoff.ts`) renames the temporary file over the persistent-terminal handoff sidecar with `node:fs` `rename`, which fails with `EPERM` while any handle holds the destination, whatever that handle shares. Upstream's `write` (`packages/cli/src/services/service-config.ts:180`) uses a plain `fs.rename` for the service config, with 20 retries 10 ms apart. | A POSIX-semantics rename: `SetFileInformationByHandle(FileRenameInfoEx)` with `FILE_RENAME_FLAG_REPLACE_IF_EXISTS` and `FILE_RENAME_FLAG_POSIX_SEMANTICS`, on a source opened with `DELETE` access. A system or volume that refuses it with `ERROR_INVALID_PARAMETER`, `ERROR_NOT_SUPPORTED`, or `ERROR_INVALID_FUNCTION` (Windows before 10 1607, some Windows Server 2016 installations, FAT, ReFS, some network shares; the codes Git's own POSIX-semantics rename falls back on) takes the platform replace instead: `MoveFileEx` with `MOVEFILE_REPLACE_EXISTING`, or `File.Replace` on the downlevel targets. `ServiceConfigStore.WriteAsync` calls `ServiceFileSystem.Rename` through `RenameAsync`; the SDK keeps the config's 20 retries 10 ms apart, and each attempt uses this POSIX-semantics rename with its platform fallback (maintainer's decision, 2026-11-17, #939). | The sidecar's publish or the service config's write can meet holders the SDK does not control, such as real-time antivirus and the indexer, and they open a fresh file with delete sharing, as the SDK's own reader does. The POSIX-semantics rename replaces the destination under them, and they keep reading the contents they opened, so the failure class is removed rather than retried. It is the rename Bun itself makes in its install path. A holder that opened the sidecar without delete sharing still fails the publish, and the replacement then starts without a handoff, as after any failed publish. |
| Case-only collision in a non-ASCII name | Bun's spawn groups spellings with JavaScript's `toUpperCase`, which applies full Unicode case mapping, so `straße` and `STRASSE` are one variable | Groups with `ToUpperInvariant`, so those two stay separate variables. 158 code points map differently, none of them ASCII: those with a multi-character uppercase (`ß`, `ŉ`, `ΐ`) or a mapping .NET doesn't have (`ı`, `ƛ`) | No ASCII name is affected. The base class library has no full case mapping, so matching it would mean carrying a case table in the SDK for names that environment variables rarely use. |

The divergence is reversed when upstream changes its publish or the service config's write to one
that survives such holders, or when the POSIX-semantics rename proves unsound on a volume the SDK
supports.

The daemon side of the lifecycle is the spawned CLI's, not the SDK's: the incumbent check, the
exit-0 loser on a port another daemon holds, the `chdir` into the user home, and the registration
write all run inside `opencode serve --service` (`server-process.ts`), and the election reads a
loser's exit 0 the way upstream's does. `ServiceOperations.ReconnectAsync` and `RestartAsync` are
the managed connection's `reconnect` and `restart`: paths and the overlay (including captured
absence) were read once at resolve, so neither operation locates, migrates or reads config again.
Both ensure with Ignore and without OnStart; restart first stops with
`Pty = OpenCodeServerStopPtyMode.Handoff`, then ensures only if Stop succeeded. Ticket preparation
and adoption before expiry preserve terminals best-effort. Both return a new non-owning handle;
the connection's Endpoint, Server and ServerVersion still describe the resolve. Plain `StopAsync`
then `EnsureAsync` remains the CLI's `service restart`, where persistent terminals end. Unlike the
resolver snapshot, public Ensure reads the config anew at every spawn.

Each background-service door chooses `TimeProvider.System` once at its composition root:
Discover supplies its probe, from one factory that `ShutdownPersistentPtyAsync` and
`FindIncumbentAsync` share; Stop shares it across the handoff and terminator; Ensure shares it
across the election collaborators and spawned contenders. The service configuration chooses no clock
of its own: its door takes the standalone launcher root's clock from `LauncherSeams.Time`, and its
write's rename retry, the stop its operations run, and the CLI run that turns remote access on share
it. Stop and the election share the same handoff step. Internal collaborators require that provider,
including the handoff ticket's request pipeline.
Request deadlines, election and termination polls, contender exit backoff, and the 100 ms stderr
drain after a contender's exit run on it. Election deadline comparisons and spawn stamps read UTC, and handoff expiry reads UTC epoch milliseconds;
neither is a monotonic elapsed-time policy. Each request deadline arms after probe headers, after
ticket pipeline construction, or at entry to the separate shutdown fallback, respectively.

Resolve reuses the launcher's clock for config repair; the explicit bound uses the probe pipeline's clock; located discovery
shares Discover's factory, and located Stop and Ensure share their respective doors' roots.

`BannedSymbols.Clock.txt` bans the system clock in shipped src outside the five counted
composition roots: launcher, client pipeline, Discover, Stop and Ensure.

Where the SDK deliberately differs from the pinned chain, it differs here, each for a recorded
reason (ADR-0031):

- **CLI flags become options.** A library has no command line; the options preserve the same
  precedence. Reversal: upstream exposes resolution in a client package with different inputs.
- **Explicit Password is an option, not an environment read.** Its first unauthorized message
  names `OpenCodeServerResolveOptions.Password`, not upstream's `OPENCODE_PASSWORD`, because a
  remedy naming an unread variable would mislead. Reversal: the maintainer reverses the no-env-var
  rule, or upstream's client package reads those variables for an explicit endpoint.
- **Version warnings use a silent-by-default callback, not stderr.** A library owns no console;
  the callback follows OnStart's shape, and ServerVersion exposes the same fact. Reversal: the SDK
  adopts a general diagnostics channel.
- **A standalone start checks the version when the callback is set.** Upstream does not check: it
  starts its own program again, so both versions are equal. The SDK starts the `opencode` that it
  finds. Reversal: the SDK ships or pins the CLI binary it starts.
- **The explicit comparand is the pinned release, not a compiled CLI identity.** The SDK has no
  such identity. Reversal: it ships or pins the CLI binary it starts, or upstream publishes a
  version the SDK can carry.
- **Managed Replace/Error require the caller's ExpectedVersion.** The pin is never a default:
  the SDK spawns PATH `opencode`, not itself. Reversal: the same binary/version condition as the
  explicit-comparand divergence.
- **Probe failures use OpenCodeServerException with InnerException.** This is the idiomatic .NET
  form of upstream's `Error(message, { cause })`. Reversal: upstream exports typed connect errors.

- **Stricter readers than upstream's `JSON.parse`.** The registration and service-config readers
  refuse a repeated member. The registration reader also refuses a pid that is not a positive
  32-bit integer and a URL that is not absolute HTTP or HTTPS. For discovery, incumbent lookup,
  Ensure, Stop and persistent-terminal shutdown, a refused registration reads as absent. Resolution,
  Ensure and configuration administration throw the shared config read's refusal, as described below.
  Reason: the repository's fail-closed boundary, which treats malformed state as missing rather
  than acting on it. For the pid the mechanism is hard: upstream's promise client reads the
  registration with an unchecked `JSON.parse` (`packages/client/src/promise/service.ts:118` at the
  pin) and signals its pid (`:156`), and on POSIX a pid of 0 signals the caller's own process group
  and a pid of -1 every process the caller may signal. The SDK's reader refuses a pid that is not
  a positive 32-bit integer (`src/OpenCode.Sdk/Hosting/BackgroundService/Internal/Registration/ServiceRegistrationReader.cs`,
  `Read`'s `StrictJson.TryGetProcessId` and `processId <= 0` guards). Upstream's Effect client, which the
  CLI uses, already refuses a pid that is not a positive integer
  (`packages/client/src/effect/service.ts:146`).
- **A refusal is no service even when the probe's bound expires with it.** Upstream reads every
  rejected exchange as `timedOut: signal.aborted`; its runtime settles a refused loopback connect
  within microseconds, before its abort timer fires, so there too a refusal reads as no service.
  The probe reads the refusal before the bound. Reason: the bound's timer runs on a thread of its
  own, so under load it could expire after the runtime saw the refusal and before the probe read the
  failure, a window only the SDK had, which counted a dead daemon toward the three-timeout recovery.
  The one case that still differs: where upstream's abort timer runs before its settlement, upstream
  reports a timeout and the SDK reports no service. Recorded risk: on Windows a full listen backlog
  answers a connect with a reset, so a live but overloaded daemon reads as no service, and Ensure
  starts a contender that loses the race to register and exits 0; upstream's runtime gives the same
  answer there. Reversal: upstream states that a refusal its bound overtakes counts as a timeout by
  design.

- **A set `ExpectedVersion` narrows the persistent-terminal shutdown.** Upstream's
  `shutdownPersistentPty` removes the version requirement before it discovers
  (`server-connection.ts:83`), so it reaches any ready compatible service.
  `ShutdownPersistentPtyAsync` takes discovery's own options, whose `ExpectedVersion` is null by
  default, which is the same any-version discovery; a caller who sets it reaches only a service
  at that version, and otherwise the call does nothing. Reason: a superset of upstream's
  behaviour that reuses discovery's options type instead of a near-copy without the member
  (maintainer's decision, 2026-11-15, #848). Reversal: upstream gives `shutdownPersistentPty` a
  version requirement of its own, or the maintainer asks for exact parity.

- **`FindIncumbentAsync` parses the host as .NET does.** It takes a `Uri`, so a host that WHATWG
  rejects but .NET accepts, such as `example.42`, is probed and answers null where upstream's
  `new URL` throws. Reason: parity would reimplement WHATWG's host, IPv4 and IDNA rules for hosts
  no loopback service uses (maintainer's decision, 2026-11-15, #847). Reversal: a consumer needs the throw.

- **The service configuration refuses a document it cannot prove the CLI would fail to read.**
  (maintainer's decision, 2026-11-15, #213). The CLI's UTF-8 decoding and JSON parse can retain
  settings the SDK's strict materializer refuses, including repeated members, escaped lone
  surrogates and malformed UTF-8 replaced during decoding. The shared config read returns a refusal
  when the file cannot be read or strict materialization fails, whether or not the CLI's read would
  also reject the document.
  `OpenCodeServiceConfiguration.ReadAsync` and SDK-managed writes, including
  `GetOrCreatePasswordAsync`, turn that result into `OpenCodeServerException` naming the file.
  Donor classification uses the current shape alone, as the CLI's migration does, and refuses an
  unmaterializable donor the CLI may copy before copying it. The first read precedes any requested
  service stop; a stopping edit checks again after the stop, and migration or repair already made
  by an earlier read remains. A document the CLI cannot read is refused too:
  opencode v2.4.3's read fails with `InvalidError` on it, so an SDK-managed edit never replaces it from
  empty config. `ReadAsync` refuses even a current-shape document needing no repair, because returning
  empty config would misrepresent settings the CLI reads. Resolution and `EnsureAsync` throw the same
  refusal.
  `EnableRemoteAsync` has no protective config read before delegating to the CLI; its later shared
  read reports a refusal as no readable route. Reason: SDK-managed edits must not erase settings
  the CLI would retain, whether in the config or an admissible legacy donor (maintainer's decision,
  2026-11-15, #213). Reversal: the strict reader admits what the CLI's parse admits, or the
  maintainer asks for the CLI's literal behavior (maintainer's decision, 2026-11-15, #213).

Everything else follows the chain at the pin.
