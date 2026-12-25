using System.Diagnostics;
using System.Globalization;
#if !NET
using System.Net;
#endif

namespace OpenCode.Sdk.Internal;

/// <summary>
/// The terminal policy: sends the request over the owned or injected client, classifies send
/// failures, and refuses undeclared redirects — a redirect is a protocol invariant no
/// operation can declare, so 3xx is transport's rule rather than any operation table's.
/// Owns the client's lifetime when the pipeline owns the client.
/// Knowledge source: BCL-derived — <see cref="HttpClient"/> send behavior per target runtime.
/// </summary>
internal sealed class TransportPolicy : PipelinePolicy, IDisposable
{
    internal const int ConnectionLifetimeMilliseconds = 120_000;

    /// <summary>
    /// How long an idle pooled connection may wait for reuse: the SDK's current pooled-connection
    /// idle timeout on its owned transport, where the handler honors the setting. It is not derived
    /// from the pinned server's HTTP/1.1 <c>Keep-Alive</c> hint; a live test pins that hint, so a
    /// change to it asks for a review of this value. On .NET Framework the value is applied as
    /// <c>ServicePoint.MaxIdleTime</c>.
    /// </summary>
    internal const int ConnectionIdleMilliseconds = 3_000;

#if !NET
    /// <summary>
    /// How long the settings of the endpoint's <c>ServicePoint</c> count as made. It must stay below
    /// <see cref="ConnectionIdleMilliseconds"/>: the platform drops one that nothing used for that long, and the next has its defaults.
    /// </summary>
    internal const int ServicePointSetMilliseconds = 1_000;
#endif

    private readonly HttpMessageInvoker _httpClient;
    private readonly bool _ownsHttpClient;
#if !NET
    private readonly bool _ownsHttpHandler;
    private readonly TimeProvider _time;
    private long _servicePointSetAt;
#endif

    public TransportPolicy(HttpMessageInvoker httpClient, bool ownsHttpClient, TimeProvider time, bool ownsHttpHandler = true)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(time);

        _httpClient = httpClient;
        _ownsHttpClient = ownsHttpClient;
#if !NET
        _ownsHttpHandler = ownsHttpClient && ownsHttpHandler;
        _time = time;
#endif
    }

#if NET
    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder))]
#endif
    public override async ValueTask ProcessAsync(PipelineMessage message, ReadOnlyMemory<PipelinePolicy> remaining)
    {
        Debug.Assert(remaining.IsEmpty, "The transport is the pipeline's terminal policy.");
#if !NET
        // Two calls at the same time may both set it.
        var servicePointSetAt = 0L;
        if (_ownsHttpHandler && IsServicePointDue())
        {
            servicePointSetAt = _time.GetTimestamp();
            ConfigureDownlevelServicePoint(message.Request.RequestUri!);
        }
#endif
        try
        {
            // The send runs under the network token — the caller's token with the progress
            // window and client lifetime linked over it — while classification keeps their
            // identities apart, so only a window expiry reports as the transport timing out.
            message.Response = await (_httpClient is HttpClient client
                ? client.SendAsync(message.Request, HttpCompletionOption.ResponseHeadersRead, message.NetworkToken)
                : _httpClient.SendAsync(message.Request, message.NetworkToken)).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (message.NetworkToken.IsCancellationRequested)
        {
            // An interrupted connection can fail before it reports the interruption. HttpClient makes a cancellation of it; an invoker does not.
            throw FailureClassification.Map(new OperationCanceledException(exception.Message, exception, message.NetworkToken),
                FailurePhase.Send, message.CancellationToken, message.LifetimeToken);
        }
        catch (Exception exception) when (FailureClassification.Handles(exception, FailurePhase.Send))
        {
            throw FailureClassification.Map(exception, FailurePhase.Send, message.CancellationToken, message.LifetimeToken);
        }

#if !NET
        if (servicePointSetAt is not 0)
        {
            // Finding a service point does not keep it from being dropped, only using it does: a call that never went out does not count.
            Volatile.Write(ref _servicePointSetAt, servicePointSetAt);
        }
#endif
        RefuseRedirectStatus((int)message.Response.StatusCode);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    /// <summary>Owns only a wrapper over the caller's handler; the pipeline remains the only timer.</summary>
    public static HttpClient CreateHttpClient(HttpMessageHandler handler) =>
        new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// Builds the non-redirecting owned transport with endpoint rotation on every runtime. It is no <see cref="HttpClient"/>, whose
    /// own time limit, linked token and task the pipeline does not need: its progress window is the only limit.
    /// </summary>
    public static HttpMessageInvoker CreateOwnedHttpClient(Uri endpoint)
    {
        HttpMessageHandler? handler = null;
        try
        {
            handler = CreateOwnedHttpHandler(endpoint);
            var transport = new HttpMessageInvoker(handler, disposeHandler: true);
            handler = null;
            return transport;
        }
        finally
        {
            handler?.Dispose();
        }
    }

    /// <summary>
    /// Creates the real platform handler, which reaches this machine without the environment's proxy; internal so tests can observe
    /// its sealed policy.
    /// </summary>
    internal static HttpMessageHandler CreateOwnedHttpHandler(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
#if NET
        return CreateOwnedHttpHandler(endpoint, new LoopbackSocketConnector());
#else
        ConfigureDownlevelServicePoint(endpoint);
        return new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = !endpoint.IsLoopback,
        };
#endif
    }

#if NET
    internal static HttpMessageHandler CreateOwnedHttpHandler(Uri endpoint, ILoopbackSocketConnector connector)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = !endpoint.IsLoopback,
            PooledConnectionLifetime = TimeSpan.FromMilliseconds(ConnectionLifetimeMilliseconds),
            PooledConnectionIdleTimeout = TimeSpan.FromMilliseconds(ConnectionIdleMilliseconds),
        };
        if (endpoint.IsLoopback && OperatingSystem.IsWindows())
        {
            handler.ConnectCallback = new LoopbackConnect(connector).ConnectWithoutSynRetransmissionAsync;
        }

        return handler;
    }
#endif

#if !NET
    private bool IsServicePointDue()
    {
        var setAt = Volatile.Read(ref _servicePointSetAt);
        return setAt is 0 || _time.GetElapsedTime(setAt).TotalMilliseconds >= ServicePointSetMilliseconds;
    }

    private static void ConfigureDownlevelServicePoint(Uri endpoint)
    {
        var servicePoint = ServicePointManager.FindServicePoint(endpoint, WebRequest.DefaultWebProxy);
        servicePoint.ConnectionLimit = int.MaxValue;
        servicePoint.ConnectionLeaseTimeout = ConnectionLifetimeMilliseconds;
        servicePoint.MaxIdleTime = ConnectionIdleMilliseconds;
    }
#endif

    private static void RefuseRedirectStatus(int status)
    {
        if (status is >= 300 and < 400)
        {
            throw new OpenCodeTransportException($"The opencode API returned undeclared redirect status {status.ToString(CultureInfo.InvariantCulture)}.");
        }
    }
}
