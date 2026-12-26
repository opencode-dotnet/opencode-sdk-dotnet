using System.Net.WebSockets;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Machines.Internal.Link;

namespace OpenCode.Sdk.Machines.Internal.Connection;

/// <summary>Tries the server's addresses in their order until one proves the expected key and lets the machine in.</summary>
internal sealed class MachineConnector
{
    private const string LinkPath = "/api/experimental/machine/link";

    /// <summary>The time for one address. The server gives the handshake alone ten seconds.</summary>
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(30);

    private readonly MachinePairing _pairing;
    private readonly MachineOptions _options;
    private readonly TimeProvider _time;
    private readonly Func<LinkHandshake> _createHandshake;
    private readonly Func<Uri, CancellationToken, Task<ITerminalWebSocket>> _open;
    private readonly bool _isJoin;

    /// <summary>Initializes the way to one server. Only a test gives a clock, a handshake with fixed keys or a socket.</summary>
    public MachineConnector(MachinePairing pairing, byte[]? secret, MachineOptions options, TimeProvider? time = null,
        Func<LinkHandshake>? createHandshake = null, Func<Uri, CancellationToken, Task<ITerminalWebSocket>>? open = null)
    {
        _pairing = pairing;
        _options = options;
        _isJoin = secret is not null;
#pragma warning disable RS0030 // The machine's composition root chooses the system clock only when no internal provider was supplied.
        _time = time ?? TimeProvider.System;
#pragma warning restore RS0030
        _createHandshake = createHandshake ?? (() => new LinkHandshake(pairing.ServerKey, pairing.Identity, secret));
        _open = open ?? OpenAsync;
    }

    public async Task<OpenCodeMachine> ConnectAsync(CancellationToken cancellationToken)
    {
        var failures = new List<Exception>();
        foreach (var address in _pairing.Addresses)
        {
            try
            {
                return await JoinAsync(address, cancellationToken).ConfigureAwait(false);
            }
            catch (OpenCodeTransportException exception)
            {
                failures.Add(exception);
            }
        }

        throw failures.Count is 1
            ? failures[0]
            : new OpenCodeTransportException("The machine could not connect to any address of the opencode server.", new AggregateException(failures));
    }

    /// <summary>
    /// Connects, and once more when a join fails after the machine has proved itself. The server pairs the machine before it
    /// answers, so a lost answer spends the join string, and the server then lets the same key in again. A refusal looks
    /// the same from here: a wrong join string costs one more connection.
    /// </summary>
    private async Task<OpenCodeMachine> JoinAsync(Uri address, CancellationToken cancellationToken)
    {
        var mayBePaired = false;
        try
        {
            return await ConnectAsync(address, () => mayBePaired = true, cancellationToken).ConfigureAwait(false);
        }
        catch (OpenCodeTransportException) when (_isJoin && mayBePaired)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await ConnectAsync(address, static () => { }, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<OpenCodeMachine> ConnectAsync(Uri address, Action onProof, CancellationToken cancellationToken)
    {
        using var deadline = TimedCancellation.Create(AttemptTimeout, _time);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        ITerminalWebSocket? socket = null;
        try
        {
            socket = await _open(LinkUri(address), attempt.Token).ConfigureAwait(false);
            var session = await ShakeHandsAsync(socket, onProof, attempt.Token).ConfigureAwait(false);
            var machine = new OpenCodeMachine(socket, session, _options, _pairing, _time);
            socket = null;
            return machine;
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            throw FailureClassification.CallerCancellation(exception, "The connection of the machine was canceled.", cancellationToken);
        }
        catch (OperationCanceledException exception)
        {
            throw new OpenCodeTransportException($"The opencode server at {address.Authority} did not complete the machine link in time.", exception);
        }
        finally
        {
            socket?.Dispose();
        }
    }

    private static async Task<ITerminalWebSocket> OpenAsync(Uri link, CancellationToken cancellationToken)
    {
        var socket = new ClientTerminalWebSocket(authorization: null, httpHandler: null);
        try
        {
            await socket.ConnectAsync(link, link.Authority, new MachineUpgradeFailurePolicy(), cancellationToken).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task<LinkSession> ShakeHandsAsync(ITerminalWebSocket socket, Action onProof, CancellationToken cancellationToken)
    {
        using var handshake = _createHandshake();
        try
        {
            await SendAsync(socket, handshake.Start(), cancellationToken).ConfigureAwait(false);
            var proof = handshake.Answer(await ReceiveAsync(socket, cancellationToken).ConfigureAwait(false));
            onProof();
            await SendAsync(socket, proof, cancellationToken).ConfigureAwait(false);
            return handshake.Complete(await ReceiveAsync(socket, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is WebSocketException or IOException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw LinkRefusal.Create(exception);
        }
    }

    private static Task SendAsync(ITerminalWebSocket socket, byte[] message, CancellationToken cancellationToken) =>
        socket.SendAsync(new ArraySegment<byte>(message), WebSocketMessageType.Binary, cancellationToken);

    /// <summary>Reads one message of the handshake. A longer one than any of them fills the buffer and is refused by its length.</summary>
    private static async Task<ArraySegment<byte>> ReceiveAsync(ITerminalWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[256];
        var length = 0;
        while (length < buffer.Length)
        {
            var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), cancellationToken).ConfigureAwait(false);
            if (received.MessageType is not WebSocketMessageType.Binary)
            {
                break;
            }

            length += received.Count;
            if (received.EndOfMessage)
            {
                return new ArraySegment<byte>(buffer, 0, length);
            }
        }

        throw LinkRefusal.Create();
    }

    /// <summary>Gives the link of a server's address. An address that opencode's CLI made is the link already.</summary>
    private static Uri LinkUri(Uri address)
    {
        var path = address.AbsolutePath.TrimEnd('/');
        return new UriBuilder(address)
        {
            Scheme = address.Scheme is "https" or "wss" ? "wss" : "ws",
            Path = path.EndsWith(LinkPath, StringComparison.Ordinal) ? path : path + LinkPath,
        }.Uri;
    }
}
