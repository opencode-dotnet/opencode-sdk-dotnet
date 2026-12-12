namespace OpenCode.Sdk.Tests.Events.Support;

internal sealed class EventStreamRequestRecorder : DelegatingHandler
{
    private readonly Lock _gate = new();
    private readonly List<Uri> _requests = [];

    public EventStreamRequestRecorder() => InnerHandler = new HttpClientHandler { AllowAutoRedirect = false };

    public IReadOnlyList<Uri> Snapshot()
    {
        lock (_gate)
        {
            return [.. _requests];
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Get && request.RequestUri is { AbsolutePath: "/api/event" } uri)
        {
            lock (_gate)
            {
                _requests.Add(uri);
            }
        }

        return base.SendAsync(request, cancellationToken);
    }
}
