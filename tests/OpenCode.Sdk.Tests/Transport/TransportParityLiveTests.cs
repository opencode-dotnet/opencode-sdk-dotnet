using System.Net;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Harness;

namespace OpenCode.Sdk.Tests.Transport;

/// <summary>
/// The pinned server's HTTP/1.1 <c>Keep-Alive</c> hint as a tripwire. The hint does not set
/// <see cref="TransportPolicy.ConnectionIdleMilliseconds"/>, the SDK's own idle cap on its owned
/// transport; a pin refresh that changes the hint fails here and asks for a review of that cap
/// against the new value, instead of the change passing unnoticed.
/// </summary>
[ClassDataSource<PinnedOpenCodeServerFixture>(Shared = SharedType.PerTestSession)]
[NotInParallel(ParallelConstraintKeys.ServerProcess)]
public sealed class TransportParityLiveTests(PinnedOpenCodeServerFixture server)
{
    [Test]
    [Timeout(60_000)]
    public async Task Pinned_Server_Should_Advertise_The_Keep_Alive_Hint_The_Idle_Cap_Is_Reviewed_Against(CancellationToken cancellationToken)
    {
        using var http = TransportPolicy.CreateOwnedHttpClient(server.Endpoint);

        // The request carries no credential, so the hint below is read from the response this
        // fixture's server gives an uncredentialed request; the status assertion names that response.
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(server.Endpoint, "/api/info"));
        using var response = await http.SendAsync(request, cancellationToken);
        var hint = response.Headers.TryGetValues("Keep-Alive", out var values) ? string.Join(", ", values) : null;

        if (server.IsExternal)
        {
            // The fixture does not configure an operator-supplied server, so whether it enforces a
            // credential is the operator's choice: a refusal or an answer.
            await Assert.That(response.StatusCode).IsIn(HttpStatusCode.Unauthorized, HttpStatusCode.OK);
        }
        else
        {
            await Assert.That(server.Server.Password).IsNotNull()
                .Because("the launcher starts every owned server under a generated OPENCODE_PASSWORD");
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized)
                .Because("an owned server holds a credential, so it refuses a request that carries none");
        }

        await Assert.That(hint).IsEqualTo("timeout=60")
            .Because("the pinned server's HTTP/1.1 Keep-Alive hint changed; review TransportPolicy.ConnectionIdleMilliseconds against it");
    }
}
