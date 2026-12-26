#if !NET
using System.Net;
using System.Net.Sockets;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// A port on 127.0.0.1 whose connections all lead through the tunnel to one host and port, for the frameworks whose
/// <c>HttpClient</c> cannot be given a connection.
/// </summary>
internal sealed class BrowserTunnelForwarder : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
    private readonly Func<CancellationToken, Task<BrowserTunnelStream>> _open;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopped;

    public BrowserTunnelForwarder(Func<CancellationToken, Task<BrowserTunnelStream>> open)
    {
        _open = open;
        _stopped = _stop.Token;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    public int Port { get; }

    /// <summary>Gets whether the port still takes connections.</summary>
    public bool IsListening { get; private set; } = true;

    /// <summary>Gets why the last connection failed. The client only sees that its own one closed.</summary>
    public Exception? Refusal { get; private set; }

    public void Dispose()
    {
        if (!_stopped.IsCancellationRequested)
        {
            _stop.Cancel();
            Close();
            _stop.Dispose();
        }
    }

    private async Task AcceptAsync()
    {
        while (IsListening)
        {
            try
            {
                _ = ForwardAsync(await _listener.AcceptTcpClientAsync().ConfigureAwait(false));
            }
            catch (Exception exception) when (IsClosed(exception))
            {
                // A client can leave before it is accepted. Any other error stays, such as a system without free handles: the
                // port closes, so that whoever waits for it fails with this reason, and the next request opens another one.
                Refusal = exception;
                IsListening = HasClientLeft(exception);
            }
        }

        Close();
    }

    /// <summary>The caller and the loop can both be here at once. <c>TcpListener.Stop</c> cannot: it makes a new socket, which a second stop closes under the first one.</summary>
    private void Close() => _listener.Server.Close();

    private async Task ForwardAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                // Until the server has ended the connection well, a close breaks it: a plain one would make a cut answer look complete.
                client.LingerState = new LingerOption(enable: true, seconds: 0);
                client.NoDelay = true;
                using var stopping = _stopped.Register(client.Client.Close);
                using var remote = await _open(_stopped).ConfigureAwait(false);
                Refusal = null;
                await Task.WhenAll(UploadAsync(client.GetStream(), remote), DownloadAsync(client, remote)).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Refusal = exception;
                // Only the socket itself closes at once. TcpClient ends the connection well first.
                client.Client.Close();
            }
        }
    }

    /// <summary>Ends with the client: no HTTP client closes only its own half, so the server's connection is of no use after it.</summary>
    private async Task UploadAsync(NetworkStream local, BrowserTunnelStream remote)
    {
        try
        {
            await local.CopyToAsync(remote, _stopped).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException || IsClosed(exception))
        {
            // The server takes no more. What the client still sends is dropped, so that it can read the answer to the end.
            await local.CopyToAsync(Stream.Null, _stopped).ConfigureAwait(false);
        }
        finally
        {
            await remote.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task DownloadAsync(TcpClient client, BrowserTunnelStream remote)
    {
        try
        {
            await remote.CopyToAsync(client.GetStream(), _stopped).ConfigureAwait(false);
            client.LingerState = new LingerOption(enable: false, seconds: 0);
            client.Client.Shutdown(SocketShutdown.Send);
        }
        catch
        {
            // This also ends the upload, which waits for the client.
            client.Client.Close();
            throw;
        }
        finally
        {
            await remote.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static bool HasClientLeft(Exception exception) =>
        exception is SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted };

    /// <summary>What a socket, a stream or a listener throws that was closed in the middle of its work.</summary>
    private static bool IsClosed(Exception exception) =>
        exception is ObjectDisposedException or OperationCanceledException or SocketException or InvalidOperationException;
}
#endif
