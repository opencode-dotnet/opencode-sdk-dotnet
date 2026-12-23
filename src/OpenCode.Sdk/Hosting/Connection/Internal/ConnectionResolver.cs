using System.Net;

namespace OpenCode.Sdk.Internal;

/// <summary>The CLI's explicit, standalone and managed connection precedence over substituted boundaries.</summary>
internal sealed class ConnectionResolver(ConnectionSeams seams)
{
    public async Task<OpenCodeServerConnection> ResolveAsync(ResolveRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Endpoint is { } endpoint)
        {
            var info = await new ExplicitServerProbe(seams.ProbeTransport, seams.ProbeTime)
                .GetInfoAsync(endpoint, request.Password, cancellationToken).ConfigureAwait(false);
            VersionMismatchNotifier.Notify(endpoint, info.Version, request.OnServerVersionMismatch);
            return new OpenCodeServerConnection(endpoint, request.Password, info.Version);
        }

        var service = EnsureRequest.Snapshot(request.Service);
        if (request.Standalone || await new ServiceDisabledCheck(
            seams.Environment, seams.FileSystem, seams.ProbeTime ?? LauncherSeams.ForCurrentProcess().Time)
            .IsDisabledAsync(service.Selection, cancellationToken).ConfigureAwait(false))
        {
            return await StartStandaloneAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var paths = await new ServiceRegistrationLocator(seams.Environment, seams.FileSystem)
            .LocateAsync(service.Selection, cancellationToken).ConfigureAwait(false);
        var overlay = await new ServiceConfigEnvironmentReader(seams.FileSystem).ReadAsync(paths, cancellationToken).ConfigureAwait(false);
        var snapshot = new ManagedServiceSnapshot(service, paths, overlay);
        if (!request.Autostart)
        {
            var discovered = await seams.Doors.DiscoverLocatedAsync(paths, expectedVersion: null, cancellationToken).ConfigureAwait(false);
            return discovered is null
                ? await StartStandaloneAsync(request, cancellationToken).ConfigureAwait(false)
                : ServiceConnection(discovered, snapshot);
        }

        var server = await seams.Doors.EnsureLocatedAsync(service, paths, overlay, cancellationToken).ConfigureAwait(false);
        return ServiceConnection(server, snapshot);
    }

    private async Task<OpenCodeServerConnection> StartStandaloneAsync(ResolveRequest request, CancellationToken cancellationToken)
    {
        var server = await seams.Doors.StartAsync(request.Launch, cancellationToken).ConfigureAwait(false);
        if (request.OnServerVersionMismatch is null)
        {
            return new OpenCodeServerConnection(server, serverVersion: null);
        }

        var resolved = false;
        try
        {
            var version = await ReportedVersionAsync(server, cancellationToken).ConfigureAwait(false);
            if (version is not null)
            {
                VersionMismatchNotifier.Notify(server.Endpoint, version, request.OnServerVersionMismatch);
            }

            var connection = new OpenCodeServerConnection(server, version);
            resolved = true;
            return connection;
        }
        finally
        {
            if (!resolved)
            {
                // The caller never receives this server, so nothing else would end it.
                await server.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>The version a started server reports, or null when it is too old to have the info route.</summary>
    private async Task<string?> ReportedVersionAsync(OpenCodeServer server, CancellationToken cancellationToken)
    {
        try
        {
            var info = await new ExplicitServerProbe(seams.ProbeTransport, seams.ProbeTime)
                .GetInfoAsync(server.Endpoint, server.Password, cancellationToken).ConfigureAwait(false);
            return info.Version;
        }
        catch (OpenCodeServerException failure) when (failure.InnerException is OpenCodeApiException { Status: (int)HttpStatusCode.NotFound })
        {
            // opencode before 2.0.6 has no info route. It still starts; it only cannot name its version.
            return null;
        }
    }

    private OpenCodeServerConnection ServiceConnection(OpenCodeServer server, ManagedServiceSnapshot snapshot) =>
        new(server, server.RegisteredVersion, new OpenCodeServerServiceOperations(snapshot, seams.Doors));
}
