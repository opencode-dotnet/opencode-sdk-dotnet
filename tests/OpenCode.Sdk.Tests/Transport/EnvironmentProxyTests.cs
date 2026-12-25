#if NET
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Support;
using Testably.Abstractions;

namespace OpenCode.Sdk.Tests.Transport;

/// <summary>
/// Who is asked when the environment names a proxy and no exception. The calls run in a child process, because the runtime reads
/// the proxy once, and this process names loopback in <c>NO_PROXY</c>.
/// </summary>
public sealed class EnvironmentProxyTests
{
    [Test]
    [Timeout(120_000)]
    [Arguments(null, "", "/api/info /api/pty/pty_1/connect")]
    [Arguments("http://opencode.invalid", "http://opencode.invalid/api/info opencode.invalid:80", "")]
    public async Task Only_Another_Machine_Should_Be_Reached_Through_The_Proxy(
        string? endpoint, string proxyIsAsked, string serverIsAsked, CancellationToken cancellationToken)
    {
        await using var proxy = LoopbackHttpServer.Start(static _ => new LoopbackHttpResponse { StatusCode = System.Net.HttpStatusCode.NotFound });
        await using var server = LoopbackHttpServer.Start(static _ => new LoopbackHttpResponse { StatusCode = System.Net.HttpStatusCode.NotFound });
        // Where names of variables are case-sensitive, the runtime reads the lowercase ones first.
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["HTTP_PROXY"] = proxy.Endpoint.AbsoluteUri,
            ["http_proxy"] = proxy.Endpoint.AbsoluteUri,
            ["NO_PROXY"] = null,
            ["no_proxy"] = null,
        };

        var result = await new ServiceFixtureCommand(new RealFileSystem())
            .RunAsync(["call", endpoint ?? server.Endpoint.AbsoluteUri], environment, cancellationToken);

        await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.StandardError);
        await Assert.That(string.Join(' ', proxy.RequestPaths)).IsEqualTo(proxyIsAsked);
        await Assert.That(string.Join(' ', server.RequestPaths)).IsEqualTo(serverIsAsked);
    }
}
#endif
