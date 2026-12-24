using System.Net.WebSockets;
using System.Text.Json;

namespace OpenCode.Sdk.Internal;

/// <summary>Admits overlapping responses and fences them to their original connection attempt.</summary>
internal sealed class ClientMcpDispatch(TerminalSocketCore<ClientMcpMessage> core, ClientMcpResponder responder, Action initialized)
{
    private readonly Lock _gate = new();
    private readonly List<Task> _responses = [];
    private bool _retired;

    public Task DispatchAsync(ClientMcpMessage message)
    {
        var method = ClientMcpResponder.Get(message.Root, "method");
        if (ClientMcpResponder.ReadString(method) is "notifications/initialized")
        {
            initialized();
        }

        var id = ClientMcpResponder.Get(message.Root, "id");
        if (method.ValueKind is not JsonValueKind.String || id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            if (_retired)
            {
                return Task.CompletedTask;
            }
        }

        Task? observed = null;
        lock (_gate)
        {
            observed = SendResponseAsync(message).ContinueWith(completed =>
            {
                _ = completed.Exception;
                lock (_gate)
                {
                    // The same gate publishes the observer before this asynchronous continuation can remove it.
                    _ = _responses.Remove(observed!);
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _responses.Add(observed);
        }

        return Task.CompletedTask;
    }

    public Task ObserveResponsesAsync()
    {
        lock (_gate)
        {
            Task[] snapshot = [.. _responses];
            return Task.WhenAll(snapshot);
        }
    }

    public void Retire()
    {
        lock (_gate)
        {
            _retired = true;
        }
    }

    private async Task SendResponseAsync(ClientMcpMessage message)
    {
        var payload = await responder.RespondAsync(message, core.SendPool).ConfigureAwait(false);
        Task send;
        lock (_gate)
        {
            if (_retired)
            {
                return;
            }

            // Socket lifetime owns reply I/O; disconnect never cancels application handlers. The core returns the
            // array after the send; a reply that is never sent leaves its array to the garbage collector.
            send = core.SendAsync(static reply => reply, payload, WebSocketMessageType.Text, TerminalSendActions.Rented, CancellationToken.None);
        }

        await send.ConfigureAwait(false);
    }
}
