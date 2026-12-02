using System.Security.Cryptography;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// The Ensure door behind <c>OpenCodeServer.EnsureAsync</c>, the CLI's managed-service resolution
/// (<c>resolveManaged</c> in <c>server-connection.ts</c>) over the pinned client's <c>ensure</c>: the options are
/// validated and copied before any I/O, the registration is located once, the config is read, the <c>Error</c> policy
/// runs its two Discover calls, and a <see cref="ServiceElection"/> does the rest.
/// </summary>
internal sealed class ServiceEnsurer(
    IServiceEnvironment environment,
    IServiceFileSystem fileSystem,
    IServiceInfoProbe probe,
    IServiceContenderSpawner spawner,
    IServicePtyHandoff handoff,
    IServiceProcessControl processControl,
    TimeProvider time,
    ExecutableResolver executableResolver,
    ServiceTiming timing)
{
    internal const string TimeoutMessage = "Timed out waiting for the background service to start.";
    internal const string FailedMessage = "The background service failed to start.";
    internal const string MismatchMessage = "The background server version does not match this client.";
    internal const string IncompatibleProtocolMessage =
        "The background service uses an incompatible health protocol. Update this client or explicitly restart the service.";

    /// <summary>Ensures a healthy compatible service is running and returns its registration.</summary>
    /// <param name="options">The caller's options; null means every default.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The ready service's registration.</returns>
    /// <exception cref="ArgumentException">The options are blank, contradictory, or missing a value their policy needs.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The version policy is not a defined value.</exception>
    /// <exception cref="OpenCodeServerException">No user home resolves, the service config cannot be read or decoded,
    /// the election timed out, the service failed, its health protocol is incompatible, a contender failed,
    /// a version mismatch was refused, or the repair of a legacy config could not be written.</exception>
    public async Task<ServiceRegistration> EnsureAsync(OpenCodeServerEnsureOptions? options, CancellationToken cancellationToken)
    {
        var request = EnsureRequest.Snapshot(options);
        cancellationToken.ThrowIfCancellationRequested();

        var paths = await new ServiceRegistrationLocator(environment, fileSystem)
            .LocateAsync(request.Selection, cancellationToken)
            .ConfigureAwait(false);

        using var random = RandomNumberGenerator.Create();
        var store = new ServiceConfigStore(environment, fileSystem, time, new RandomCredential(random));
        _ = await store.ReadOrRefuseAsync(request.Selection, cancellationToken).ConfigureAwait(false);
        return await EnsureLocatedAsync(request, paths, snapshot: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs the same election against already located paths and an optional captured overlay.</summary>
    /// <param name="request">The validated and copied request.</param>
    /// <param name="paths">The already located paths.</param>
    /// <param name="snapshot">A captured overlay, or null for a dynamic read at every spawn.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The ready service's registration.</returns>
    public async Task<ServiceRegistration> EnsureLocatedAsync(
        EnsureRequest request, ServicePaths paths, ServiceConfigEnvironment? snapshot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (request.Policy == OpenCodeServerVersionPolicy.Error)
        {
            // resolveManaged: a service at the expected version is reused, a service at
            // any other version is refused, and nothing registered enters the election.
            var discovery = new ServiceDiscovery(environment, fileSystem, probe);
            if (await discovery.DiscoverAtAsync(paths, request.Selection.ExpectedVersion, cancellationToken).ConfigureAwait(false) is { } compatible)
            {
                return compatible;
            }

            if (await discovery.DiscoverAtAsync(paths, expectedVersion: null, cancellationToken).ConfigureAwait(false) is not null)
            {
                throw new OpenCodeServerException(MismatchMessage);
            }
        }

        var seams = new ServiceElectionSeams(
            probe,
            spawner,
            handoff,
            new ServiceTerminator(fileSystem, processControl, timing, time),
            fileSystem,
            time,
            executableResolver,
            timing);
        return await new ServiceElection(seams, request, paths, snapshot).RunAsync(cancellationToken).ConfigureAwait(false);
    }
}
