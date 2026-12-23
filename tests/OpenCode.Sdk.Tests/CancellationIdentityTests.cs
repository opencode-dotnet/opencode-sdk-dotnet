using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Experimental.Support;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Rpc.Support;
using OpenCode.Sdk.Tests.Support;
using Testably.Abstractions;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests;

/// <summary>One caller identity through each public cancellation path, not every operation.</summary>
[NotInParallel]
public sealed class CancellationIdentityTests
{
    private const string SessionId = "ses_9";
    private const string PtyId = "pty_persistent_7";
    private const string Input = "echo identity";
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(1);
    private static readonly ServiceCancellationDoors ServiceDoors = new(new RealFileSystem(), CancellationAsync);

    public static IEnumerable<Func<(string Row, string Variant)>> CancellationCases() =>
        Cases().Select(static entry => (Func<(string, string)>)(() => (entry.Row, entry.Variant)));

    private static IEnumerable<DoorCase> Cases()
    {
        yield return new("http", "headers", caller => AtHeadersAsync(
            static (client, token) => client.Server.GetInfoAsync(cancellationToken: token), caller));
        yield return new("http", "buffered-body", caller => AtBodyAsync(upload: false, caller));
        yield return new("http", "raw-upload", caller => AtBodyAsync(upload: true, caller));
        yield return new("default-wait", "headers", caller => AtHeadersAsync(
            static (client, token) => client.LanguageModels.WaitForDefaultAsync(cancellationToken: token), caller));
        yield return new("session-cost-total", "headers", caller => AtHeadersAsync(
            static (client, token) => client.Sessions.GetTotalCostAsync(SessionId, cancellationToken: token), caller));
        yield return new("plugin-wait", "headers", caller => AtHeadersAsync(
            static (client, token) => client.Plugins.WaitForPluginsAsync(cancellationToken: token), caller));
        yield return new("client-mcp-token", "headers", caller => AtHeadersAsync(
            static (client, token) => client.Experimental.CreateClientMcpConnectTokenAsync(
                new ExperimentalMcpClientTokenRequest { Name = "identity" }, cancellationToken: token), caller));
        yield return new("tunnel-connect", "headers", caller => AtHeadersAsync(static (client, token) => client.Experimental.ConnectBrowserTunnelAsync(
            new BrowserTunnelOptions { SessionId = SessionId, ConnectionId = "identity" }, token), caller));
        foreach (var row in new[] { "tunnel-open", "tunnel-read", "tunnel-write", "tunnel-complete" })
        {
            yield return new(row, "waiting", caller => AtTunnelAsync(row, caller));
        }

        yield return new("tunnel-flush", "pre-cancelled", caller => AtTunnelAsync("tunnel-flush", caller));

        yield return new("rpc-call", "headers", caller => AtHeadersAsync(
            static (client, token) => client.Rpc.CallAsync(RpcFacadeData.Echo, RpcFacadeData.EchoInput, cancellationToken: token), caller));
        yield return new("pty-resize-http", "headers", caller => AtHeadersAsync(
            static (client, token) => client.Ptys.GetPtyClient(PtyId).UpdateAsync(
                new PtyUpdateRequest { Size = new PtySize { Cols = 100, Rows = 30 } }, cancellationToken: token), caller));
        yield return new("pty-connect", "upgrade", caller => AtHeadersAsync((client, token) => ConnectAndDisposeAsync(client, persistent: false, token), caller));
        yield return new("persistent-connect", "upgrade", caller => AtHeadersAsync((client, token) => ConnectAndDisposeAsync(client, persistent: true, token), caller));
        yield return new("persistent-connect", "awaiting-attached", AtAttachAsync);
        yield return new("start", "child-before-readiness", AtStartAsync);
        yield return new("discover", "authenticated-probe", caller => ServiceDoors.AtServiceRequestAsync("discover", "probe", caller));
        yield return new("incumbent", "authenticated-probe", caller => ServiceDoors.AtServiceRequestAsync("incumbent", "probe", caller));
        yield return new("ensure", "handoff-ticket", caller => ServiceDoors.AtServiceRequestAsync("ensure", "ticket", caller));
        yield return new("ensure", "shutdown-fallback", caller => ServiceDoors.AtServiceRequestAsync("ensure", "fallback", caller));
        yield return new("shutdown-persistent-pty", "shutdown-request", caller => ServiceDoors.AtServiceRequestAsync("shutdown-persistent-pty", "shutdown", caller));
        yield return new("resolve", "explicit-probe", caller => ServiceDoors.AtServiceRequestAsync("resolve", "probe", caller));
        yield return new("resolve", "service-config-store-read", ServiceDoors.AtResolveConfigStoreReadAsync);
        yield return new("reconnect", "authenticated-probe", caller => ServiceDoors.AtServiceRequestAsync("reconnect", "probe", caller));
        yield return new("restart", "handoff-ticket", caller => ServiceDoors.AtServiceRequestAsync("restart", "ticket", caller));
        // Since upstream v2.3.0 stop has no cancellable network wait: entry is its first cancellation point.
        // Mid-poll cancellation is proven by StopAsync_Should_Leave_The_Registration_When_Cancelled_After_The_Terminate_Signal.
        yield return new("stop", "pre-cancelled", ServiceDoors.AtStopPreCancelledAsync);
        yield return new("service-config-read", "pre-cancelled", caller => ServiceDoors.AtConfigPreCancelledAsync("service-config-read", caller));
        yield return new("service-config-write", "pre-cancelled", caller => ServiceDoors.AtConfigPreCancelledAsync("service-config-write", caller));
        yield return new("service-config-stop", "pre-cancelled", ServiceDoors.AtConfigStopPreCancelledAsync);
        yield return new("service-config-cli", "pre-cancelled", ServiceDoors.AtConfigCliPreCancelledAsync);

        foreach (var entry in new[] { "method", "enumeration", "both" })
        {
            yield return new("events", "first-open/" + entry, caller => AtEventWaitAsync("open", entry, caller));
            yield return new("events", "live-read/" + entry, caller => AtStreamReadAsync(events: true, entry, caller));
            yield return new("events", "reconnect-delay/" + entry, caller => AtEventWaitAsync("delay", entry, caller));
            yield return new("event-state", "pending/" + entry, caller => AtEventStateAsync(entry, caller));
            yield return new("rpc-events", "headers/" + entry, caller => AtHeadersAsync((client, token) => PullAsync(
                client.Events.SubscribeAsync(RpcFacadeData.Observed, MethodToken(entry, token)), EnumerationToken(entry, token)), caller));
            yield return new("other-sse", "headers/" + entry, caller => AtHeadersAsync(
                (client, token) => PullAsync(client.Experimental.ReadSessionLogAsync(
                    SessionId, cancellationToken: MethodToken(entry, token)), EnumerationToken(entry, token)), caller));
            yield return new("other-sse", "live-read/" + entry, caller => AtStreamReadAsync(events: false, entry, caller));
            yield return new("cursor-items", "page-request/" + entry, caller => AtCursorRequestAsync(pages: false, entry, caller));
            yield return new("cursor-items", "buffered-item/" + entry, caller => BetweenItemsAsync(entry, caller));
            yield return new("cursor-pages", "page-request/" + entry, caller => AtCursorRequestAsync(pages: true, entry, caller));
            yield return new("pty-read", entry, caller => AtTerminalReadAsync(persistent: false, entry, caller));
            yield return new("persistent-read", entry, caller => AtTerminalReadAsync(persistent: true, entry, caller));
        }

        foreach (var row in new[] { "pty-write", "pty-submit", "persistent-write", "persistent-submit", "persistent-resize" })
        {
            yield return new(row, "physical-send", caller => AtTerminalSendAsync(row, queued: false, caller));
            yield return new(row, "queued-admission", caller => AtTerminalSendAsync(row, queued: true, caller));
        }
    }

