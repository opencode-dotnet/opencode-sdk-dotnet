// The consumer leg's HQ check. HQ renders only over its live connection, so a plain GET of its page
// carries no board; this reads the rendered page through headless Chrome's DevTools protocol until
// the page's text contains the marker, or fails with the text it saw.
// Usage: dotnet run --file .github/scripts/hq-sentinel/Program.cs -- <devtools-port> <url> <marker> <timeout-ms>
#:property TargetFramework=$(LatestTargetFramework)

using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var (port, url, marker, timeout) = (args[0], args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture));
var started = Stopwatch.GetTimestamp();
var text = string.Empty;
var next = 0;
// One deadline over every step, a socket or reply that never comes included.
using var deadline = new CancellationTokenSource(timeout);
using var http = new HttpClient();
using var socket = new ClientWebSocket();
try
{
    var targets = JsonNode.Parse(await http.GetStringAsync(new Uri($"http://127.0.0.1:{port}/json/list"), deadline.Token).ConfigureAwait(false))!.AsArray();
    var page = targets.FirstOrDefault(static target => (string?)target!["type"] == "page")
        ?? throw new InvalidOperationException("Chrome exposes no page target.");
    await socket.ConnectAsync(new Uri((string)page["webSocketDebuggerUrl"]!), deadline.Token).ConfigureAwait(false);

    _ = await SendAsync("Page.navigate", new JsonObject { ["url"] = url }).ConfigureAwait(false);
    while (true)
    {
        var reply = await SendAsync("Runtime.evaluate", new JsonObject
        {
            ["expression"] = "document.body ? document.body.innerText : ''",
            ["returnByValue"] = true,
        }).ConfigureAwait(false);
        text = (string?)reply["result"]?["result"]?["value"] ?? string.Empty;
        if (text.Contains(marker, StringComparison.Ordinal))
        {
            Console.WriteLine($"HQ shows {marker} after {Stopwatch.GetElapsedTime(started).TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture)} ms.");
            return 0;
        }

        await Task.Delay(250, deadline.Token).ConfigureAwait(false);
    }
}
catch (OperationCanceledException) when (deadline.IsCancellationRequested)
{
    await Console.Error.WriteLineAsync($"HQ never showed {marker} within {args[3]} ms. Its page read: {text[..Math.Min(text.Length, 500)]}").ConfigureAwait(false);
    return 1;
}
catch (Exception failure) when (failure is HttpRequestException or WebSocketException or JsonException or InvalidOperationException)
{
    await Console.Error.WriteLineAsync($"The HQ check could not read the page: {failure.Message}").ConfigureAwait(false);
    return 1;
}

// One command is in flight at a time, so a reply is matched to it by id; events carry no id.
async Task<JsonNode> SendAsync(string method, JsonObject parameters)
{
    var id = ++next;
    var command = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters };
    await socket.SendAsync(Encoding.UTF8.GetBytes(command.ToJsonString()), WebSocketMessageType.Text, endOfMessage: true, deadline.Token).ConfigureAwait(false);
    while (true)
    {
        var message = WebSocketStream.CreateReadableMessageStream(socket);
        await using var disposal = message.ConfigureAwait(false);
        var reply = await JsonNode.ParseAsync(message, cancellationToken: deadline.Token).ConfigureAwait(false);
        if ((int?)reply!["id"] == id)
        {
            return reply;
        }
    }
}
