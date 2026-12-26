using System.Net.WebSockets;
using System.Runtime.ExceptionServices;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Machines.Internal.Files;
using OpenCode.Sdk.Machines.Internal.Link;
using OpenCode.Sdk.Machines.Internal.Messages;

namespace OpenCode.Sdk.Machines.Internal.Connection;

/// <summary>
/// One connection after its handshake. One loop receives. Answers are written by the calls themselves, one whole message
/// at a time. The end comes in this order: both directions stop, the changes that had started end, the keys go.
/// </summary>
internal sealed class MachineConnection : IAsyncDisposable
{
    /// <summary>The most that the messages of unfinished calls may hold. The server cannot make the machine keep more.</summary>
    private const long MaxHeld = 2L * LinkFrame.MaxMessageSize;

    /// <summary>What a call counts at least, so that very many small ones reach the limit too.</summary>
    private const int MinHeld = 64 * 1024;

    /// <summary>How many reads run or wait to be sent at once, because each one can hold a file of its own.</summary>
    private const int MaxReads = 8;

    private readonly TerminalSocketCore<byte[]> _core;
    private readonly MachineFrameDecoder _decoder = new();
    private readonly LinkSession _session;
    private readonly LinkFrameWriter _writer;
    private readonly FileCallResponder _files;
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly SemaphoreSlim _reads = new(MaxReads, MaxReads);
    private readonly CancellationTokenSource _ended = new();
    private readonly CancellationTokenSource _closed = new();
    private readonly Lock _gate = new();
    private readonly HashSet<Task> _calls = [];
    private Task? _disposal;
    private long _held;
    private volatile bool _closing;

    /// <summary>Starts to serve. The connection owns the socket and the session.</summary>
    public MachineConnection(ITerminalWebSocket socket, LinkSession session, MachineOptions options, TimeProvider time)
    {
        _session = session;
        _writer = new LinkFrameWriter(session);
        _files = new FileCallResponder(options.Files);
        _core = new TerminalSocketCore<byte[]>(new FrameLimitedWebSocket(socket), _decoder, new MachineClosePolicy(), typeof(OpenCodeMachine), time, label: "machine");
        MachineName = session.MachineName;
        Completion = RunAsync();
    }

    public string MachineName { get; }

    public Task Completion { get; }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _closing = true;
            _disposal ??= DisposeCoreAsync();
            return new ValueTask(_disposal);
        }
    }

    private async Task DisposeCoreAsync()
    {
        try
        {
            // It runs what the application registered on the token, and that can throw.
            await _closed.CancelOnWorkerAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await _core.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                // How the connection ended is what Completion says; closing it does not fail with that.
                await Completion.ContinueWith(static _ => { }, CancellationToken.None,
                    TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false);
                _sending.Dispose();
                _reads.Dispose();
                _ended.Dispose();
                _closed.Dispose();
            }
        }
    }

    private async Task RunAsync()
    {
        ExceptionDispatchInfo? failure = null;
        try
        {
            await SendAsync(await MachineReply.HelloAsync().ConfigureAwait(false)).ConfigureAwait(false);
            await ReceiveAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = ExceptionDispatchInfo.Capture(exception);
        }

        // Who ended it is known now. A change can go on for long, and the application may close the machine meanwhile.
        var closedByApplication = _closing;
        try
        {
            await EndAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // What the application registered on a token can throw here. It does not replace the reason for the end.
            failure ??= ExceptionDispatchInfo.Capture(exception);
        }

        // The application closed the machine: what that interrupted is not a failure.
        if (!closedByApplication)
        {
            failure?.Throw();
            throw new OpenCodeTransportException("The opencode machine link ended.");
        }
    }

    /// <summary>Whatever fails on the way, the changes are waited for and the keys go.</summary>
    private async Task EndAsync()
    {
        _session.End();
        try
        {
            await _ended.CancelOnWorkerAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await _core.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                // No call fails; WhenAny keeps the last step certain even if one did.
                _ = await Task.WhenAny(Task.WhenAll(Calls())).ConfigureAwait(false);
                _session.Dispose();
            }
        }
    }

    private async Task ReceiveAsync()
    {
        var reader = new LinkFrameReader(_session);
        await foreach (var frame in _core.ReadAsync(CancellationToken.None).ConfigureAwait(false))
        {
            _decoder.Taken(frame.Length);
            if (reader.Read(new ArraySegment<byte>(frame)) is { } message)
            {
                Accept(MachineRequest.Read(message), Math.Max(MinHeld, message.Count));
            }
        }
    }

    /// <summary>Starts the answer on another thread, because the application's files may block theirs.</summary>
    private void Accept(MachineRequest request, int size)
    {
        if (request.Type is "hello-refused")
        {
            throw new OpenCodeTransportException("The opencode server does not speak protocol 3 of the machine link.");
        }

        if (Interlocked.Add(ref _held, size) > MaxHeld)
        {
            throw new OpenCodeTransportException("The opencode server asked for more at once than the machine could take.");
        }

        var call = Task.Run(() => AnswerAsync(request, size), CancellationToken.None);
        lock (_gate)
        {
            _ = _calls.RemoveWhere(static task => task.IsCompleted);
            _ = _calls.Add(call);
        }
    }

    private Task[] Calls()
    {
        lock (_gate)
        {
            return [.. _calls];
        }
    }

    /// <summary>Answers one request. It never fails: without a connection there is nobody left to tell.</summary>
    private async Task AnswerAsync(MachineRequest request, int size)
    {
        var isRead = request.Type is "fs" && !FileCallResponder.IsChange(request);
        var hasPlace = false;
        try
        {
            if (isRead)
            {
                await _reads.WaitAsync(_ended.Token).ConfigureAwait(false);
                hasPlace = true;
            }

            // The end of the connection interrupts what only reads. A change goes on until the application closes the machine.
            var answer = await RespondAsync(request, isRead ? _ended.Token : _closed.Token).ConfigureAwait(false);
            if (answer.Count > LinkFrame.MaxMessageSize)
            {
                answer = await MachineReply.FileErrorAsync(request.Request!.Value, "failed", "The answer is too large to send.").ConfigureAwait(false);
            }

            if (answer.Count > 0)
            {
                await SendAsync(answer).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // A send can fail in more ways than the socket's own: a closed one refuses the call itself.
            // Without the socket the receiving loop ends as well, so no half of the connection stays.
            _session.End();
            _ = await Task.WhenAny(_core.DisposeAsync().AsTask()).ConfigureAwait(false);
        }
        finally
        {
            // Not before the answer is sent: until then it holds the file.
            if (hasPlace)
            {
                _ = _reads.Release();
            }

            _ = Interlocked.Add(ref _held, -size);
        }
    }

    /// <summary>No file call starts once the machine closes: a store can change a file before it looks at its token.</summary>
    private Task<ArraySegment<byte>> RespondAsync(MachineRequest request, CancellationToken cancellationToken) => request.Type switch
    {
        not "fs" => OtherRequestPolicy.RefuseAsync(request),
        _ when _closing => MachineReply.FileErrorAsync(request.Request!.Value, "failed", "The machine is closing."),
        _ => _files.RespondAsync(request, cancellationToken),
    };

    private async Task SendAsync(ArraySegment<byte> message)
    {
        await _sending.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            for (var offset = 0; offset is 0 || offset < message.Count; offset += LinkFrame.PieceSize)
            {
                await _core.SendAsync(_writer.Write(message, offset), WebSocketMessageType.Binary, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _ = _sending.Release();
        }
    }
}