    [Test]
    public async Task Service_Config_Doors_Should_Use_The_Session_Isolation()
    {
        var fileSystem = new RealFileSystem();
        var paths = new ServicePathResolver(new ServiceEnvironment()).Resolve(ServiceSelection.Snapshot(new OpenCodeServiceConfigOptions()));
        await Assert.That(SessionIsolation.Root).IsNotNull();
        await Assert.That(paths.ConfigFile!).StartsWith(SessionIsolation.Root + fileSystem.Path.DirectorySeparatorChar);
        await Assert.That(paths.RegistrationFile).StartsWith(SessionIsolation.Root + fileSystem.Path.DirectorySeparatorChar);
        var cli = ServiceCancellationDoors.ConfigCliOptions;
        await Assert.That(cli.CliCommand).IsEquivalentTo(["bun", "--version"], CollectionOrdering.Matching);
        await Assert.That(cli.Environment!.Keys).IsEquivalentTo(["SDK_CONFIG_CLI_WITNESS"], CollectionOrdering.Matching);
        var cliPaths = new ServicePathResolver(new ServiceEnvironment()).Resolve(ServiceSelection.Snapshot(cli));
        await Assert.That(cliPaths.ConfigFile!).StartsWith(SessionIsolation.Root + fileSystem.Path.DirectorySeparatorChar);
        await Assert.That(cliPaths.RegistrationFile).StartsWith(SessionIsolation.Root + fileSystem.Path.DirectorySeparatorChar);
    }

    [Test]
    [DependsOn(nameof(Service_Config_Doors_Should_Use_The_Session_Isolation))]
    [MethodDataSource(nameof(CancellationCases))]
    public async Task PublicDoor_Should_Preserve_The_Caller_Token_When_Canceled_Mid_Call(string row, string variant)
    {
        using var caller = new CancellationTokenSource();
        var entry = Cases().Single(entry => entry.Row == row && entry.Variant == variant);

        // The guard inside a case ends its call; this one also ends a cleanup that never comes back.
        var failure = await entry.Invoke(caller).WaitAsync(HangGuard.Bound + HangGuard.Bound);

        // Compare identity directly: formatting a mismatched, disposed BCL-linked token can itself
        // throw from CancellationToken.WaitHandle and hide the public-door contract failure.
        await Assert.That(failure.CancellationToken == caller.Token).IsTrue()
            .Because($"{row}/{variant} must carry the one caller token, not a linked I/O token");
    }

    private static CancellationToken MethodToken(string entry, CancellationToken token) =>
        entry == "enumeration" ? CancellationToken.None : token;

    private static CancellationToken EnumerationToken(string entry, CancellationToken token) =>
        entry == "method" ? CancellationToken.None : token;

    private static async Task PullAsync<T>(IAsyncEnumerable<T> stream, CancellationToken enumerationToken)
    {
        await using var enumerator = stream.GetAsyncEnumerator(enumerationToken);
        _ = await enumerator.MoveNextAsync();
    }

    /// <summary>
    /// Observes the caller's cancellation. A read is awaited as the ValueTask a consumer's await foreach
    /// awaits: on .NET Framework, AsTask() rethrows its cancellation as a new TaskCanceledException
    /// without the caller's token.
    /// </summary>
    private static async Task<OperationCanceledException> CancellationAsync(Func<Task> operation)
    {
        var failure = await Assert.That(operation().WaitAsync(HangGuard.Bound)).Throws<OperationCanceledException>();
        return failure!;
    }

