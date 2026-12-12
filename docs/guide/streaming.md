# 📡 Streaming

Date: 2026-12-12

Two server-sent event streams, both surfaced as `IAsyncEnumerable<T>` and both riding the same
transport as ordinary calls: the **live event stream** for everything happening in the server
process, and the **durable session event stream** for one conversation.

- [🔊 The live event stream](#-the-live-event-stream)
- [📜 A single session's log](#-a-single-sessions-log)
- [🧩 Unknown events do not break your consumer](#-unknown-events-do-not-break-your-consumer)
- [⏹️ Cancellation and lifetime](#️-cancellation-and-lifetime)
- [💥 Stream error channels](#-stream-error-channels)

## 🔊 The live event stream

`EventsClient.SubscribeAsync(EventSubscribeRequest?, OpenCodeRequestOptions?, CancellationToken)` yields `IEvent` — the union of every event the
pinned snapshot declares. Pattern-match the ones you care about and let the rest fall through:

```csharp
using var window = new CancellationTokenSource(TimeSpan.FromMinutes(5));

await foreach (var @event in client.Events.SubscribeAsync(cancellationToken: window.Token))
{
    switch (@event)
    {
        case SessionExecutionSucceeded succeeded:
            Console.WriteLine($"session {succeeded.Data.SessionId} finished its turn");
            break;
        case UnknownEvent unknown:
            Console.WriteLine($"unknown event {unknown.Type}: {unknown.Payload.GetRawText()}");
            break;
        default:
            Console.WriteLine($"{@event.GetType().Name} ({@event.Type})");
            break;
    }
}
```

`IEvent` carries exactly one common member, `Type` — the wire discriminator. Every concrete event
type adds its own payload, so a `switch` on the type is the way in; `@event.Type` is there for
connection markers, logging, and the frames you have not written a case for.

A plugin's RPC events arrive as `EventRpc`. To read one definition's events with typed data, see
[A definition's events](requests.md#-a-definitions-events).

### 🧭 Routing by session

Every typed event that belongs to one session implements `ISessionScopedEvent`, whose `SessionId`
names that session, so you can keep the events of one session without listing their types. An
event that arrives as `UnknownEvent` is not one of them; the `SessionOf` helper under
[Waiting for a turn to end](#-waiting-for-a-turn-to-end) also reads its `data.sessionID`:

```csharp
await foreach (var @event in client.Events.SubscribeAsync(cancellationToken: window.Token))
{
    if (@event is ISessionScopedEvent { SessionId: var id } && id == sessionId)
    {
        Console.WriteLine($"{@event.Type} in {id}");
    }
}
```

The form events are not among them: a form's session id can be `"global"` rather than a session,
and `form.created` carries it inside the form. Read `Data.SessionId` on `FormCancelled` and
`FormReplied`, and `Data.Form.SessionId` on `FormCreated`.

### 🙋 Answering permissions and questions

Upstream's built-in permission actions are `shell` for shell commands, `edit` for file edits,
and `question` for the question tool itself. A wildcard `*` Ask rule gates questions too: that
permission must be answered before `FormCreated` arrives. Use explicit action rules when you
want questions answered without a permission ask, as below.

With `OpenCode.Sdk` and `OpenCode.Sdk.Models` imported, pass a client, a catalog `ModelRef`,
a prompt, and a cancellation token to this method. It creates a fresh session in the server's
working directory and returns its observed events. This demonstration approves shell calls
`Once`, rejects edits, and answers non-multiple questions with `green`; replace those choices
with your host's approval and input UI. Start listening before prompting, including the
`server.connected` barrier, and route form events separately from session-scoped events.

`SessionFormReplyRequest.Answer` is an `IReadOnlyDictionary<string, FormValue>`, keyed by the
form's fields. `IFormField.Key` and other members read through a union interface are nullable:
the unknown-arm carrier has no typed values. Fail explicitly for a missing key or an unsupported
field rather than using `!` or silently omitting it; this recipe handles `FormStringField` only.

Reject settles every pending ask of the session;
without feedback, the turn is interrupted once the step's tools settle. Outside a demonstration,
pass a `Message` with every Reject, as opencode's own client does; a Reject without one has side
effects on [background jobs](#-waiting-for-a-turn-to-end). The recipe below rejects without one
to show the interrupt. This recipe answers what
is still pending and treats a sibling its Reject already settled as done, as upstream's client
does, but tolerates typed not-found only after its own earlier Reject in that session: a
genuinely new ask after that Reject is still pending, so its reply succeeds and never needs the
tolerance. Pass an empty `replies` list to record successful and absorbed replies.

```csharp
static async Task<IReadOnlyList<IEvent>> AnswerAsksAsync(
    OpenCodeClient client, ModelRef model, string prompt, CancellationToken token,
    List<(string Id, string Outcome)> replies)
{
    var created = await client.Sessions.CreateSessionAsync(new SessionCreateRequest
    {
        Model = model,
        Permissions = new List<PermissionRule>
        {
            new() { Action = "shell", Resource = "*", Effect = PermissionEffect.Ask },
            new() { Action = "edit", Resource = "*", Effect = PermissionEffect.Ask },
            new() { Action = "question", Resource = "*", Effect = PermissionEffect.Allow },
        },
    }, cancellationToken: token).ConfigureAwait(false);
    var session = client.Sessions.GetSessionClient(created.Session.Id);
    var events = client.Events.SubscribeAsync(cancellationToken: token).GetAsyncEnumerator(token);
    await using var eventLifetime = events.ConfigureAwait(false);
    if (!await events.MoveNextAsync().ConfigureAwait(false) || events.Current.Type is not "server.connected")
    {
        throw new InvalidOperationException("The bus did not start with a server.connected frame.");
    }
    await session.PromptAsync(new SessionPromptRequest { Text = prompt }, cancellationToken: token).ConfigureAwait(false);
    var observed = new List<IEvent>();
    var pending = new HashSet<string>();
    var rejectedSessions = new HashSet<string>();
    while (await events.MoveNextAsync().ConfigureAwait(false))
    {
        var current = events.Current;
        var belongs = current switch
        {
            FormCreated form => form.Data.Form.SessionId == created.Session.Id,
            FormReplied form => form.Data.SessionId == created.Session.Id,
            // SessionOf and EndsTurn are shown under "Waiting for a turn to end" below.
            _ => SessionOf(current) == created.Session.Id,
        };
        if (!belongs)
        {
            continue;
        }
        observed.Add(current);
        switch (current)
        {
            case PermissionReplied reply:
                pending.Remove(reply.Data.RequestId);
                break;
            case PermissionAsked ask:
                pending.Add(ask.Data.Id);
                pending.ExceptWith(observed.OfType<PermissionReplied>().Select(reply => reply.Data.RequestId));
                if (!pending.Contains(ask.Data.Id))
                {
                    break;
                }
                try
                {
                    await session.ReplyToPermissionAsync(ask.Data.Id, new SessionPermissionReplyRequest
                    {
                        Decision = ask.Data.Action == "shell" ? PermissionReply.Once : PermissionReply.Reject,
                    }, cancellationToken: token).ConfigureAwait(false);
                    if (ask.Data.Action != "shell")
                    {
                        rejectedSessions.Add(created.Session.Id);
                    }
                    replies.Add((ask.Data.Id, "succeeded"));
                }
                catch (OpenCodeApiException error) when (error.Error is PermissionNotFoundError
                    && rejectedSessions.Contains(created.Session.Id))
                {
                    // Reject settles every pending ask of the session; like upstream's client,
                    // a sibling it settled answers not found.
                    replies.Add((ask.Data.Id, "absorbed"));
                }
                break;
            case FormCreated form:
                var detail = await session.GetFormAsync(form.Data.Form.Id, cancellationToken: token).ConfigureAwait(false);
                var answer = new Dictionary<string, FormValue>();
                foreach (var field in detail.Form.Fields)
                {
                    var key = field.Key ?? throw new InvalidOperationException("A form field has no answer key.");
                    if (field is not FormStringField)
                    {
                        throw new InvalidOperationException($"This recipe needs a string field, not {field.Type}.");
                    }
                    answer.Add(key, FormValue.FromText("green"));
                }
                await session.ReplyToFormAsync(form.Data.Form.Id,
                    new SessionFormReplyRequest { Answer = answer }, cancellationToken: token).ConfigureAwait(false);
                break;
            case var turnEnd when EndsTurn(turnEnd, created.Session.Id):
                return observed;
        }
    }
    throw new InvalidOperationException("The bus ended before the turn ended.");
}
```

### ⏳ Waiting for a turn to end

`client.Experimental.WaitForSessionAsync` waits until the session's agent stops running in this
server process, and returns at once when the session is idle. Upstream serves it as an
experimental route, so it needs an [opt-in](experimental.md#opencode001) (`OPENCODE001`):

```csharp
var session = client.Sessions.GetSessionClient(sessionId);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));

await session.PromptAsync(new SessionPromptRequest { Text = "Summarize this repository." }, cancellationToken: deadline.Token);
await client.Experimental.WaitForSessionAsync(sessionId, cancellationToken: deadline.Token);
```

As upstream implements it at the pin, a tool call that waits for a permission reply keeps the turn
running, so the wait does not end while that ask is pending. If the turn's tools can ask, start the
event listener before you prompt: upstream's own CLI subscribes first and
[answers asks from the event stream](#-answering-permissions-and-questions) while it waits.

The deadline is yours. The call has no network inactivity window unless you set one for it with
`OpenCodeRequestOptions.NetworkTimeout`; the client-wide `OpenCodeClientOptions.NetworkTimeout`
does not reach it. If you set a window, the call fails if the send or a buffered body read stalls
for that long. Your cancellation token, as above, is its total deadline (see
[how long a call may wait](requests.md#️-how-long-a-call-may-wait)).

The event bus is the alternative, and it is where those asks arrive.

A session's turn ends with exactly one of three events: `SessionExecutionSucceeded`,
`SessionExecutionFailed`, or `SessionExecutionInterrupted`. The server publishes one each time the
session goes from working to idle, however many prompts it worked through. The samples here stop
on any `SessionExecutionInterrupted`, including one whose `Reason` is `Shutdown`. That interrupt means
the server is stopping, and the server resumes the turn after it restarts, with a new
`SessionExecutionStarted`. One exception at opencode v2.4.3: a Reject without a `Message` also ends
the turn with `Shutdown` while the server keeps running, and that turn resumes after a later
restart (open upstream as [anomalyco/opencode#54180](https://github.com/anomalyco/opencode/issues/54180)). The bus [reconnects](#-a-live-bus-that-reconnects) by itself once the
server is back, so to follow the resumed turn keep reading under your own deadline.

Match the three on their wire `Type`, not on their .NET type. A turn-end event whose payload has
drifted from its declared shape arrives as `UnknownEvent`, so a typed match would never see it and
the wait would run to its deadline. An `UnknownEvent` is not an `ISessionScopedEvent` either, so its
session comes from the raw payload. These two helpers do both, and the samples below use them:

```csharp
using System.Text.Json;

static bool EndsTurn(IEvent @event, string sessionId) =>
    @event.Type is "session.execution.succeeded" or "session.execution.failed" or "session.execution.interrupted"
    && SessionOf(@event) == sessionId;

static string? SessionOf(IEvent @event) => @event switch
{
    ISessionScopedEvent scoped => scoped.SessionId,
    UnknownEvent unknown when unknown.Payload.TryGetProperty("data", out var data)
        && data.ValueKind is JsonValueKind.Object
        && data.TryGetProperty("sessionID", out var id)
        && id.ValueKind is JsonValueKind.String => id.GetString(),
    _ => null,
};
```
Open the bus **before**
you prompt, because earlier business events are not replayed; the first `server.connected`
marks this subscription's admission to the client's shared feed, not liveness:

```csharp
var session = client.Sessions.GetSessionClient(sessionId);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
await using var events = client.Events.SubscribeAsync(cancellationToken: deadline.Token).GetAsyncEnumerator();

// Admission comes first: selected fan-out offers now reach this bounded, volatile subscription.
await events.MoveNextAsync();

await session.PromptAsync(new SessionPromptRequest { Text = "Summarize this repository." }, cancellationToken: deadline.Token);

while (await events.MoveNextAsync())
{
    if (EndsTurn(events.Current, sessionId))
    {
        break;
    }
}
```

`SessionIdle` and `SessionStatusUpdated` are declared by the pinned document but not published by
the server it pins: upstream marks `session.idle` deprecated, and its session runtime reports turns
through the three execution events only. A loop that waits for either of them never ends.

A turn's end, and `client.Experimental.WaitForSessionAsync`, cover one session only, not the
background jobs its prompt started, such as a subagent's. `client.Experimental.ListJobsAsync`
lists those, filtered by `SessionId` and, with `Descendants`, their children's too. A listed job
is not necessarily still running: read its `Status`, and `Time.Completed` once it has ended. At
opencode v2.4.3, a background subagent rejected without a `Message` stays listed as `cancelled`
until the server restarts, and its parent is never told
(open upstream as [anomalyco/opencode#54180](https://github.com/anomalyco/opencode/issues/54180); the
subagent case was reported as [#64032](https://github.com/anomalyco/opencode/issues/64032)), so a wait for
every listed job to disappear never ends.

### ✍️ Streaming an answer as it arrives

The answer's text arrives on the same bus, in pieces. This recipe does what upstream's own client
does:

```csharp
var session = client.Sessions.GetSessionClient(sessionId);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
await using var events = client.Events.SubscribeAsync(cancellationToken: deadline.Token).GetAsyncEnumerator();

// 1. This subscription is admitted after server.connected, which may be a cached marker.
if (!await events.MoveNextAsync() || events.Current.Type is not "server.connected")
{
    throw new InvalidOperationException("The event stream did not start with a server.connected frame.");
}

// 2. Prompt with an id of your own, so you can recognize this prompt's delivery.
var promptId = $"msg_{Guid.NewGuid():N}";
await session.PromptAsync(new SessionPromptRequest { Id = promptId, Text = "Summarize this repository." }, cancellationToken: deadline.Token);

// 3. Follow the session from the moment the prompt is delivered until its turn ends.
var delivered = false;
var texts = new Dictionary<(string AssistantMessageId, long Ordinal), string>();
var turnEnded = false;
while (!turnEnded && await events.MoveNextAsync())
{
    // Keep only this session's events; each of them names its session.
    if (SessionOf(events.Current) != sessionId)
    {
        continue;
    }

    switch (events.Current)
    {
        case SessionInboxDelivered { Data.InboxId: var inboxId } when inboxId == promptId:
            delivered = true;
            break;
        case SessionTextDelta { Data: var delta } when delivered:
            var content = (delta.AssistantMessageId, delta.Ordinal);
            texts[content] = texts.TryGetValue(content, out var sofar) ? sofar + delta.Delta : delta.Delta;
            Console.Write(delta.Delta);
            break;
        case SessionTextEnded { Data: var ended } when delivered:
            texts[(ended.AssistantMessageId, ended.Ordinal)] = ended.Text;
            break;
        case var turnEnd when delivered && EndsTurn(turnEnd, sessionId):
            turnEnded = true;
            break;
    }
}
```

- **Subscribe first and wait for `server.connected`.** It marks admission in the shared feed's
  fan-out order. Every later selected offer is ordered after it, until the subscription ends;
  prior business history is not replayed. An already-read event published through the feed after
  admission is included. The marker may be cached and share its Id with neighbours, so it is not
  a liveness probe. A physical connection must still start with a validated marker.
- **Filter by session once.** Every typed event that belongs to a session implements
  `ISessionScopedEvent`, and `SessionOf` also reads the session of an `UnknownEvent` from its
  payload, so one check keeps this session's events, drifted ones included, and the `switch` below it
  needs no session test of its own.
- **Your own `Id` is how you find your prompt.** Upstream's CLI passes one too. The server requires
  only that it start with `msg_`; make it unique, as the `Guid` above does. When the session takes
  your prompt from its inbox, `SessionInboxDelivered` arrives with your id as its `InboxId`. Text the
  session streams before that moment belongs to an earlier turn.
- **`SessionTextDelta` carries the text; `SessionTextEnded` carries the final value.** Append each
  delta's `Delta` to its assistant content, and when that content ends, replace what you have with
  `Text`. Content is identified by its `AssistantMessageId` and `Ordinal`, because one answer can hold
  several text fragments. Deltas are live only and are never stored, whereas `SessionTextEnded` is
  durable and is what the session's messages keep.
- **Reasoning is separate.** `SessionReasoningDelta` and `SessionReasoningEnded` have the same shape
  for the model's reasoning; keep them out of the answer.
- **The turn ends with one of the three execution events.** They report the session going idle, not
  one prompt being answered: when several prompts are queued, one turn can work through all of
  them, so the event you stop on covers your prompt and anything delivered with it.

Messages already settled are on the session too: `EnumerateMessagesAsync` returns them, with each
text content in its final form.

`EventSubscribeRequest.Types` is copied and validated at the call and filters locally by exact,
ordinal type spelling. RPC names have no wildcard; typed and drifted `server.connected` markers
always pass. Null or an empty list receives every event. Physical attempts send no Types query:

```csharp
await foreach (var @event in client.Events.SubscribeAsync(
    new EventSubscribeRequest { Types = [EventType.SessionTextDelta] }, cancellationToken: window.Token))
{
    Console.WriteLine(@event.Type);
}
```

**This stream is live and volatile.** It has no cursor, business replay or resume channel:

- Events published while you were disconnected are **gone**. There is no backfill to ask for.
- The SDK admits 4,096 queued selected events per subscription; the next refused selected offer
  ends only that subscriber with `OpenCodeEventSubscriberOverflowException` and discards its backlog.
  Direct delivery to a pending move takes no queue slot. The bound counts events, not bytes;
  subscriber count and payload sizes are unbounded.
- The whole bus is decoded once per client and event/metadata objects are shared references.
  Treat those graphs as read-only. Malformed unselected traffic can reconnect every subscriber;
  the existing payload-skew tolerance remains.

### 🔁 A live bus that reconnects

The SDK owns one lazy background source per client while an event subscription remains admitted:

- A connection that drops, fails, or goes 45 seconds without a byte is replaced one second later.
  The server's keepalive every 15 seconds keeps a quiet bus open. Reading and idle detection continue
  while your code holds an event. `OpenCodeClientOptions.EventStreamIdleTimeout` sets another
  window than 45 seconds; keep it above the 15-second keepalive, or a quiet, healthy bus is cut
  and reconnected each time.
- Each connection has 2 seconds to answer and deliver a `server.connected` frame, or it counts as
  failed. A reachable server that is consistently slower than that keeps failing and retrying.
- **Every physical connection starts with `server.connected`**, usually typed as `EventServerConnected`.
  Match on `Type`: a drifted marker can arrive as `UnknownEvent`. A second one means you were
  disconnected and the events in between are gone: refresh the state you care about with ordinary
  calls and carry on reading.
- **Retries never give up.** A wrong address, refused password, failure frame or exhausted window is
  reported as a classified exception on connection state while the source keeps retrying, one second
  apart without backoff. Cancellation, enumerator/client disposal, subscriber overflow or an escaping
  source fault ends a subscription. An escaping fault preserves its queued prefix before throwing
  the same exception; ordinary reconnects keep the subscription alive.
- Enumerator disposal with a pending move is supported. An already settled move keeps its result;
  an unsettled move ends false unless its token is cancelled. Disposal releases unread references,
  and later pulls return false even after a stored overflow/fault/root ending, unless cancelled.

```csharp
var connectedBefore = false;
await foreach (var @event in client.Events.SubscribeAsync(cancellationToken: cancellationToken))
{
    if (@event.Type is "server.connected" && connectedBefore)
    {
        // Reconnected: whatever happened in between is not on this stream.
        await RefreshStateAsync(cancellationToken);
    }

    connectedBefore |= @event.Type is "server.connected";
    // ...
}
```

The source reads ahead independently of your loop. Keep event handling short enough to stay within
your subscription's bound. An extra application queue is another buffer and another possible gap,
not something needed to keep the SDK's connection reader alive; own and observe any worker you add.

`GetConnectionState()` is an immediate source snapshot, and `WatchConnectionAsync` starts with that
snapshot then coalesces to the latest unread state. Neither opens a source or keeps it alive. A watch
alongside an existing event consumer can display connection health:

```csharp
await foreach (var state in client.Events.WatchConnectionAsync(cancellationToken))
{
    Console.WriteLine($"{state.Status}, attempt={state.Attempt}, error={state.Error?.Message}");
}
```

Idle means no source; Connecting is its first opening; Connected follows a validated first marker;
Reconnecting carries the classified failure and retry counter. Connected publishes attempt 0, but
the loop counter resets only after a connection lived at least one second, then its next drop
publishes 1. Error stays through the next opening and clears on Connected or Idle.

Own a deadline token for a workflow that must not wait forever. Watch or sample state **while still
subscribed** to explain a wait or choose an application-specific fail-fast policy. Keep a failure
you need before cancellation: last leave returns state to Idle and clears it. Watches are not
transition logs, so never require observing one particular transient error. Connected is also not
a subscription-position or liveness barrier; the event markers still delimit resynchronization.

### 🛟 Recovering after subscriber overflow

1. Catch `OpenCodeEventSubscriberOverflowException`; that subscription and its backlog are gone.
2. Resubscribe and await its admission marker **before** refreshing.
3. Refresh authoritative state while the new subscription buffers its tail.
4. Apply the tail idempotently: use entity versions/times, full-value replacement or keyed updates,
   not duplicate counters or append-only replay of delta text.
5. If that replacement overflows, start again at admission. A later marker also requires refresh.

For example, active-session membership is refreshed once at admission. Turn-state events then
update the set by key without an HTTP request for each event or text delta:

```csharp
var running = new HashSet<string>(StringComparer.Ordinal);
using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
budget.CancelAfter(TimeSpan.FromMinutes(5));

async Task RefreshStateAsync(CancellationToken token)
{
    var snapshot = await client.Sessions.GetActiveAsync(cancellationToken: token);
    running.Clear();
    running.UnionWith(snapshot.Active.Keys);
}

void ApplyTail(IEvent item)
{
    switch (item)
    {
        case SessionExecutionStarted started:
            running.Add(started.Data.SessionId);
            break;
        case SessionExecutionSucceeded or SessionExecutionFailed or SessionExecutionInterrupted:
            running.Remove(((ISessionScopedEvent)item).SessionId);
            break;
    }
}

while (!budget.IsCancellationRequested)
{
    try
    {
        await using var subscription = client.Events.SubscribeAsync(cancellationToken: budget.Token).GetAsyncEnumerator();
        if (!await subscription.MoveNextAsync() || subscription.Current.Type is not "server.connected")
            throw new InvalidOperationException("The subscription was not admitted.");
        await RefreshStateAsync(budget.Token);
        while (await subscription.MoveNextAsync())
        {
            if (subscription.Current.Type is "server.connected") await RefreshStateAsync(budget.Token);
            else ApplyTail(subscription.Current);
        }
        break;
    }
    catch (OpenCodeEventSubscriberOverflowException overflow)
    {
        Console.WriteLine($"Resubscribing after {overflow.Capacity}-event subscriber overflow.");
    }
}
```

The recipe assumes ordinary reads reflect a change no later than its event is published. It does
not create an atomic cross-operation snapshot or promise exactly-once merging. Final text values
can replace text; live deltas are not a durable, idempotent history. A delta buffered across a
refresh can repeat displayed text until SessionTextEnded replaces it, because the snapshot carries no delta cursor.

The durable session event stream below has a cursor, but it delivers events only from a server
started with event persistence — and the CLI you install does not start one that way; the note on
guarantees below has the whole story.

See it running: [Worker](../../playground/worker/README.md) logs this bus as a hosted service, and
[HQ](../../playground/hq/README.md) builds its live session board on it.

## 📜 A single session's log

`ExperimentalClient.ReadSessionLogAsync(string, ExperimentalSessionLogRequest?, OpenCodeRequestOptions?, CancellationToken)`
yields `ISessionLogItem` for one session, named by its id. Upstream serves it as an experimental
route, so it needs an [opt-in](experimental.md#opencode001) (`OPENCODE001`).

```csharp
using System.Text.Json;

await foreach (var item in client.Experimental.ReadSessionLogAsync(
    sessionId,
    new ExperimentalSessionLogRequest { Follow = true },
    cancellationToken: cancellationToken))
{
    if (item.Type is "log.synced")
    {
        if (item is EventLogSynced marker)
        {
            Console.WriteLine($"replay caught up at seq={marker.Seq}");
        }
        else if (item is UnknownSessionLogItem unknown
            && unknown.Payload.TryGetProperty("seq", out var seq)
            && seq.ValueKind is JsonValueKind.Number
            && seq.TryGetInt64(out var watermark))
        {
            Console.WriteLine($"replay caught up at seq={watermark}");
        }
        else
        {
            Console.WriteLine("replay caught up; watermark unavailable");
        }
    }
    else if (item is ISessionEventDurable durable)
    {
        Console.WriteLine($"{durable.Type} seq={durable.Durable?.Seq}");
    }
}
```

The log is exactly *durable events plus one marker*, with unknown carriers for unreadable items. Every
durable event implements `ISessionEventDurable`, which carries their common members:
`Id`, `Created`, `Metadata`, `Location`, and the `Durable` envelope with
`AggregateId`, `Seq`, and `Version`. The marker is not one of them: `log.synced` is a transition
boundary rather than something committed against the aggregate, so it sits beside the durable union
under `ISessionLogItem`. It normally arrives as `EventLogSynced`, with its watermark on `Seq`.
A drifted marker can arrive as `UnknownSessionLogItem`: detect it by `item.Type is "log.synced"`
and look for the wire `seq` in `Payload`. Handle an absent or unusable value; the unknown carrier
does not promise a readable watermark. Keep the last `Durable.Seq` you read as the `After` cursor.

The durable members are nullable on the interface because unknown carriers preserve the raw payload
and materialize no typed member. An unrecognized `type` arrives as `UnknownSessionLogItem` or
`UnknownSessionEventDurable`; a known log item that cannot be read can also arrive as
`UnknownSessionLogItem`, under the tolerance below. A concrete event's own `Durable` property is still non-nullable —
`SessionCreated.Durable` is a `SessionCreatedDurable` — so only the interface route needs the
`?.`.

`ExperimentalSessionLogRequest` has two members and both matter:

| Member | Type | Meaning |
|---|---|---|
| `Follow` | `bool?` | `true` keeps the stream open and keeps delivering; otherwise the stream ends when the existing log has been sent. |
| `After` | `long?` | Continue after an aggregate sequence you have already processed — the explicit continuation channel the global bus does not have. |

The cursor is an exclusive aggregate sequence. Record the `Durable.Seq` of the last durable event
you processed — through the union interface, so the recipe works for every durable event rather
than one leaf type — and pass it back as it is:

```csharp
static ExperimentalSessionLogRequest? FollowAfter(ISessionEventDurable lastProcessed) =>
    lastProcessed.Durable is { } envelope
        ? new ExperimentalSessionLogRequest
        {
            After = envelope.Seq,
            Follow = true,
        }
        : null;
```

An unknown durable event has no envelope to read, so there is no sequence to resume from; keep the
last one you did read.

With `Follow = false`, a server that persists the requested history replays the available durable
events and ends with one `log.synced` frame, normally typed as `EventLogSynced`. The marker reports
the captured aggregate watermark when its `Seq`, or the unknown arm's `Payload` field `seq`, is usable.
With `Follow = true`, read through any replayed events until that marker arrives; the same stream
then delivers live events committed after the attachment boundary, from a server that persists
them. The marker is a transition boundary, not a durable event to save as the next `After` value.

> **📎 A note on guarantees**: what the log delivers depends on how the server was started.
> Persistence is a server option that is off unless the process starting the server turned it on,
> and the log reads its events back from that persisted store — the live part of `Follow = True`
> included. A server without persistence answers a replay and a follow alike with the marker alone.
>
> **The distributed `opencode` CLI starts its server without event persistence and exposes no switch
> for it** — no serve flag, no environment variable, no configuration key. Observed on
> `@opencode/cli@2.0.15`, and confirmed at the pin (`v2.4.3`). So `ReadSessionLogAsync` against a CLI-started server is not an error and
> not empty: with `Follow` unset or `False` it is one `log.synced` frame and the end of the stream,
> and with `Follow = True` it is the same single marker and then nothing, however many durable
> changes the session goes through while you listen. The marker's wire `seq` (normally
> `EventLogSynced.Seq`) is the session's current aggregate sequence, which moves with every durable
> change although nothing is stored. An unknown marker keeps it in `Payload`; handle an absent or
> unusable value. That is the signature to look for — a marker, and no durable events ahead of it or
> after it. Persisted replay and follow need a host that embeds the opencode server library with
> persistence enabled; this repository's own simulation host does exactly that for its tests.
>
> For live session activity from a CLI-started server, subscribe to the
> [live event stream](#-the-live-event-stream) and filter by session id —
> `SessionRenamed.Data.SessionId`, for example. It is a different stream: the instance-wide
> `IEvent` union rather than one session's `ISessionLogItem`s, with no replay, no cursor, and no
> sync marker, and recovery after a disconnect is yours.
>
> When persistence *is* on, nothing expires or prunes the log and entries live until their session
> is deleted. Sequences are not contiguous, so treat a gap as ordinary rather than as loss. Carry a
> cursor only for the same aggregate and retained database; an embedded host with `events.persist`
> enabled and a file-backed database can resume across restarts against that store. A cursor past
> the log's tail is accepted rather than refused and suppresses live delivery until the log
> overtakes it. See the canonical
> [server-sent events rules](../architecture/client-runtime.md#server-sent-events).

## 🧩 Unknown events do not break your consumer

The SDK is generated from a **pinned** snapshot of the opencode API, while the server you are
talking to may be newer. When a frame arrives with a `type` this build has never heard of, the
stream does not fail and does not skip it — it hands you `UnknownEvent`, carrying the raw `Type`
string and the untouched JSON body as a `JsonElement`:

<!-- snippet: fragment -->
```csharp
case UnknownEvent unknown:
    Console.WriteLine($"unknown event {unknown.Type}: {unknown.Payload.GetRawText()}");
    break;
```

The durable session event stream has the same escape hatch, `UnknownSessionLogItem`, with the same
two members.
On both streams, a **known** `type` can also arrive as that unknown arm: if normal decoding throws
a `JsonException` and the existing carrier can preserve the frame, the stream delivers it and its
neighbours on the same connection or request. The carrier exposes `Type` and raw `Payload`, not the
decode reason. Both streams follow the first-party client's tolerance of payload shape drift.

This is scoped upgrade tolerance, not a promise that every server upgrade leaves an event loop
unbroken. You can log or handle a new event before regeneration; after regeneration it arrives as
its typed self only when it can be read in that shape. This is also why the members a union
interface promises are nullable: a carrier answers `null` for every one of them and hands you
`Payload` instead.

Invalid JSON, a non-object, and a missing, non-string, empty or whitespace-only `type` still fail
with the original decode failure as the cause. A null payload keeps its own failure. On the bus,
the carrier refuses `rpc.` markers, so an unreadable RPC event still fails; the durable session event
stream has no prefix rule. These failures reconnect the live stream and end the durable stream, as
before. See the
[canonical stream rules](../architecture/client-runtime.md#server-sent-events).

## ⏹️ Cancellation and lifetime

- **Streams open lazily.** Calling SubscribeAsync or ReadSessionLogAsync does not touch the
  network. The first event-subscription move admits it and starts or reuses the shared source;
  other streams open their request on the first MoveNextAsync.
- **Entry tokens are the off switch.** Cancelling either ends that enumeration and surfaces as
  `OperationCanceledException` carrying your token. Pass one token at either entry point, or the
  same token at both, for this identity guarantee; two distinct cancellable entry tokens are both
  observed without an identity guarantee. A `CancellationTokenSource` with a timeout, as in the
  first snippet, is a perfectly good session budget.
- **Cancellation affects only that event subscription**, releases its unread references and outranks
  a stored fault/overflow on the next pull, without changing an already settled move. Neighbours
  retain their source. Last leave logically detaches before worker-based physical cancellation;
  runner and cancel completion are both observed before CTS release. Root-client disposal fences
  the feed and releases transport; registered subscriptions/watchers report ObjectDisposedException.
  A subscription already ended by source fault keeps its prefix and fault unless cancelled or explicitly disposed.
  Other SSE streams retain their response-release-on-cancellation/disposal behavior, even while held.
  See the canonical [lifetime rules](../architecture/client-runtime.md#server-sent-events).
- **`WithCancellation` works** where you did not pass a token at the call — `await foreach (var x
  in stream.WithCancellation(token))`.
- **Disposing an event enumerator ends its subscription**, which `await foreach` does on `break`,
  `return` or an exception. Last leave stops the shared source. Other stream enumerators still own
  their individual connection.
- On the event bus, a connection that receives nothing for its idle window (45 seconds unless you
  set `EventStreamIdleTimeout`) is replaced, as above. It refuses a per-call `NetworkTimeout`,
  including `Timeout.InfiniteTimeSpan`; its connection and idle windows apply instead. It refuses
  per-call `Headers` too: the one shared connection carries only the client-wide ones. On the
  durable session event stream, a per-call `NetworkTimeout` overrides the client value only while opening:
  once open, a silent log stays open until you cancel,
  the server ends it, or it fails.

A deadline on the whole subscription, with a filter that tells your own deadline from any other
cancellation:

```csharp
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

await using var server = await OpenCodeServer.StartAsync();
using var client = server.CreateClient();

var info = await client.Server.GetInfoAsync();
Console.WriteLine($"opencode {info.ServerInfo.Version} (pid {info.ServerInfo.Pid})");

using var window = new CancellationTokenSource(TimeSpan.FromSeconds(30));
try
{
    await foreach (var @event in client.Events.SubscribeAsync(cancellationToken: window.Token))
    {
        Console.WriteLine($"{@event.GetType().Name} ({@event.Type})");
    }
}
catch (OperationCanceledException failure) when (failure.CancellationToken == window.Token)
{
    Console.WriteLine("the 30-second window ended");
}
```

## 💥 Stream error channels

Streaming operations take `requestOptions`, but return a stream, not a response envelope.
[`NoThrow`](errors-and-responses.md#-ask-for-the-failure-as-data-instead) is refused with
`ArgumentException` naming `requestOptions` at the call, before enumeration; an undefined
`ErrorBehavior` is also refused. The live event source accepts but ignores per-call Location and
sends only the ambient client snapshot; other streams keep the per-call override. Neither filters
the instance-wide bus or changes a session's directory. Ordinary live-attempt errors are classified
exceptions on connection state while retry continues; overflow and escaping source faults end
subscriptions. Other streams have no response envelope, so their failures throw directly:

```csharp
try
{
    await foreach (var @event in client.Experimental.ReadSessionLogAsync(sessionId, cancellationToken: cancellationToken))
    {
        Console.WriteLine(@event.Type);
    }
}
catch (OpenCodeStreamFailureException failure)
{
    Console.WriteLine($"the server ended the stream: {failure.Causes.Count} declared cause(s)");
}
catch (OpenCodeTransportException transport)
{
    Console.WriteLine($"the stream broke: {transport.Message}");
}
```

- `OpenCodeStreamFailureException` means the **server** ended the stream with a declared failure
  frame; its `Causes` collection carries the typed causes and is never null.
- `OpenCodeTransportException` — its base class — covers everything else: a broken connection, a
  body cut mid-event, an undecodable frame, a stalled read. Catching the base handles both on this
  one-shot durable stream; the live source instead retries ordinary attempt failures and reports them on state.
- `OperationCanceledException` stays itself. Your cancellation is never repackaged as a failure.

Ordering matters in that `catch` chain: `OpenCodeStreamFailureException` derives from
`OpenCodeTransportException`, so the specific one goes first.
