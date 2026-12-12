using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Events.Support;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Events;

/// <summary>
/// The rpc family's live event proof against the pinned server: the repository-owned plugin's
/// <c>emit</c> method publishes a declared event, and the SDK's event bus types it as
/// <see cref="EventRpc"/> with the exact prefixed type, the caller's nonce, and the plugin's
/// registration location. The subscription is attached (<see cref="EventServerConnected"/> seen)
/// before the emit call, so the proof rests on a causal barrier rather than on replay. The shared
/// feed's proofs: two subscriptions on one client share one event-stream request dispatched through
/// the client's handler, and a <c>Types</c> filter selects locally from that unfiltered stream.
/// Every proof here needs the owned server; an external endpoint has no owned plugin and fails fast.
/// </summary>
[ClassDataSource<PinnedOpenCodeServerFixture>(Shared = SharedType.PerTestSession)]
[NotInParallel(ParallelConstraintKeys.ServerProcess)]
public sealed class EventsClientLiveTests(PinnedOpenCodeServerFixture server)
{
    /// <summary>Upstream forms the type as <c>rpc.&lt;definition id&gt;.&lt;event name&gt;</c> (<c>core/src/rpc.ts</c>).</summary>
    private const string ObservedEventType = "rpc." + TestRpcPlugin.Id + ".observed";

    private const string EmitMethod = "emit";

    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan EventWait = TimeSpan.FromSeconds(120);

    [Test]
    [Timeout(180_000)]
    public async Task SubscribeAsync_Should_Deliver_The_Owned_Rpc_Event_With_Its_Nonce_And_Location(
        CancellationToken cancellationToken)
    {
        var ownedPlugin = server.RpcPlugin ??
            throw new InvalidOperationException(
                "The rpc event proof requires the owned pinned server; an external endpoint has no owned plugin.");
        using var client = server.CreateClient();
        await AssertOwnedPluginActiveAsync(client, ownedPlugin, cancellationToken);
        var resolved = (await client.GetLocationAsync(cancellationToken: cancellationToken)).ResolvedLocation;

        var nonce = "rpc-event-live-" + Guid.NewGuid().ToString("N");
        var reader = new OwnedEventReader(EventWait, CleanupTimeout, cancellationToken);
        var probe = new SessionEventProbe(reader);
        var otherReader = new OwnedEventReader(EventWait, CleanupTimeout, cancellationToken);
        var otherProbe = new SessionEventProbe(otherReader);
        Exception? primaryFailure = null;

        try
        {
            // Both subscriptions are admitted before the emit call; neither depends on business replay.
            probe.Start(client.Events.SubscribeAsync(cancellationToken: reader.Token));
            otherProbe.Start(client.Events.SubscribeAsync(cancellationToken: otherReader.Token));
            await Task.WhenAll(probe.WaitForConnectedAsync(cancellationToken), otherProbe.WaitForConnectedAsync(cancellationToken));

            var emitted = await EmitObservedAsync(client, nonce, cancellationToken);

            using var barrier = SessionEventProbe.Barrier(cancellationToken);
            var observed = await WaitForNonceAsync(probe, nonce, barrier.Token);
            var other = await WaitForNonceAsync(otherProbe, nonce, barrier.Token);
            await Assert.That(observed.Data.Count).IsEqualTo(1);
            await Assert.That(observed.Location.Directory).IsEqualTo(resolved.Directory);
            await Assert.That(other).IsSameReferenceAs(observed);

            Console.WriteLine(
                "rpc-event-live: mode=owned arm=emit status=" + Number(emitted.Status) +
                " type=" + observed.Type +
                " nonce=" + nonce +
                " directory=" + observed.Location.Directory);
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
            if (!exception.Data.Contains(EventDiagnosticSummary.DataKey))
            {
                exception.Data[EventDiagnosticSummary.DataKey] = probe.DiagnosticSummary;
            }
        }
        finally
        {
            await Task.WhenAll(reader.CompleteAsync(primaryFailure), otherReader.CompleteAsync(primaryFailure));
        }
    }