    private static async Task<OperationCanceledException> AtHeadersAsync(
        Func<OpenCodeClient, CancellationToken, Task> invoke, CancellationTokenSource caller)
    {
        using var listener = new HeldHeadersListener();
        var observed = CancellationAsync(async () =>
        {
            using var client = new OpenCodeClient(new OpenCodeClientOptions { Endpoint = listener.Endpoint });
            await invoke(client, caller.Token);
        });
        try
        {
            using var peer = await listener.AcceptAsync().WaitAsync(HangGuard.Bound, CancellationToken.None);
            using var reader = new StreamReader(peer.GetStream(), Encoding.ASCII, detectEncodingFromByteOrderMarks: false);
            var firstLine = await reader.ReadLineAsync().WaitAsync(HangGuard.Bound, CancellationToken.None);
            await Assert.That(firstLine).IsNotNull();
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync().WaitAsync(HangGuard.Bound, CancellationToken.None)))
            {
                // Complete request headers witnessed; the peer deliberately sends no response.
            }

            await caller.CancelOnWorkerAsync();
            return await observed;
        }
        finally
        {
            await caller.CancelOnWorkerAsync();
            _ = await observed;
        }
    }

    private static async Task<OperationCanceledException> AtBodyAsync(bool upload, CancellationTokenSource caller)
    {
        using var body = new GatedStream(Encoding.UTF8.GetBytes(Input), chunkCount: 1);
        using var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(body),
        });
        using var http = new HttpClient(handler);
        using var client = new OpenCodeClient(http, new OpenCodeClientOptions { Endpoint = PipelineFactory.Endpoint });
        var observed = CancellationAsync(async () =>
        {
            if (upload)
            {
                _ = await client.Experimental.WriteFileAsync(new ExperimentalFsWriteRequest { Path = "/identity.txt" }, body, cancellationToken: caller.Token);
            }
            else
            {
                _ = await client.Server.GetInfoAsync(cancellationToken: caller.Token);
            }
        });
        try
        {
            await body.WaitForReadAsync(HangGuard.Bound);
        }
        finally
        {
            await caller.CancelOnWorkerAsync();
            _ = await observed;
        }

        return await observed;
    }

    private static async Task<OperationCanceledException> AtEventStateAsync(string entry, CancellationTokenSource caller)
    {
        using var client = new OpenCodeClient(new OpenCodeClientOptions { Endpoint = PipelineFactory.Endpoint });
        await using var watcher = client.Events.WatchConnectionAsync(MethodToken(entry, caller.Token))
            .GetAsyncEnumerator(EnumerationToken(entry, caller.Token));
        await Assert.That(await watcher.MoveNextAsync()).IsTrue();
        await Assert.That(watcher.Current.Status).IsEqualTo(EventConnectionStatus.Idle);
        var observed = CancellationAsync(async () => _ = await watcher.MoveNextAsync());
        await caller.CancelOnWorkerAsync();
        return await observed;
    }

    private static async Task<OperationCanceledException> AtEventWaitAsync(string phase, string entry, CancellationTokenSource caller)
    {
        using var server = new ScriptedEventServer(_ => phase == "open"
            ? ScriptedEventServer.Silence
            : ScriptedEventServer.StreamOf(WireBodyData.Frames(ScriptedEventServer.Connected), ends: true));
        await using var events = server.Events.SubscribeAsync(cancellationToken: MethodToken(entry, caller.Token))
            .GetAsyncEnumerator(EnumerationToken(entry, caller.Token));
        if (phase == "delay")
        {
            await Assert.That(await PullAsync().WaitAsync(HangGuard.Bound, CancellationToken.None)).IsTrue();
        }

        var observed = CancellationAsync(async () => _ = await events.MoveNextAsync());
        try
        {
            if (phase == "open")
            {
                await server.WaitForRequestAsync(1, HangGuard.Bound);
            }
            else
            {
                await server.Time.WaitForArmedAsync(ReconnectDelay, HangGuard.Bound);
            }
        }
        finally
        {
            await caller.CancelOnWorkerAsync();
            _ = await observed;
        }

        return await observed;

        async Task<bool> PullAsync() => await events.MoveNextAsync();
    }

    private static async Task<OperationCanceledException> AtStreamReadAsync(bool events, string entry, CancellationTokenSource caller)
    {
        var frame = WireBodyData.Frames(events ? ScriptedEventServer.Connected : WireBodyData.LogSyncedEvent);
        using var body = new GatedStream(Encoding.UTF8.GetBytes(frame + frame), chunkCount: 2);
        using var handler = new RecordingHttpHandler(_ => StreamResponse(body));
        using var http = new HttpClient(handler);
        using var pipeline = PipelineFactory.Create(http, time: new ManualTimeProvider());
        // These are the actual public clients; only their network and clock seams are substituted.
        if (events)
        {
            return await AtSecondReadAsync(new EventsClient(pipeline).SubscribeAsync(cancellationToken: MethodToken(entry, caller.Token)), entry, body, caller);
        }

        return await AtSecondReadAsync(new ExperimentalClient(pipeline).ReadSessionLogAsync(
            SessionId, cancellationToken: MethodToken(entry, caller.Token)), entry, body, caller);
    }

    private static HttpResponseMessage StreamResponse(Stream body)
    {
        var content = new StreamContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static async Task<OperationCanceledException> AtSecondReadAsync<T>(
        IAsyncEnumerable<T> stream, string entry, GatedStream body, CancellationTokenSource caller)
    {
        await using var enumerator = stream.GetAsyncEnumerator(EnumerationToken(entry, caller.Token));
        var first = PendingNext(enumerator);
        bool hasFirst;
        try
        {
            await body.WaitForReadAsync(HangGuard.Bound);
        }
        finally
        {
            body.Release();
            hasFirst = await first.WaitAsync(HangGuard.Bound, CancellationToken.None);
        }

        await Assert.That(hasFirst).IsTrue();
        var observed = CancellationAsync(async () => _ = await enumerator.MoveNextAsync());
        try
        {
            await body.WaitForReadAsync(HangGuard.Bound);
        }
        finally
        {
            await caller.CancelOnWorkerAsync();
            _ = await observed;
        }

        return await observed;
    }

    private static async Task<bool> PendingNext<T>(IAsyncEnumerator<T> enumerator) => await enumerator.MoveNextAsync();

    private static Task<OperationCanceledException> AtCursorRequestAsync(bool pages, string entry, CancellationTokenSource caller) =>
        AtHeadersAsync((client, token) =>
        {
            var sequence = client.Sessions.GetSessionClient(SessionId).EnumerateMessagesAsync(cancellationToken: MethodToken(entry, token));
            return pages
                ? PullAsync(sequence.Pages, EnumerationToken(entry, token))
                : PullAsync(sequence, EnumerationToken(entry, token));
        }, caller);

    private static async Task<OperationCanceledException> BetweenItemsAsync(string entry, CancellationTokenSource caller)
    {
        var page = new FixtureLoader().LoadJson("Serialization.stream-message-list-page.json");
        using var scenario = ContractScenario.Responding(HttpStatusCode.OK, page);
        await using var items = scenario.Client.Sessions.GetSessionClient(SessionId)
            .EnumerateMessagesAsync(cancellationToken: MethodToken(entry, caller.Token))
            .GetAsyncEnumerator(EnumerationToken(entry, caller.Token));
        try
        {
            await Assert.That(await items.MoveNextAsync()).IsTrue();
            await Assert.That(scenario.Requests.Count).IsEqualTo(1);
        }
        finally
        {
            await caller.CancelOnWorkerAsync();
        }

        // A yielded first item witnesses the real page traversal. The second buffered item must
        // not hide cancellation, and no continuation request is needed to observe it.
        var failure = await CancellationAsync(async () => _ = await items.MoveNextAsync());
        await Assert.That(scenario.Requests.Count).IsEqualTo(1);
        return failure;
    }

    /// <summary>
    /// Cancels the attachment PersistentPtyClient.ConnectAsync runs with the caller's token once the
    /// upgrade completes; the parked receive witnesses that it is waiting for its frame.
    /// </summary>
    private static async Task<OperationCanceledException> AtAttachAsync(CancellationTokenSource caller)
    {
        using var socket = new ScriptedTerminalWebSocket().Parking();
        return await CancelAtParkedReadAsync(async () =>
        {
            await using var session = await PersistentPtySession.AttachAsync(socket, PtyId, new ManualTimeProvider(), caller.Token);
        }, socket, caller);
    }

    private static async Task ConnectAndDisposeAsync(OpenCodeClient client, bool persistent, CancellationToken token)
    {
        if (persistent)
        {
            await using var session = await client.PersistentPtys.GetPersistentPtyClient(PtyId).ConnectAsync(cancellationToken: token);
        }
        else
        {
            await using var session = await client.Ptys.GetPtyClient(PtyId).ConnectAsync(cancellationToken: token);
        }
    }

    private static async Task<OperationCanceledException> AtTerminalReadAsync(bool persistent, string entry, CancellationTokenSource caller)
    {
        using var socket = new ScriptedTerminalWebSocket();
        if (persistent)
        {
            _ = socket.Text(new FixtureLoader().LoadJson("PersistentPtys.attached.json")).Parking();
            await using var session = await PersistentPtySession.AttachAsync(socket, PtyId, new ManualTimeProvider(), CancellationToken.None);
            return await AtParkedReadAsync(session.ReadAsync(MethodToken(entry, caller.Token)), entry, socket, caller);
        }

        _ = socket.Parking();
        await using var normal = new PtySession(socket, new ManualTimeProvider());
        return await AtParkedReadAsync(normal.ReadAsync(MethodToken(entry, caller.Token)), entry, socket, caller);
    }

    private static async Task<OperationCanceledException> AtParkedReadAsync<T>(
        IAsyncEnumerable<T> stream, string entry, ScriptedTerminalWebSocket socket, CancellationTokenSource caller)
    {
        await using var enumerator = stream.GetAsyncEnumerator(EnumerationToken(entry, caller.Token));
        return await CancelAtParkedReadAsync(async () => _ = await enumerator.MoveNextAsync(), socket, caller);
    }

    private static async Task<OperationCanceledException> CancelAtParkedReadAsync(
        Func<Task> operation, ScriptedTerminalWebSocket socket, CancellationTokenSource caller)
    {
        var observed = CancellationAsync(operation);
        try
        {
            Task[] signals = [socket.Parked];
            await Task.WhenAll(signals).WaitAsync(HangGuard.Bound, CancellationToken.None);
        }
        finally
        {
            await caller.CancelOnWorkerAsync();
            _ = await observed;
        }

        return await observed;
    }

    private static async Task<OperationCanceledException> AtTerminalSendAsync(string row, bool queued, CancellationTokenSource caller)
    {
        using var socket = new ScriptedTerminalWebSocket().GatingSends();
        if (row.StartsWith("persistent-", StringComparison.Ordinal))
        {
            _ = socket.Text(new FixtureLoader().LoadJson("PersistentPtys.attached.json"));
            await using var session = await PersistentPtySession.AttachAsync(socket, PtyId, new ManualTimeProvider(), CancellationToken.None);
            var failure = await AtSendGateAsync(token => row switch
            {
                "persistent-write" => session.WriteAsync(PersistentPtyFrameData.Output(Input), token),
                "persistent-submit" => session.SubmitAsync(Input, token),
                "persistent-resize" => session.ResizeAsync(100, 30, token),
                _ => throw new InvalidOperationException(row),
            }, queued ? () => session.WriteAsync(PersistentPtyFrameData.Output(Input), CancellationToken.None) : null, socket, caller);
            if (row == "persistent-resize" && queued)
            {
                await session.WriteAsync(PersistentPtyFrameData.Output(Input), CancellationToken.None);
                await Assert.That(socket.SentMessages[^1]).IsEquivalentTo(
                    PersistentPtyFrameData.Framed(1, 80, 24, PersistentPtyFrameData.Output(Input)), CollectionOrdering.Matching);
            }

            return failure;
        }

        await using var normal = new PtySession(socket, new ManualTimeProvider());
        return await AtSendGateAsync(token => row == "pty-write"
            ? normal.WriteAsync(Input, token) : normal.SubmitAsync(Input, token),
            queued ? () => normal.WriteAsync(Input, CancellationToken.None) : null, socket, caller);
    }

    private static async Task<OperationCanceledException> AtTunnelAsync(string row, CancellationTokenSource caller)
    {
        using var peer = new BrowserTunnelPeer();
        await using var tunnel = new BrowserTunnelConnection(peer, new ManualTimeProvider());
        if (row == "tunnel-open")
        {
            return await CanceledAsync(() => tunnel.OpenStreamAsync("localhost", 80, caller.Token));
        }

        var opening = tunnel.OpenStreamAsync("localhost", 80, CancellationToken.None);
        _ = await peer.AdmitAsync(window: 1);
        var stream = await opening;
        if (row == "tunnel-flush")
        {
            await caller.CancelOnWorkerAsync();
            return await CancellationAsync(() => stream.FlushAsync(caller.Token));
        }

        // A write that stays inside the socket keeps the send loop busy, so the end of the writes waits too.
        peer.HoldSends();
        await stream.WriteAsync(new byte[1].AsMemory(), CancellationToken.None);
        try
        {
            return await CanceledAsync(row switch
            {
                "tunnel-read" => async () => _ = await stream.ReadAsync(new byte[1].AsMemory(), caller.Token),
                "tunnel-write" => async () => await stream.WriteAsync(new byte[1].AsMemory(), caller.Token),
                _ => () => stream.CompleteWritesAsync(caller.Token),
            });
        }
        finally
        {
            // Disposal waits for a held send as long as the clock says, and nobody moves this one.
            peer.ReleaseSends();
        }

        async Task<OperationCanceledException> CanceledAsync(Func<Task> operation)
        {
            var observed = CancellationAsync(operation);
            await caller.CancelOnWorkerAsync();
            return await observed;
        }
    }

    private static async Task<OperationCanceledException> AtSendGateAsync(
        Func<CancellationToken, Task> send, Func<Task>? occupy, ScriptedTerminalWebSocket socket, CancellationTokenSource caller)
    {
        var blocker = Task.CompletedTask;
        Task<OperationCanceledException>? observed = null;
        try
        {
            if (occupy is not null)
            {
                blocker = occupy();
                Task[] occupied = [socket.SendEntered];
                await Task.WhenAll(occupied).WaitAsync(HangGuard.Bound, CancellationToken.None);
            }

            observed = CancellationAsync(() => send(caller.Token));
            Task[] signals = [socket.SendEntered];
            await Task.WhenAll(signals).WaitAsync(HangGuard.Bound, CancellationToken.None);
            await Assert.That(socket.SentMessages.Count).IsEqualTo(1);
            await caller.CancelOnWorkerAsync();
            return await observed;
        }
        finally
        {
            await caller.CancelOnWorkerAsync();
            socket.ReleaseSends();
            await blocker.WaitAsync(HangGuard.Bound, CancellationToken.None);
            if (observed is not null)
            {
                _ = await observed;
            }
        }
    }

    private static async Task<OperationCanceledException> AtStartAsync(CancellationTokenSource caller)
    {
        var fileSystem = new RealFileSystem();
        using var root = new TestRunRoot(fileSystem);
        var isolation = ServerIsolation.For(fileSystem, root.Path);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
        var output = new OpenCodeServerOutput();
        var observed = CancellationAsync(async () =>
        {
            await using var server = await OpenCodeServer.StartAsync(new OpenCodeServerOptions
            {
                // A socket line witnesses actual child execution without polling its output or
                // waiting on a clock. The child never writes a readiness line to stdout.
                Command = ["bun", "-e", "require('net').connect(" + port + ", '127.0.0.1', function() { this.write(process.pid + '\\n'); }); process.stdin.resume();"],
                WorkingDirectory = root.Path,
                Environment = isolation.Environment,
                ReadinessTimeout = Timeout.InfiniteTimeSpan,
                GracefulShutdownTimeout = TimeSpan.Zero,
                Output = output,
            }, caller.Token);
        });
        var processId = 0;
        try
        {
            using var peer = await listener.AcceptTcpClientAsync().WaitAsync(HangGuard.Bound, CancellationToken.None);
            using var reader = new StreamReader(peer.GetStream(), Encoding.ASCII);
            var line = await reader.ReadLineAsync().WaitAsync(HangGuard.Bound, CancellationToken.None)
                ?? throw new InvalidOperationException("The child closed its witness socket without reporting its pid.");
            processId = int.Parse(line, CultureInfo.InvariantCulture);
            await Assert.That(ProcessObservation.IsRunning(processId)).IsTrue();
            await caller.CancelOnWorkerAsync();
            var failure = await observed;
            await Assert.That(ProcessObservation.IsRunning(processId)).IsFalse();
            return failure;
        }
        finally
        {
            await caller.CancelOnWorkerAsync();
            try
            {
                _ = await observed;
            }
            finally
            {
                listener.Stop();
#if NET
                listener.Dispose();
#endif
                ProcessObservation.KillIfRunning(processId);
            }
        }
    }

    [Test]
    public async Task PublicAsyncMembers_Should_Map_To_A_Cancellation_Identity_Row()
    {
        var rows = Cases().Select(static entry => entry.Row).ToHashSet(StringComparer.Ordinal);
        var members = typeof(OpenCodeClient).Assembly.GetExportedTypes()
            .SelectMany(static type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Select(MemberSignature.From)
            .Where(CancellationDoorClassifier.Selects)
            .ToArray();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in members)
        {
            var row = CancellationDoorClassifier.RequireRow(member, rows);
            _ = used.Add(row);
            if (row == "cursor-items")
            {
                // Pages has no token-taking public member; every cursor factory requires this edge.
                await Assert.That(rows).Contains("cursor-pages");
                _ = used.Add("cursor-pages");
            }
            else if (row == "tunnel-complete")
            {
                // The stream's other members are Stream's own, so no public member here declares them.
                used.UnionWith(["tunnel-read", "tunnel-write", "tunnel-flush"]);
            }
        }

        await Assert.That(members).IsNotEmpty();
        await Assert.That(rows.Except(used, StringComparer.Ordinal).ToArray()).IsEmpty();
        TestContext.Current!.Output.WriteLine($"G1: {members.Length} signatures classified across {rows.Count} executable row kinds; no deferrals.");
    }

    [Test]
    [Arguments("unknown-return")]
    [Arguments("unknown-family")]
    [Arguments("missing-row")]
    public async Task CancellationDoorClassifier_Should_Reject_An_Unmapped_Signature_Or_A_Missing_Row(string challenge)
    {
        var known = MemberSignature.From(typeof(ServerClient).GetMethod(nameof(ServerClient.GetInfoAsync))!);
        var member = challenge switch
        {
            "unknown-return" => known with { ReturnType = typeof(Task<string>) },
            "unknown-family" => known with { DeclaringType = typeof(string) },
            "missing-row" => known,
            _ => throw new InvalidOperationException(challenge),
        };
        var rows = challenge == "missing-row" ? [with(StringComparer.Ordinal)]
            : Cases().Select(static entry => entry.Row).ToHashSet(StringComparer.Ordinal);

        var failure = Assert.Throws<InvalidOperationException>(() => _ = CancellationDoorClassifier.RequireRow(member, rows));

        await Assert.That(failure.Message).Contains(member.ToString());
    }

    private sealed record DoorCase(string Row, string Variant, Func<CancellationTokenSource, Task<OperationCanceledException>> Invoke);

    private sealed record MemberSignature(Type DeclaringType, string Name, Type ReturnType, IReadOnlyList<Type> Parameters, bool IsStatic)
    {
        public static MemberSignature From(MethodInfo method) => new(method.DeclaringType!, method.Name, method.ReturnType,
            [.. method.GetParameters().Select(static parameter => parameter.ParameterType)], method.IsStatic);

        public bool Is(Type owner, string name, Type result, params Type[] parameters) =>
            DeclaringType == owner && Name == name && ReturnType == result &&
            IsStatic == (owner == typeof(OpenCodeServer) || owner == typeof(OpenCodeServiceConfiguration) ||
                owner == typeof(LanguageModelsClientExtensions) || owner == typeof(PluginsClientExtensions) ||
                owner == typeof(SessionsClientExtensions) ||
                owner == typeof(ExperimentalClientMcpExtensions) || owner == typeof(ExperimentalBrowserTunnelExtensions)) &&
            Parameters.SequenceEqual(parameters);

        public override string ToString() =>
            $"{ReturnType} {DeclaringType}.{Name}({string.Join(", ", Parameters.Select(static type => type.ToString()))})";
    }

    private static class CancellationDoorClassifier
    {
        private static readonly HashSet<Type> ClientFamilies =
        [
            typeof(OpenCodeClient),
            typeof(AgentsClient), typeof(CommandsClient), typeof(ConfigClient), typeof(CredentialsClient),
            typeof(DebugClient), typeof(EventsClient), typeof(ExperimentalClient), typeof(FileSystemClient),
            typeof(FormsClient), typeof(IntegrationClient), typeof(IntegrationsClient), typeof(LanguageModelsClient),
            typeof(McpServersClient), typeof(PermissionsClient), typeof(PersistentPtyClient), typeof(PersistentPtysClient),
            typeof(PluginsClient), typeof(ProjectsClient), typeof(ProvidersClient), typeof(PtyClient), typeof(PtysClient),
            typeof(ReferencesClient), typeof(RpcClient), typeof(ServerClient), typeof(SessionClient), typeof(SessionsClient),
            typeof(ShellClient), typeof(ShellsClient), typeof(SkillsClient), typeof(VcsClient), typeof(WebsearchClient), typeof(WorktreesClient),
        ];

        public static bool Selects(MemberSignature member) => member.Parameters.Contains(typeof(CancellationToken)) &&
            (IsAsyncShape(member.ReturnType) || member.Name.EndsWith("Async", StringComparison.Ordinal));

        public static string RequireRow(MemberSignature member, IReadOnlyCollection<string> rows)
        {
            var row = Map(member) ?? throw new InvalidOperationException($"Unclassified cancellation signature: {member}");
            if (!rows.Contains(row, StringComparer.Ordinal))
            {
                throw new InvalidOperationException($"Missing executable row '{row}' for {member}");
            }

            return row;
        }

        private static string? MapTunnel(MemberSignature member) => member switch
        {
            _ when member.Is(typeof(ExperimentalBrowserTunnelExtensions), nameof(ExperimentalBrowserTunnelExtensions.ConnectBrowserTunnelAsync),
                typeof(Task<BrowserTunnelConnection>), typeof(ExperimentalClient), typeof(BrowserTunnelOptions), typeof(CancellationToken)) => "tunnel-connect",
            _ when member.Is(typeof(BrowserTunnelConnection), nameof(BrowserTunnelConnection.OpenStreamAsync), typeof(Task<BrowserTunnelStream>),
                typeof(string), typeof(int), typeof(CancellationToken)) => "tunnel-open",
            _ when member.DeclaringType != typeof(BrowserTunnelStream) => null,
            { Name: nameof(BrowserTunnelStream.CompleteWritesAsync) } => "tunnel-complete",
            _ => null,
        };

        private static string? Map(MemberSignature member) => member switch
        {
            _ when member.Is(typeof(OpenCodeServiceConfiguration), nameof(OpenCodeServiceConfiguration.EnableRemoteAsync), typeof(Task<string>),
                typeof(OpenCodeServiceConfigOptions), typeof(CancellationToken)) => "service-config-cli",
            _ when member.IsStatic && member.DeclaringType == typeof(OpenCodeServiceConfiguration) &&
                member.Name is nameof(OpenCodeServiceConfiguration.DisableRemoteAsync) or nameof(OpenCodeServiceConfiguration.SetCorsOriginsAsync)
                    or nameof(OpenCodeServiceConfiguration.SetDisabledAsync) or nameof(OpenCodeServiceConfiguration.SetEnvironmentVariableAsync)
                    or nameof(OpenCodeServiceConfiguration.SetHostnameAsync) or nameof(OpenCodeServiceConfiguration.SetPasswordAsync)
                    or nameof(OpenCodeServiceConfiguration.SetPortAsync) or nameof(OpenCodeServiceConfiguration.UnsetAsync)
                    or nameof(OpenCodeServiceConfiguration.UnsetEnvironmentVariableAsync) => "service-config-stop",
            _ when member.Is(typeof(ExperimentalClientMcpExtensions), nameof(ExperimentalClientMcpExtensions.CreateClientMcpConnectTokenAsync),
                typeof(Task<ExperimentalMcpClientTokenResponse>), typeof(ExperimentalClient), typeof(ExperimentalMcpClientTokenRequest),
                typeof(OpenCodeRequestOptions), typeof(CancellationToken)) => "client-mcp-token",
            _ when MapTunnel(member) is { } tunnel => tunnel,
            _ when member.Is(typeof(OpenCodeServer), nameof(OpenCodeServer.StartAsync), typeof(Task<OpenCodeServer>),
                typeof(OpenCodeServerOptions), typeof(CancellationToken)) => "start",
            _ when member.Is(typeof(OpenCodeServer), nameof(OpenCodeServer.DiscoverAsync), typeof(Task<OpenCodeServer>),
                typeof(OpenCodeServerDiscoverOptions), typeof(CancellationToken)) => "discover",
            _ when member.Is(typeof(OpenCodeServer), nameof(OpenCodeServer.FindIncumbentAsync), typeof(Task<OpenCodeServerIncumbent>),
                typeof(Uri), typeof(OpenCodeServerDiscoverOptions), typeof(CancellationToken)) => "incumbent",
            _ when member.Is(typeof(OpenCodeServer), nameof(OpenCodeServer.EnsureAsync), typeof(Task<OpenCodeServer>),
                typeof(OpenCodeServerEnsureOptions), typeof(CancellationToken)) => "ensure",
            _ when member.Is(typeof(OpenCodeServer), nameof(OpenCodeServer.StopAsync), typeof(Task),
                typeof(OpenCodeServerStopOptions), typeof(CancellationToken)) => "stop",
            _ when member.Is(typeof(OpenCodeServer), nameof(OpenCodeServer.ShutdownPersistentPtyAsync), typeof(Task),
                typeof(OpenCodeServerDiscoverOptions), typeof(CancellationToken)) => "shutdown-persistent-pty",
            _ when member.Is(typeof(OpenCodeServiceConfiguration), nameof(OpenCodeServiceConfiguration.ReadAsync), typeof(Task<OpenCodeServiceConfig>),
                typeof(OpenCodeServiceConfigOptions), typeof(CancellationToken)) => "service-config-read",
            _ when member.Is(typeof(OpenCodeServiceConfiguration), nameof(OpenCodeServiceConfiguration.GetOrCreatePasswordAsync), typeof(Task<string>),
                typeof(OpenCodeServiceConfigOptions), typeof(CancellationToken)) => "service-config-write",
            _ when member.Is(typeof(OpenCodeServer), nameof(OpenCodeServer.ResolveAsync), typeof(Task<OpenCodeServerConnection>),
                typeof(OpenCodeServerResolveOptions), typeof(CancellationToken)) => "resolve",
            _ when member.Is(typeof(OpenCodeServerServiceOperations), nameof(OpenCodeServerServiceOperations.ReconnectAsync), typeof(Task<OpenCodeServer>),
                typeof(CancellationToken)) => "reconnect",
            _ when member.Is(typeof(OpenCodeServerServiceOperations), nameof(OpenCodeServerServiceOperations.RestartAsync), typeof(Task<OpenCodeServer>),
                typeof(CancellationToken)) => "restart",
            _ when member.Is(typeof(PtyClient), nameof(PtyClient.ConnectAsync), typeof(Task<PtySession>),
                typeof(PtyConnectOptions), typeof(CancellationToken)) => "pty-connect",
            _ when member.Is(typeof(PersistentPtyClient), nameof(PersistentPtyClient.ConnectAsync), typeof(Task<PersistentPtySession>),
                typeof(PersistentPtyConnectOptions), typeof(CancellationToken)) => "persistent-connect",
            _ when member.Is(typeof(PtySession), nameof(PtySession.ReadAsync), typeof(IAsyncEnumerable<PtyFrame>), typeof(CancellationToken)) => "pty-read",
            _ when member.Is(typeof(PersistentPtySession), nameof(PersistentPtySession.ReadAsync), typeof(IAsyncEnumerable<PersistentPtyFrame>),
                typeof(CancellationToken)) => "persistent-read",
            _ when member.Is(typeof(PtySession), nameof(PtySession.WriteAsync), typeof(Task), typeof(string), typeof(CancellationToken)) => "pty-write",
            _ when member.Is(typeof(PtySession), nameof(PtySession.SubmitAsync), typeof(Task), typeof(string), typeof(CancellationToken)) => "pty-submit",
            _ when member.Is(typeof(PersistentPtySession), nameof(PersistentPtySession.WriteAsync), typeof(Task),
                typeof(ReadOnlyMemory<byte>), typeof(CancellationToken)) => "persistent-write",
            _ when member.Is(typeof(PersistentPtySession), nameof(PersistentPtySession.SubmitAsync), typeof(Task),
                typeof(string), typeof(CancellationToken)) => "persistent-submit",
            _ when member.Is(typeof(PersistentPtySession), nameof(PersistentPtySession.ResizeAsync), typeof(Task),
                typeof(int), typeof(int), typeof(CancellationToken)) => "persistent-resize",
            _ when IsCursorEnumerator(member) => "cursor-items",
            _ when ClientFamilies.Contains(member.DeclaringType) && IsGeneric(member.ReturnType, typeof(CursorSequence<,>)) => "cursor-items",
            _ when member.Is(typeof(EventsClient), nameof(EventsClient.SubscribeAsync), typeof(IAsyncEnumerable<IEvent>),
                typeof(EventSubscribeRequest), typeof(OpenCodeRequestOptions), typeof(CancellationToken)) => "events",
            _ when member.Is(typeof(EventsClient), nameof(EventsClient.WatchConnectionAsync), typeof(IAsyncEnumerable<EventConnectionState>),
                typeof(CancellationToken)) => "event-state",
            _ when ClientFamilies.Contains(member.DeclaringType) && IsGeneric(member.ReturnType, typeof(IAsyncEnumerable<>)) => "other-sse",
            _ when member.Is(typeof(LanguageModelsClientExtensions), nameof(LanguageModelsClientExtensions.WaitForDefaultAsync), typeof(Task<ModelDefaultResponse>),
                typeof(LanguageModelsClient), typeof(ModelDefaultRequest), typeof(OpenCodeRequestOptions), typeof(CancellationToken)) => "default-wait",
            _ when member.Is(typeof(SessionsClientExtensions), nameof(SessionsClientExtensions.GetTotalCostAsync), typeof(Task<double>),
                typeof(SessionsClient), typeof(string), typeof(OpenCodeRequestOptions), typeof(CancellationToken)) => "session-cost-total",
            _ when member.Is(typeof(PluginsClientExtensions), nameof(PluginsClientExtensions.WaitForPluginsAsync), typeof(Task),
                typeof(PluginsClient), typeof(PluginListRequest), typeof(OpenCodeRequestOptions), typeof(CancellationToken)) => "plugin-wait",
            _ when member.IsStatic && member.DeclaringType == typeof(RpcClientExtensions) && member.Name == nameof(RpcClientExtensions.CallAsync)
                && IsGeneric(member.ReturnType, typeof(Task<>)) && member.Parameters.Count == 6 && member.Parameters[0] == typeof(RpcClient)
                && IsGeneric(member.Parameters[1], typeof(RpcMethod<,>)) && member.Parameters[2].IsGenericParameter
                && member.Parameters.Skip(3).SequenceEqual([typeof(LocationSelector), typeof(OpenCodeRequestOptions), typeof(CancellationToken)]) => "rpc-call",
            _ when member.IsStatic && member.DeclaringType == typeof(EventsClientRpcExtensions)
                && member.Name == nameof(EventsClientRpcExtensions.SubscribeAsync) && IsGeneric(member.ReturnType, typeof(IAsyncEnumerable<>))
                && member.Parameters.Count == 3 && member.Parameters[0] == typeof(EventsClient)
                && IsGeneric(member.Parameters[1], typeof(RpcEventDefinition<>)) && member.Parameters[2] == typeof(CancellationToken) => "rpc-events",
            _ when member.Is(typeof(PtyClient), nameof(PtyClient.UpdateAsync), typeof(Task<PtyUpdateResponse>),
                typeof(PtyUpdateRequest), typeof(OpenCodeRequestOptions), typeof(CancellationToken)) => "pty-resize-http",
            _ when ClientFamilies.Contains(member.DeclaringType) && IsGeneric(member.ReturnType, typeof(Task<>)) &&
                typeof(OpenCodeResponse).IsAssignableFrom(member.ReturnType.GetGenericArguments()[0]) => "http",
            _ => null,
        };

        private static bool IsCursorEnumerator(MemberSignature member) =>
            IsGeneric(member.DeclaringType, typeof(CursorSequence<,>)) && !member.IsStatic &&
            member.Name == nameof(IAsyncEnumerable<int>.GetAsyncEnumerator) &&
            IsGeneric(member.ReturnType, typeof(IAsyncEnumerator<>)) &&
            member.ReturnType.GetGenericArguments()[0] == member.DeclaringType.GetGenericArguments()[1] &&
            member.Parameters.SequenceEqual([typeof(CancellationToken)]);

        private static bool IsGeneric(Type type, Type definition) => type.IsGenericType && type.GetGenericTypeDefinition() == definition;

        private static bool IsAsyncShape(Type type) => type == typeof(Task) || type == typeof(ValueTask) ||
            (type.IsGenericType && new[]
            {
                typeof(Task<>), typeof(ValueTask<>), typeof(IAsyncEnumerable<>), typeof(CursorSequence<,>), typeof(IAsyncEnumerator<>),
            }.Contains(type.GetGenericTypeDefinition()));
    }
}
