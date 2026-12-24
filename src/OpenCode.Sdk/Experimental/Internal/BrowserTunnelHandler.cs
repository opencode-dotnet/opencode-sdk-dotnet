#if !NET
using System.Net;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// Sends requests through the tunnel over a local port for each target. The transport below only knows 127.0.0.1, so
/// redirects and cookies are handled here, by the address that the caller asked for, as <c>SocketsHttpHandler</c> does.
/// </summary>
internal sealed class BrowserTunnelHandler : DelegatingHandler
{
    private const int MaxRedirects = 50;

    private readonly CookieContainer _cookies = new();
    private readonly Dictionary<(string Host, int Port), BrowserTunnelForwarder> _forwarders = [];
    private readonly Func<string, int, CancellationToken, Task<BrowserTunnelStream>> _open;
    private bool _disposed;

    public BrowserTunnelHandler(Func<string, int, CancellationToken, Task<BrowserTunnelStream>> open)
    {
        _open = open;
        InnerHandler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            MaxConnectionsPerServer = int.MaxValue,
            UseCookies = false,
            UseProxy = false,
        };
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var ownCookies = request.Headers.TryGetValues("Cookie", out var values) ? string.Join("; ", values) : string.Empty;
        var redirects = 0;
        while (true)
        {
            var response = await SendOnceAsync(request, ownCookies, cancellationToken).ConfigureAwait(false);
            if (redirects++ == MaxRedirects || NextAddress(request.RequestUri!, response) is not { } next)
            {
                return response;
            }

            if (response.StatusCode is HttpStatusCode.SeeOther
                ? request.Method != HttpMethod.Get && request.Method != HttpMethod.Head
                : request.Method == HttpMethod.Post && (int)response.StatusCode < 303)
            {
                request.Method = HttpMethod.Get;
                request.Content = null;
                request.Headers.TransferEncodingChunked = false;
            }

            request.Headers.Authorization = null;
            request.Headers.ProxyAuthorization = null;
            request.RequestUri = next;
            response.Dispose();
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
        {
            return;
        }

        lock (_forwarders)
        {
            _disposed = true;
            foreach (var forwarder in _forwarders.Values)
            {
                forwarder.Dispose();
            }

            _forwarders.Clear();
        }
    }

    private static Uri? NextAddress(Uri address, HttpResponseMessage response)
    {
        if ((int)response.StatusCode is not (300 or 301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location)
        {
            return null;
        }

        var next = new Uri(address, location);
        if (next.Scheme != Uri.UriSchemeHttps && (next.Scheme != Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps))
        {
            return null;
        }

        return address.Fragment.Length > 0 && next.Fragment.Length is 0 ? new UriBuilder(next) { Fragment = address.Fragment[1..] }.Uri : next;
    }

    private async Task<HttpResponseMessage> SendOnceAsync(HttpRequestMessage request, string ownCookies, CancellationToken cancellationToken)
    {
        var address = request.RequestUri!;
        var host = request.Headers.Host;
        var forwarder = Forwarder(address);
        try
        {
            SetCookies(request, string.Join("; ", new[] { ownCookies, _cookies.GetCookieHeader(address) }.Where(static part => part.Length > 0)));
            request.Headers.Host = host ?? new UriBuilder(address) { Host = address.IdnHost }.Uri.Authority;
            request.RequestUri = new UriBuilder(address) { Host = "127.0.0.1", Port = forwarder.Port }.Uri;
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            foreach (var cookie in response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [])
            {
                _ = TryKeepCookie(address, cookie);
            }

            return response;
        }
        catch (HttpRequestException exception) when (forwarder.Refusal is { } refusal)
        {
            throw new HttpRequestException(refusal.Message, new AggregateException(refusal, exception));
        }
        finally
        {
            // A handler above may send the same request again.
            SetCookies(request, ownCookies);
            request.Headers.Host = host;
            request.RequestUri = address;
        }
    }

    private static void SetCookies(HttpRequestMessage request, string cookies)
    {
        _ = request.Headers.Remove("Cookie");
        if (cookies.Length > 0)
        {
            _ = request.Headers.TryAddWithoutValidation("Cookie", cookies);
        }
    }

    /// <summary>Leaves out a cookie that the container refuses, as .NET's own handler does.</summary>
    private bool TryKeepCookie(Uri address, string cookie)
    {
        try
        {
            _cookies.SetCookies(address, cookie);
            return true;
        }
        catch (CookieException)
        {
            return false;
        }
    }

    private BrowserTunnelForwarder Forwarder(Uri address)
    {
        lock (_forwarders)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var target = (Host: address.IdnHost, address.Port);
            if (!_forwarders.TryGetValue(target, out var forwarder) || !forwarder.IsListening)
            {
                forwarder?.Dispose();
                _forwarders[target] = forwarder = new BrowserTunnelForwarder(token => _open(target.Host, target.Port, token));
            }

            return forwarder;
        }
    }
}
#endif
