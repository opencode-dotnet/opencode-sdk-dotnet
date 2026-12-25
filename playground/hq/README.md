# OpenCode HQ

HQ's first screen lists sessions with live status and a **Needs you** list. Permission asks have
the choices of OpenCode's desktop app: Deny and Allow once, or, when the server lists something to save (the
request's `Save`), Deny and Allow always with Allow once in the menu beside it; question forms can be submitted or dismissed in place on both screens. HQ answers
text questions (radio options and custom text), multiselect questions (checkboxes), numbers and yes or no. A field
that depends on another answer appears with that answer. A form with a link to open directs you to opencode. A session's page shows
its conversation with rendered Markdown, streamed answer, one line for each tool call, prompt box, asks and changed files; New session picks a directory.
While a turn runs, Stop interrupts it with resumption enabled, as in upstream's app. A message that you send
during a turn waits below the conversation until the agent takes it at its next step. A failed turn keeps its
reason in the conversation. While the server waits to try again, the page says why and which attempt comes next.
There is no login, database or settings UI.

The board can rename, archive and delete a session; the session page can rename and delete it.
Fork from here opens a new session with that sent user message in its prompt box.
Compact session summarizes the conversation using the composer's chosen model.
The conversation shows a compaction as queued from the press until it starts, then while it runs, and
then its summary or the reason why it failed, also after a reload. The request goes on when you leave
the page. A prompt that you send right after the press can overtake it.
Choose agent and Choose model switch the session's selection when you send a prompt.

A session's page can open a **terminal** in the session's folder: one shell, its output as plain
text, and one line at a time. It leaves out resizing, reattaching and resuming from a cursor; the
SDK has all three ([Terminals](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/terminals.md)).
Leaving the page removes the terminal from the server, and closing the tab does so once the page's
connection times out. A terminal left by HQ being killed outright lives until the opencode server stops.

> **The terminal is a shell on the machine running opencode, for anyone who can open HQ's page.** HQ
> has no login and listens only on `127.0.0.1`, so keep it that way: run it on your own machine only.

Open **SDK calls** from the header to see the screen's calls in a bottom dock, with numbered source
lines, links to their source files and a guide. The open state is remembered across pages and reloads
when browser storage is available. It reads HQ's own source at run time, embedded at build time, so
snippets cannot drift from the code running. To add an entry, mark the code with a
`#region panel: name` block and its `#endregion`, then add a `PanelEntry` with that file and region
to the screen's list in `Features/Panel/PanelEntry.cs`.

## Run

