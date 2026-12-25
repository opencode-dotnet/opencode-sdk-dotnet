namespace OpenCode.Sdk.ServiceFixture;

/// <summary>Makes one call and opens one terminal at an endpoint that refuses both; the launching test looks at who was asked.</summary>
internal static class CallMode
{
    public static async Task<int> RunAsync(Uri endpoint)
    {
        using var client = new OpenCodeClient(new OpenCodeClientOptions { Endpoint = endpoint });
        foreach (var call in new Func<Task>[] { () => client.Server.GetInfoAsync(), () => client.Ptys.GetPtyClient("pty_1").ConnectAsync() })
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (OpenCodeException exception)
            {
                await Console.Error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            }
        }

        return 0;
    }
}