    [Test]
    [Timeout(180_000)]
    public async Task SubscribeAsync_Should_Serve_Two_Subscriptions_From_One_Event_Stream_Request(
        CancellationToken cancellationToken)
    {
        using var client = server.CreateClient();
        var directory = await ResolveDirectoryAsync(client, cancellationToken);
        using var recorder = new EventStreamRequestRecorder();
        using var watched = CreateRecorderClient(directory, recorder);
        var firstReader = new OwnedEventReader(EventWait, CleanupTimeout, cancellationToken);
        var firstProbe = new SessionEventProbe(firstReader);
        var secondReader = new OwnedEventReader(EventWait, CleanupTimeout, cancellationToken);
        var secondProbe = new SessionEventProbe(secondReader);
        using var barrier = SessionEventProbe.Barrier(cancellationToken);
        Exception? primaryFailure = null;

        try
        {
            firstProbe.Start(watched.Events.SubscribeAsync(cancellationToken: firstReader.Token));
            var firstMarker = await firstProbe.WaitForAsync<EventServerConnected>(static _ => true, "A's marker", barrier.Token);
            secondProbe.Start(watched.Events.SubscribeAsync(cancellationToken: secondReader.Token));
            var secondMarker = await secondProbe.WaitForAsync<EventServerConnected>(static _ => true, "B's marker", barrier.Token);
            await Assert.That(recorder.Snapshot().Count).IsEqualTo(1);

            var nonce = "events-fanout-live-" + Guid.NewGuid().ToString("N");
            _ = await EmitObservedAsync(client, nonce, cancellationToken);
            var first = await WaitForNonceAsync(firstProbe, nonce, barrier.Token);
            var second = await WaitForNonceAsync(secondProbe, nonce, barrier.Token);
            await Assert.That(recorder.Snapshot().Count).IsEqualTo(1);
            await Assert.That(secondMarker).IsSameReferenceAs(firstMarker);
            await Assert.That(secondMarker.Data.Stream?.Length ?? 0).IsGreaterThan(0);
            await Assert.That(second).IsSameReferenceAs(first);
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
            AttachProbeDiagnostics(exception, firstProbe, secondProbe);
        }

        await SettleAsync(firstReader, secondReader, primaryFailure);
    }

    [Test]
    [Timeout(180_000)]
    public async Task SubscribeAsync_Should_Select_Types_Locally_From_The_Unfiltered_Stream(
        CancellationToken cancellationToken)
    {
        using var client = server.CreateClient();
        var directory = await ResolveDirectoryAsync(client, cancellationToken);
        using var recorder = new EventStreamRequestRecorder();
        using var watched = CreateRecorderClient(directory, recorder);
        var filteredReader = new OwnedEventReader(EventWait, CleanupTimeout, cancellationToken);
        var filteredProbe = new SessionEventProbe(filteredReader);
        var unfilteredReader = new OwnedEventReader(EventWait, CleanupTimeout, cancellationToken);
        var unfilteredProbe = new SessionEventProbe(unfilteredReader);
        using var barrier = SessionEventProbe.Barrier(cancellationToken);
        OwnedSessionCleanup? cleanup = null;
        Exception? primaryFailure = null;

        try
        {
            filteredProbe.Start(watched.Events.SubscribeAsync(
                new EventSubscribeRequest { Types = [new EventType(ObservedEventType)] }, cancellationToken: filteredReader.Token));
            var marker = await filteredProbe.WaitForAsync<EventServerConnected>(static _ => true, "F's marker", barrier.Token);
            unfilteredProbe.Start(watched.Events.SubscribeAsync(cancellationToken: unfilteredReader.Token));
            _ = await unfilteredProbe.WaitForAsync<EventServerConnected>(static _ => true, "U's marker", barrier.Token);
            var requests = recorder.Snapshot();
            await Assert.That(requests.Count).IsEqualTo(1);
            await Assert.That(requests[0].PathAndQuery).IsEqualTo("/api/event");

            var created = await client.Sessions.CreateSessionAsync(new SessionCreateRequest
            {
                Title = "events-selection-live",
                Location = new LocationPublicRef { Directory = directory },
            }, cancellationToken: cancellationToken);
            var session = client.Sessions.GetSessionClient(created.Session.Id);
            cleanup = new OwnedSessionCleanup(session, CleanupTimeout);
            cleanup.MarkTurnCompleted();

            var nonce = "events-selection-live-" + Guid.NewGuid().ToString("N");
            _ = await EmitObservedAsync(client, nonce, cancellationToken);
            var unfiltered = await WaitForNonceAsync(unfilteredProbe, nonce, barrier.Token);
            var filtered = await WaitForNonceAsync(filteredProbe, nonce, barrier.Token);
            await Assert.That(recorder.Snapshot().Count).IsEqualTo(1);

            var unfilteredEvents = unfilteredProbe.Snapshot().ToArray();
            var createdIndex = Array.FindIndex(unfilteredEvents, item =>
                item is SessionCreated observed && string.Equals(observed.Data.SessionId, created.Session.Id, StringComparison.Ordinal));
            var unfilteredRpcIndex = Array.FindIndex(unfilteredEvents, item => ReferenceEquals(item, unfiltered));
            await Assert.That(createdIndex).IsNotEqualTo(-1);
            await Assert.That(createdIndex).IsLessThan(unfilteredRpcIndex);

            var filteredEvents = filteredProbe.Snapshot().ToArray();
            var filteredRpcIndex = Array.FindIndex(filteredEvents, item => ReferenceEquals(item, filtered));
            await Assert.That(filteredRpcIndex).IsNotEqualTo(-1);
            var prefix = filteredEvents.Take(filteredRpcIndex + 1).ToArray();
            await Assert.That(prefix.Length).IsEqualTo(2);
            await Assert.That(prefix[0]).IsSameReferenceAs(marker);
            await Assert.That(prefix[1]).IsSameReferenceAs(filtered);
            await Assert.That(filtered).IsSameReferenceAs(unfiltered);
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
            AttachProbeDiagnostics(exception, filteredProbe, unfilteredProbe);
        }

        await SettleAsync(filteredReader, unfilteredReader, primaryFailure, cleanup);
    }

