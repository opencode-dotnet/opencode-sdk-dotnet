using System.Text.Json;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Playground.Hq.Features.Conversation;

/// <summary>One session's stored conversation and live turn.</summary>
internal sealed class SessionConversation(OpenCodeClient client, ILogger<SessionConversation> logger)
{
    private readonly List<ConversationLine> _lines = [];
    private readonly Dictionary<(string AssistantMessageId, long Ordinal), int> _live = [];
    private readonly HashSet<string> _outbox = [with(StringComparer.Ordinal)];
    private bool _executing;
    private string? _waitingCompaction;
    private string? _proposedCompaction;
    private int _sending;
    private string? _choicesFolder;
    private int _choicesLoad;
    private (string? Agent, ModelRef? Model) _current;

    public event EventHandler? Changed;
    public string SessionId { get; private set; } = "";
    public IReadOnlyList<ConversationLine> Lines => _lines;
    /// <summary>Gets whether the server runs a turn or a prompt is on its way; each owns its own part.</summary>
    public bool Running => _executing || _sending > 0;
    /// <summary>Gets whether Working shows: as in upstream's desktop app, it steps aside for a compaction that runs in the current turn.</summary>
    public bool ShowWorking => Running
        && _lines.FindLast(static line => line is { Author: "you", Pending: false, Waiting: false } or { Compaction.State: CompactionState.Running })
            is not { Compaction: not null };
    /// <summary>Gets whether a compaction waits for its start. The server keeps one per session; the row shows at the press, before its answer.</summary>
    public bool CompactionQueued => _waitingCompaction is not null;
    /// <summary>Gets why the last attempt failed and the number of the next one, while the server waits to try again.</summary>
    public (string Reason, long Attempt)? Retry { get; private set; }
    public bool Ready { get; private set; }
    public int EndedTurns { get; private set; }
    public string? LastError { get; private set; }
    public IReadOnlyList<AgentInfo> Agents { get; private set; } = [];
    public IReadOnlyDictionary<ModelRef, string> Models { get; private set; } = new Dictionary<ModelRef, string>();
    /// <summary>Gets or sets the agent for the next prompt: the user's pick, else the session's or the default as last read.</summary>
    public string? Agent { get => field ?? _current.Agent; set; }
    /// <summary>Gets or sets the model for the next prompt. As in upstream's app, a default is never kept as if the user had picked it.</summary>
    public ModelRef? Model { get => field ?? _current.Model; set; }