Install the .NET SDK pinned by [global.json](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/global.json)
and put the opencode CLI on `PATH` as [Installation](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/README.md#-installation) describes.
No Docker or development certificate is needed. Aspire's dashboard and process control come from its own command
line: where `aspire` is not on your `PATH`, the first build fetches it, about 170 MB, and keeps it in `~/.aspire`.
A build of the whole solution leaves this project out and does not fetch it.

```shell
dotnet run --project "<path-to-clone>/playground/hq/OpenCode.Playground.Hq.AppHost"
```

Open HQ from the dashboard, using the login link the AppHost prints to the console. If the opencode
resource shows Failed to start, the CLI isn't on `PATH`: see [Installation](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/README.md#-installation).
The AppHost starts its own plain `opencode serve` on the machine's normal opencode data, so history
shows and that server can run real prompts. Machine history runs nowhere, so Needs you stays empty
and every status stays idle until something drives HQ's own server, such as a session page's prompt.

**Know what is live:** that server runs its own sessions. Machine history shows as stored data.
Sessions run by other processes have no live status or streaming here, and their asks do not reach
Needs you. A `--service` boot during a turn on HQ's server, such as opening OpenCode Desktop,
resumes that session, so both would drive it. HQ cannot prevent this.
On a session page, a prompt another client sends to HQ's server shows as soon as the server takes it, as in upstream's app.

A session runs in its directory: the agent loads that folder's instructions and configuration and
can read its files. What it sends goes to the model's provider.

Opening HQ or a session page doesn't load an idle session's folder: the server loads a folder, with
its plugins, when a session in it runs, and the board lists asks only for those. Changed files show
the last turn's changes in a git repository, where opencode records them, and only for a session
running when its page opened or whose turn ended there.

## Architecture

```text
Aspire AppHost -> plain opencode serve (generated password, own port)
              -> HQ (endpoint + password) -> OpenCodeClient
                                         -> SessionBoard -> Blazor first screen
```

The board opens the bus, awaits its first event, seeds the newest **500 sessions**, reads which are
running, reads asks for those sessions' directories, then follows events. An unavailable directory
is logged and skipped.
A session's title follows rename events. Its row follows `SessionDeleted`, `SessionArchived` and
`SessionUnarchived`: deletion or archiving removes the row and its asks; unarchiving reads it back.
Opening a session page re-lists that session's pending permissions and forms from the server, as
upstream's session page does. The board also re-lists a session's asks when one of its turns ends,
except on a shutdown. This goes beyond upstream's app, and it has a reason: when a turn is interrupted,
upstream's server drops a pending ask without publishing an event
([anomalyco/opencode#55678](https://github.com/anomalyco/opencode/issues/55678)), so an
event-driven list alone would keep a card that can no longer be answered.
A repeated `server.connected` refreshes the lists because disconnected events are lost. The SDK
retries ordinary attempt failures forever and reports them through connection state; the board's
owned state watch updates `Connected` and the connection error independently of event consumption.
Subscriber overflow admits a replacement before refreshing. A subscription or refresh failure
is logged and shown separately from permission/form-answer errors; a failed watch also clears `Connected`.
A stopped server stays stopped until you press Start on its resource in the dashboard.
`/health` separately probes the server under a short timeout instead of reporting a stale 200.
Each open session page holds its own subscription on the same root client's shared source,
cancelled when the page closes.
Pages don't prerender: a prerendered button shows before its handler is attached, so an early click is dropped (#775). The page appears once its connection is up.

Upstream's app at v2.4.3 builds an Archive button but hides it (`SHOW_HOME_SESSION_ARCHIVE = false`, `packages/app/src/home/sessions/view.tsx:57`) until its own client gains a session archive API (`home/sessions/controller.tsx:557-559`). The SDK has that API, so HQ shows it; when upstream's app shows it again, this note goes.

The dashboard shows HttpClient and ASP.NET Core traces and host logs, not SDK spans.
The four OpenTelemetry packages export only when the AppHost supplies OTLP.
The projects use a ProjectReference here; a consumer uses `<PackageReference Include="OpenCodeDotNet.Sdk" />`.

| I want to learn | Folder | Reference |
|---|---|---|
| Explicit connection and health | `Features/Connection/`: `OpenCodeConnection.cs` and `OpenCodeHealthCheck.cs`, with `OpenCodeClient` and `Server.GetInfoAsync` | [Connection modes](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/connection-modes.md) |
| Pagination, live status, reconnects, permissions and forms | `Features/Sessions/`: `SessionBoard.cs`, with `Events.SubscribeAsync`, `Sessions.EnumerateSessionsAsync` and `Sessions.GetActiveAsync` | [Streaming](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/streaming.md) |
| Typed not-found and other reply failures | `Features/Sessions/`: `SessionBoard.cs`, with `ReplyToPermissionAsync` | [Errors](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/errors-and-responses.md) |
| Stored conversations, streamed answers and prompts | `Features/Conversation/`: `SessionConversation.cs`, with `Events.SubscribeAsync`, `EnumerateMessagesAsync` and `PromptAsync` | [Streaming](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/streaming.md) |
| Changed files and patches | `Features/Files/`: `ChangedFiles.razor`, with `GetDiffAsync` | [Requests](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/requests.md) |
| Answering text and choice questions | `Features/Forms/`: `FormDraft.cs` and `FormCard.razor`, with SDK `ReplyToFormAsync` via `SessionBoard` | [Requests](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/requests.md) |
| A terminal in a session's folder | `Features/Terminal/`: `SessionTerminal.cs`, with `CreatePtyAsync`, `ConnectAsync` and `RemoveAsync` | [Terminals](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/terminals.md) |
| Code behind each screen | `Features/Panel/`: `SourceSnippets.cs` and `PanelEntry.cs` read HQ's embedded regions | The panel links each entry to its source file and a guide |