    private async Task<string> ResolveDirectoryAsync(OpenCodeClient client, CancellationToken cancellationToken)
    {
        var ownedPlugin = server.RpcPlugin ??
            throw new InvalidOperationException("The shared event feed proof requires the owned pinned server and its RPC plugin.");
        await AssertOwnedPluginActiveAsync(client, ownedPlugin, cancellationToken);
        return (await client.GetLocationAsync(cancellationToken: cancellationToken)).ResolvedLocation.Directory;
    }

    private OpenCodeClient CreateRecorderClient(string directory, EventStreamRequestRecorder recorder) =>
        new(new OpenCodeClientOptions
        {
            Endpoint = server.Endpoint,
            Password = server.Server.Password,
            Location = new LocationSelector { Directory = directory },
            HttpHandler = recorder,
        });

    private static void AttachProbeDiagnostics(Exception failure, SessionEventProbe first, SessionEventProbe second)
    {
        if (!failure.Data.Contains(EventDiagnosticSummary.DataKey))
        {
            failure.Data[EventDiagnosticSummary.DataKey] =
                $"First subscription: {first.DiagnosticSummary}; Second subscription: {second.DiagnosticSummary}";
        }
    }

    private static async Task SettleAsync(
        OwnedEventReader first, OwnedEventReader second, Exception? primaryFailure, OwnedSessionCleanup? cleanup = null)
    {
        OwnedEventReader[] readers = [first, second];
        foreach (var reader in readers)
        {
            try
            {
                await reader.CompleteAsync(primaryFailure);
            }
            catch (Exception exception)
            {
                primaryFailure = exception;
            }
        }

        if (cleanup is not null)
        {
            await cleanup.CompleteAsync(primaryFailure);
        }
        else if (primaryFailure is not null)
        {
            ExceptionDispatchInfo.Capture(primaryFailure).Throw();
        }
    }

    private static async Task<RpcCallResponse> EmitObservedAsync(OpenCodeClient client, string nonce, CancellationToken cancellationToken)
    {
        var emitted = await client.Rpc.CallAsync(
            TestRpcPlugin.Id,
            EmitMethod,
            new RpcCallRequestBuilder().WithNonce(nonce).Build(),
            cancellationToken: cancellationToken);
        await Assert.That(emitted.Status).IsEqualTo(200);
        await Assert.That(emitted.IsError).IsFalse();
        var output = emitted.Call.Output ?? throw new InvalidOperationException("The emit response had no output.");
        await Assert.That(output.GetProperty("nonce").GetString()).IsEqualTo(nonce);
        return emitted;
    }

    private static Task<EventRpc> WaitForNonceAsync(SessionEventProbe probe, string nonce, CancellationToken cancellationToken) =>
        probe.WaitForAsync<EventRpc>(rpc => string.Equals(rpc.Type, ObservedEventType, StringComparison.Ordinal)
                && rpc.Data.TryGetValue("nonce", out var carried)
                && carried.ValueKind == JsonValueKind.String
                && string.Equals(carried.GetString(), nonce, StringComparison.Ordinal),
            "the rpc event '" + ObservedEventType + "' carrying the nonce", cancellationToken);

    /// <summary>
    /// Activation is awaited in the client's location before the event proof depends on the plugin,
    /// and the exact owned entry must be the active local directory the fixture seeded.
    /// </summary>
    private static async Task AssertOwnedPluginActiveAsync(
        OpenCodeClient client,
        TestRpcPlugin ownedPlugin,
        CancellationToken cancellationToken)
    {
        var listed = await LiveReadiness.PluginAsync(client, TestRpcPlugin.Id, cancellationToken);
        await Assert.That(listed.Status).IsEqualTo(200);
        await Assert.That(listed.IsError).IsFalse();
        var ownedEntries = listed.Plugins.Where(
            static plugin => string.Equals(plugin.Id, TestRpcPlugin.Id, StringComparison.Ordinal)).ToArray();
        await Assert.That(ownedEntries).Count().IsEqualTo(1);
        var owned = ownedEntries.Single();
        await Assert.That(owned.Source).IsTypeOf<PluginSourceLocal>();
        var local = owned.Source as PluginSourceLocal;
        await Assert.That(local?.Path).IsEqualTo(ownedPlugin.Directory);
        await Assert.That(owned.State).IsTypeOf<PluginStateActive>();
    }

    /// <summary>Renders one number for the console line, culture-free.</summary>
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