    public async Task LoadChoicesAsync(CancellationToken cancellationToken)
    {
        var load = ++_choicesLoad;
        LastError = null;
        try
        {
            #region panel: choices
            var current = await client.Sessions.GetSessionClient(SessionId).GetAsync(cancellationToken: cancellationToken);
            _choicesFolder = current.Session.Location.Directory;
            var location = new LocationSelector { Directory = current.Session.Location.Directory };
            var agents = await client.Agents.ListAgentsAsync(new AgentListRequest { Location = location }, cancellationToken: cancellationToken);
            var providers = await client.Providers.ListProvidersAsync(new ProviderListRequest { Location = location }, cancellationToken: cancellationToken);
            var models = await client.LanguageModels.ListModelsAsync(new ModelListRequest { Location = location }, cancellationToken: cancellationToken);
            var names = providers.Providers.ToDictionary(static provider => provider.Id, static provider => provider.Name, StringComparer.Ordinal);
            var model = current.Session.Model;
            if (model is null)
            {
                var chosen = await client.LanguageModels.GetDefaultAsync(new ModelDefaultRequest { Location = location }, cancellationToken: cancellationToken);
                model = chosen.Default is { } found ? new ModelRef { Id = found.Id, ProviderId = found.ProviderId } : null;
            }
            #endregion
            if (load != _choicesLoad)
            {
                // As in upstream's client, a read that a newer one replaced does not commit.
                return;
            }

            Agents = [.. agents.Agents.Where(static agent => agent.Mode != AgentInfoMode.Subagent && !agent.Hidden)];
            Models = models.Models.Where(listed => listed.Status != ModelInfoStatus.Deprecated && names.ContainsKey(listed.ProviderId))
                .ToDictionary(static listed => new ModelRef { Id = listed.Id, ProviderId = listed.ProviderId }, listed => $"{listed.Name} ({names[listed.ProviderId]})");
            _current = (current.Session.Agent ?? (Agents.Count > 0 ? Agents[0].Id : null), model);
        }
        catch (OpenCodeException exception)
        {
            logger.LogWarning(exception, "Could not load choices for session {SessionId}.", SessionId);
            if (load != _choicesLoad)
            {
                return;
            }

            LastError = "Request failed";
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Asks for a compaction. As in upstream's client, the request outlives the page, so it takes no token.</summary>
    public async Task CompactAsync(ModelRef? model)
    {
        var (sessionId, id) = (SessionId, $"msg_{Guid.NewGuid():N}");
        LastError = null;
        _proposedCompaction = id;
        _waitingCompaction ??= id;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            #region panel: compact
            var session = client.Sessions.GetSessionClient(sessionId);
            await SwitchAsync(null, model, CancellationToken.None);
            var response = await session.CompactAsync(new SessionCompactRequest { Id = id });
            #endregion
            if (_waitingCompaction == id)
            {
                // The server answers with the compaction that already waits, if there is one.
                WaitFor(response.Compact.Id);
            }
        }
        catch (OpenCodeException exception)
        {
            logger.LogWarning(exception, "Could not compact session {SessionId}.", sessionId);
            if (_proposedCompaction == id)
            {
                _ = StopWaiting(id);
            }

            if (SessionId == sessionId)
            {
                LastError = exception.Message;
            }
        }

        if (_proposedCompaction == id)
        {
            _proposedCompaction = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Shows a compaction as waiting, unless the conversation already holds it.</summary>
    private void WaitFor(string? id) => _waitingCompaction = _lines.Exists(line => line.Compaction is { } marker && marker.Id == id) ? null : id;

    private bool StopWaiting(string id)
    {
        if (_waitingCompaction != id)
        {
            return false;
        }

        _waitingCompaction = null;
        return true;
    }

    private async Task SwitchAsync(string? agent, ModelRef? model, CancellationToken cancellationToken)
    {
        #region panel: switch
        var session = client.Sessions.GetSessionClient(SessionId);
        var current = await session.GetAsync(cancellationToken: cancellationToken);
        if (agent is not null && agent != current.Session.Agent)
        {
            _ = await session.SwitchAgentAsync(new SessionSwitchAgentRequest { Agent = agent }, cancellationToken: cancellationToken);
        }

        if (model is not null && model != current.Session.Model)
        {
            _ = await session.SwitchModelAsync(new SessionSwitchModelRequest { Model = model }, cancellationToken: cancellationToken);
        }
        #endregion
    }

    public async Task<SessionInfo?> ForkAsync(string messageId, CancellationToken cancellationToken)
    {
        LastError = null;
        try
        {
            #region panel: fork
            var response = await client.Sessions.GetSessionClient(SessionId).ForkAsync(
                new SessionForkRequest { Before = messageId }, cancellationToken: cancellationToken);
            #endregion
            return response.Fork;
        }
        catch (OpenCodeException exception)
        {
            logger.LogWarning(exception, "Could not fork session {SessionId}.", SessionId);
            LastError = "Request failed";
            Changed?.Invoke(this, EventArgs.Empty);
            return null;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        #region panel: stop
        try
        {
            _ = await client.Sessions.GetSessionClient(SessionId).InterruptAsync(
                new SessionInterruptRequest { Resume = true }, cancellationToken: cancellationToken);
        }
        catch (OpenCodeException exception)
        {
            logger.LogWarning(exception, "Could not stop session {SessionId}.", SessionId);
        }
        #endregion
    }

    /// <summary>Subscribes before loading history, then follows the session until cancelled.</summary>
    public async Task FollowAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (SessionId != sessionId)
        {
            _lines.Clear();
            _live.Clear();
            _outbox.Clear();
            _executing = false;
            (_waitingCompaction, _proposedCompaction, Retry) = (null, null, null);
            EndedTurns = 0;
            LastError = null;
            Ready = false;
            _choicesFolder = null;
            (Agent, Model) = (null, null);
        }
        SessionId = sessionId;
        while (true)
        {
            try
            {
                #region panel: follow
                await foreach (var item in client.Events.SubscribeAsync(cancellationToken: cancellationToken))
                {
                    if (item.Type == "server.connected")
                    {
                        // The snapshot carries no delta cursor. A buffered delta can repeat text after refresh until the part's end replaces it.
                        await LoadAsync(cancellationToken);
                    }
                    else if (CatalogLocation(item) is (true, var location))
                    {
                        // As upstream's app does, the choices are read again when the server announces its catalog: it
                        // lists a folder's agents empty until it has loaded that folder, then sends these events. An event
                        // without a location (a plugin's late registration) can concern any folder, so it reloads loaded choices.
                        var concerned = location is null || string.Equals(location.Directory, _choicesFolder, StringComparison.Ordinal);
                        if (_choicesFolder is not null && concerned)
                        {
                            await LoadChoicesAsync(cancellationToken);
                        }

                        continue;
                    }
                    else if (item is not ISessionScopedEvent scoped || scoped.SessionId != sessionId || !Apply(item))
                    {
                        continue;
                    }

                    Changed?.Invoke(this, EventArgs.Empty);
                }
                #endregion
                return;
            }
            catch (OpenCodeEventSubscriberOverflowException exception)
            {
                logger.LogWarning(exception, "The conversation fell behind; admitting a new subscription before reloading session {SessionId}.", sessionId);
                Ready = false;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Shows the prompt at once, then sends it with an id of HQ's own; false when the prompt was not sent.</summary>
    public async Task<bool> SendAsync(string text, CancellationToken cancellationToken, string? agent = null, ModelRef? model = null)
    {
        LastError = null;
        #region panel: prompt
        // Like upstream's composer, Send counts as running; a send that sets this takes it back if the server didn't take the prompt.
        var optimisticBusy = !_executing;
        if (optimisticBusy)
        {
            _executing = true;
        }
        // The server takes a first prompt only after loading the session's location, which can take seconds, so the
        // line shows at once under the id HQ mints; the call, the echo or a stored copy confirms it.
        var promptId = $"msg_{Guid.NewGuid():N}";
        _lines.Add(new ConversationLine("you", text, promptId, Pending: true, Waiting: !optimisticBusy));
        _ = _outbox.Add(promptId);
        _sending++;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            if (agent is not null || model is not null)
            {
                await SwitchAsync(agent, model, cancellationToken);
            }

            _ = await client.Sessions.GetSessionClient(SessionId).PromptAsync(
                new SessionPromptRequest { Id = promptId, Text = text }, cancellationToken: cancellationToken);
        }
        catch (OpenCodeException exception)
        {
            logger.LogWarning(exception, "Could not send a prompt to session {SessionId}.", SessionId);
            if (_lines.Exists(line => line.PromptId == promptId && !line.Pending))
            {
                // The server's echo or its stored copy shows it took the prompt before the call failed: nothing is undone.
                return true;
            }

            LastError = $"The prompt was not sent: {exception.Message}";
            if (optimisticBusy)
            {
                _executing = false;
            }
            _ = TakeBack(promptId);
            Changed?.Invoke(this, EventArgs.Empty);
            return false;
        }
        catch (OperationCanceledException)
        {
            if (optimisticBusy && !_lines.Exists(line => line.PromptId == promptId && !line.Pending))
            {
                _executing = false;
            }

            throw;
        }
        finally
        {
            _sending--;
        }
        #endregion

        _ = Confirm(promptId);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private static (bool IsCatalog, LocationRef? Location) CatalogLocation(IEvent item) => item switch
    {
        AgentUpdated agent => (true, agent.Location),
        ModelUpdated model => (true, model.Location),
        ProviderUpdated provider => (true, provider.Location),
        _ => (false, null),
    };

    private bool Apply(IEvent item)
    {
        switch (item)
        {
            case SessionInboxCancelled cancelled:
                return StopWaiting(cancelled.Data.InboxId) || TakeBack(cancelled.Data.InboxId);
            case SessionInboxDelivered delivered:
                return StopWaiting(delivered.Data.InboxId) || Deliver(delivered.Data.InboxId);
            case SessionInboxEnqueued { Data: { Item: SessionInboxItemCompaction, InboxId: var waiting } }:
                (_waitingCompaction, _proposedCompaction) = (waiting, null);
                return true;
            case SessionInboxEnqueued enqueued:
                if (Confirm(enqueued.Data.InboxId))
                {
                    return true;
                }

                if (enqueued.Data.Item is not SessionInboxItemUser user)
                {
                    return false;
                }

                _lines.Add(new ConversationLine("you", user.Payload.Text, enqueued.Data.InboxId, Waiting: _executing));
                _ = _outbox.Add(enqueued.Data.InboxId);
                return true;
            case SessionTextDelta { Data: var delta }:
                Append(delta.AssistantMessageId, delta.Ordinal, delta.Delta, replace: false);
                return true;
            case SessionTextEnded { Data: var ended }:
                Append(ended.AssistantMessageId, ended.Ordinal, ended.Text, replace: true);
                return true;
            case SessionCompactionStarted started:
                return ApplyCompaction(new CompactionMarker(
                    started.Data.InputId ?? FromEvent(started.Id), CompactionState.Running));
            case SessionCompactionEnded completed:
                return ApplyCompaction(new CompactionMarker(FromEvent(completed.Id), CompactionState.Completed, completed.Data.Tokens)
                { Native = HasNativeMessages(completed.Data.Native) }, completed.Data.Text);
            case SessionCompactionFailed failure:
                return ApplyCompaction(new CompactionMarker(failure.Data.InputId ?? FromEvent(failure.Id),
                    CompactionState.Failed, failure.Data.Tokens, failure.Data.Error));
            case SessionExecutionStarted:
                _executing = true;
                return true;
            case SessionExecutionSucceeded or SessionExecutionFailed or SessionExecutionInterrupted:
                _executing = false;
                Retry = null;
                EndedTurns++;
                if (item is SessionExecutionFailed failed)
                {
                    AddTurnFailure(_lines, FromEvent(failed.Id), failed.Data.Error);
                }

                return true;
            case SessionStepStarted:
                Retry = null;
                return true;
            case SessionStepFailed { Data: var step }:
                AddFailure(_lines, step.AssistantMessageId, step.Error);
                return true;
            case SessionRetryScheduled { Data: var retry }:
                Retry = (retry.Error.Message, retry.Attempt);
                return true;
            default:
                return ApplyTool(item);
        }
    }

    /// <summary>Adds the row of a failure. As in upstream's desktop app, an interruption is none.</summary>
    private static void AddFailure(List<ConversationLine> lines, string id, SessionStructuredError? error)
    {
        if (error is not null && !error.Type.Contains("abort", StringComparison.OrdinalIgnoreCase)
            && !error.Type.Contains("interrupt", StringComparison.OrdinalIgnoreCase) && !lines.Exists(line => line.FailureId == id))
        {
            lines.Add(new ConversationLine("failure", error.Message, FailureId: id));
        }
    }

    /// <summary>Adds the row of a failed turn, unless its last step already said why.</summary>
    private static void AddTurnFailure(List<ConversationLine> lines, string id, SessionStructuredError? error)
    {
        if (lines.FindLast(static line => line.Compaction is null) is not { FailureId: not null })
        {
            AddFailure(lines, id, error);
        }
    }

    private bool ApplyTool(IEvent item)
    {
        switch (item)
        {
            case SessionToolInputStarted { Data: var tool } when !_lines.Exists(line => line.Tool is { } known && known.Id == tool.Id && known.AssistantMessageId == tool.AssistantMessageId):
                _lines.Add(new ConversationLine("tool", "", Tool: new ToolCall(tool.AssistantMessageId, tool.Id, tool.Name)));
                return true;
            case SessionToolCalled { Data: var called }:
                return UpdateTool(called.AssistantMessageId, called.Id, call => call.WithInput(called.Input));
            case SessionToolProgress { Data: var progress }:
                return UpdateTool(progress.AssistantMessageId, progress.Id, call => call.WithMetadata(progress.Metadata));
            case SessionToolSuccess { Data: var done }:
                return UpdateTool(done.AssistantMessageId, done.Id, call => call.Complete(done.Metadata, done.Content));
            case SessionToolFailed { Data: var broken }:
                return UpdateTool(broken.AssistantMessageId, broken.Id, call => call.WithMetadata(broken.Metadata) with { Status = "error", Error = broken.Error.Message });
            default:
                return false;
        }
    }

    private bool UpdateTool(string assistantMessageId, string id, Func<ToolCall, ToolCall> change)
    {
        var index = _lines.FindLastIndex(line => line.Tool is { } call && call.Id == id && call.AssistantMessageId == assistantMessageId);
        if (index >= 0)
        {
            _lines[index] = _lines[index] with { Tool = change(_lines[index].Tool!) };
        }

        return index >= 0;
    }

    /// <summary>Puts a message at the end when the agent takes it, as upstream's client does. One that the history holds stays in its place.</summary>
    private bool Deliver(string promptId)
    {
        if (!_outbox.Contains(promptId) || _lines.Find(line => line.PromptId == promptId) is not { } taken)
        {
            return false;
        }

        _ = TakeBack(promptId);
        _lines.Add(taken with { Pending = false, Waiting = false });
        return true;
    }

    private bool TakeBack(string promptId)
    {
        _ = _outbox.Remove(promptId);
        var index = _lines.FindIndex(line => line.PromptId == promptId);
        if (index >= 0)
        {
            // Later live lines move up by one, as upstream reindexes after it takes a row back.
            _lines.RemoveAt(index);
            foreach (var (key, at) in _live.Where(entry => entry.Value > index).ToList())
            {
                _live[key] = at - 1;
            }
        }

        return index >= 0;
    }

    private bool ApplyCompaction(CompactionMarker marker, string text = "")
    {
        var waited = StopWaiting(marker.Id);
        // A failure can carry an input ID; an end cannot. Upstream settles or matches only the last compaction.
        var index = marker.State == CompactionState.Running
            ? -1 : _lines.FindLastIndex(static line => line.Compaction is not null);
        if (index >= 0 && _lines[index].Compaction is { State: CompactionState.Running } running)
        {
            _lines[index] = (marker with { Id = running.Id }).ToLine(text);
            return true;
        }

        if ((index >= 0 && _lines[index] is { Compaction: { } settled } last && last.Text == text && marker.HasSameOutcome(settled))
            || _lines.Exists(line => line.Compaction?.Id == marker.Id))
        {
            return waited;
        }

        _lines.Add(marker.ToLine(text));
        return true;
    }

    private static string FromEvent(string id) => id.StartsWith("evt_", StringComparison.Ordinal) ? $"msg_{id[4..]}" : id;

    private static bool HasNativeMessages(IReadOnlyDictionary<string, JsonElement>? native) =>
        native?.TryGetValue("messages", out var messages) == true && messages.ValueKind != JsonValueKind.Null;

    /// <summary>Marks the line of a prompt HQ sent as taken by the server; the line is found by its id.</summary>
    private bool Confirm(string promptId)
    {
        var index = _lines.FindIndex(line => line.PromptId == promptId);
        if (index < 0)
        {
            return false;
        }

        _lines[index] = _lines[index] with { Pending = false };
        return true;
    }

    private void Append(string assistantMessageId, long ordinal, string text, bool replace)
    {
        if (!_live.TryGetValue((assistantMessageId, ordinal), out var index))
        {
            _live[(assistantMessageId, ordinal)] = _lines.Count;
            _lines.Add(new ConversationLine("assistant", text));
            return;
        }

        _lines[index] = _lines[index] with { Text = replace ? text : _lines[index].Text + text };
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Ready = false;
        var stored = new List<ConversationLine>();
        var live = new Dictionary<(string AssistantMessageId, long Ordinal), int>();
        SessionMessageAssistantRetry? retry = null;
        // Read before the history: a message that the agent takes in between is then in both, and not in neither.
        var inbox = await client.Sessions.GetSessionClient(SessionId).ListInboxAsync(cancellationToken: cancellationToken);
        await foreach (var message in client.Sessions.GetSessionClient(SessionId).EnumerateMessagesAsync(
            new SessionMessageListRequest { Order = ListOrder.Ascending }, cancellationToken: cancellationToken))
        {
            switch (message)
            {
                case SessionMessageUser user:
                    stored.Add(new ConversationLine("you", user.Text, user.Id));
                    if (_outbox.Remove(user.Id))
                    {
                        // Stored means taken, even if the call that sent it fails before this reload ends.
                        _ = Confirm(user.Id);
                    }

                    break;
                case SessionMessageAssistant assistant:
                    long ordinal = 0;
                    foreach (var content in assistant.Content)
                    {
                        if (content is SessionMessageAssistantText text)
                        {
                            live[(assistant.Id, ordinal++)] = stored.Count;
                            stored.Add(new ConversationLine("assistant", text.Text));
                        }
                        else if (content is SessionMessageAssistantTool tool)
                        {
                            stored.Add(new ConversationLine("tool", "", Tool: ToolCall.FromStored(assistant.Id, tool)));
                        }
                    }

                    AddFailure(stored, assistant.Id, assistant.Error);
                    retry = assistant.Retry;
                    break;
                case SessionMessageIdle idle:
                    AddTurnFailure(stored, idle.Id, idle.Error);
                    break;
                case ISessionMessageCompaction compaction when FromStoredCompaction(compaction) is { } line:
                    stored.Add(line);
                    break;
            }
        }

        var active = await client.Sessions.GetActiveAsync(cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        // Merged only after every await, because a send can finish meanwhile: a prompt HQ sent keeps its line, in its
        // current state, until the stored history holds it.
        var sent = _lines.FindAll(line => line.PromptId is { } id && _outbox.Contains(id));
        _lines.Clear();
        _lines.AddRange(stored);
        _lines.AddRange(sent);
        foreach (var item in inbox.Inbox.OfType<SessionInboxUser>().Where(item => !_lines.Exists(line => line.PromptId == item.Id)))
        {
            _lines.Add(new ConversationLine("you", item.Payload.Text, item.Id, Waiting: true));
            _ = _outbox.Add(item.Id);
        }

        _live.Clear();
        foreach (var (key, index) in live)
        {
            _live[key] = index;
        }

        // A proposal without an answer stays, because the list can be older than it.
        var listed = inbox.Inbox.OfType<SessionInboxCompaction>().FirstOrDefault()?.Id;
        WaitFor(listed ?? (_waitingCompaction == _proposedCompaction ? _waitingCompaction : null));
        _proposedCompaction = listed is null ? _proposedCompaction : null;
        _executing = active.Active.ContainsKey(SessionId);
        Retry = retry is null ? null : (retry.Error.Message, retry.Attempt);
        Ready = true;
    }

    private static ConversationLine? FromStoredCompaction(ISessionMessageCompaction message) => message switch
    {
        SessionMessageCompactionRunning running =>
            new CompactionMarker(running.Id, CompactionState.Running).ToLine(running.Summary),
        SessionMessageCompactionCompleted completed =>
            new CompactionMarker(completed.Id, CompactionState.Completed, completed.Tokens)
            { Native = HasNativeMessages(completed.Native) }.ToLine(completed.Summary),
        SessionMessageCompactionFailed failed =>
            new CompactionMarker(failed.Id, CompactionState.Failed, failed.Tokens, failed.Error).ToLine(),
        _ => null,
    };
}
