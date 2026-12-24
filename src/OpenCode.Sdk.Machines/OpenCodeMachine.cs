using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Machines.Internal.Connection;
using OpenCode.Sdk.Machines.Internal.Link;

namespace OpenCode.Sdk.Machines;

/// <summary>This application as a machine of an opencode server, for as long as the connection lasts.</summary>
public sealed class OpenCodeMachine : IAsyncDisposable
{
    private readonly MachineConnection _connection;

    /// <summary>Starts to serve over a link whose handshake is done, and owns it from then on.</summary>
    internal OpenCodeMachine(ITerminalWebSocket socket, LinkSession session, MachineOptions options, MachinePairing pairing, TimeProvider time)
    {
        _connection = new MachineConnection(socket, session, options, time);
        Pairing = pairing;
        Completion = _connection.Completion;
    }

    /// <summary>Gets the name under which the sessions of the server find the files, as in <c>name:/path</c>.</summary>
    public string Name => _connection.MachineName;

    /// <summary>Gets what to keep for <see cref="ConnectAsync"/>. It is a secret.</summary>
    public MachinePairing Pairing { get; }

    /// <summary>
    /// Gets a task that ends with the connection, after every change that had started. It fails unless the application
    /// closed the machine itself; the server does not say why it closes, also not for a machine that was removed.
    /// </summary>
    public Task Completion { get; }

    /// <summary>Joins a server with the string that it gave out when the machine was added. The string works once.</summary>
    /// <param name="joinString">The join string, a secret.</param>
    /// <param name="options">What the application offers.</param>
    /// <param name="cancellationToken">Cancels the attempt, not the connection.</param>
    /// <returns>The connected machine.</returns>
    /// <exception cref="ArgumentException">The text is not a join string, or it has no web address. The message does not repeat it.</exception>
    /// <exception cref="OpenCodeTransportException">The server could not be reached, or it refused the machine.</exception>
    public static async Task<OpenCodeMachine> JoinAsync(string joinString, MachineOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(joinString);
        ArgumentNullException.ThrowIfNull(options);
        if (!JoinInvitation.TryParse(joinString, out var invitation) || invitation.Addresses.Count is 0)
        {
            throw new ArgumentException("The text is not a join string with a web address.", nameof(joinString));
        }

        // One identity for all addresses: a server that has paired it lets it in again, also after its answer was lost.
        var pairing = new MachinePairing(invitation.ServerKey, new MachineIdentity(LinkRandom.GetBytes(MachineIdentity.KeySize)), invitation.Addresses);
        return await new MachineConnector(pairing, invitation.Secret, options).ConnectAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Connects a machine that has joined before.</summary>
    /// <param name="pairing">The pairing that was kept.</param>
    /// <param name="options">What the application offers.</param>
    /// <param name="cancellationToken">Cancels the attempt, not the connection.</param>
    /// <returns>The connected machine.</returns>
    /// <exception cref="OpenCodeTransportException">The server could not be reached, or it does not know the machine any more.</exception>
    public static async Task<OpenCodeMachine> ConnectAsync(MachinePairing pairing, MachineOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pairing);
        ArgumentNullException.ThrowIfNull(options);

        return await new MachineConnector(pairing, secret: null, options).ConnectAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Closes the connection, cancels what the application's files still do, and waits for it. A method of
    /// <see cref="MachineFiles"/> must not wait for this itself: it would wait for its own end, for ever.
    /// </summary>
    /// <returns>A task that ends when nothing of the machine runs any more and <see cref="Completion"/> has ended.</returns>
    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
