using OpenCode.Playground.OwnTools;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
try
{
    // A private server on your normal opencode data. It stops when this block ends.
    await using var server = await OpenCodeServer.StartAsync(cancellationToken: deadline.Token);
    using var client = server.CreateClient();

    // This program serves the tool over a connection that it opens itself, so it listens on no port.
    await using var tools = client.Experimental.ConnectClientMcp(new ClientMcpOptions { Name = "shop", Tools = [Orders.Tool] });

    // The agent of this session may use the shop's tools and nothing else: no files, no commands.
    var created = await client.Sessions.CreateSessionAsync(new SessionCreateRequest
    {
        Title = "OpenCode playground: OwnTools",
        Permissions = new[]
        {
            new PermissionRule { Action = "*", Resource = "*", Effect = PermissionEffect.Deny },
            new PermissionRule { Action = "shop_*", Resource = "*", Effect = PermissionEffect.Allow },
        },
    }, cancellationToken: deadline.Token);
    var id = created.Session.Id;

    // The agent sees the tool as <client name>_<tool name>. The server takes it over a little later and sends no
    // event for it, so ask until the session has it.
    var toolName = $"shop_{Orders.Tool.Name}";
    while (!(await client.Experimental.GetSessionContextUsageAsync(id, cancellationToken: deadline.Token))
        .SessionContextUsage.Prompt.Tools.Any(tool => tool.Label == toolName))
    {
        await Task.Delay(TimeSpan.FromMilliseconds(250), deadline.Token);
    }
    Console.WriteLine($"The agent can now call {toolName}.");

    var model = (await client.LanguageModels.WaitForDefaultAsync(cancellationToken: deadline.Token)).Default;
    if (model is null)
    {
        await Console.Error.WriteLineAsync("opencode has no default model. Set one up so that `opencode run \"hello\"` answers, then run this again.");
        return 1;
    }

    Console.WriteLine($"model: {model.ProviderId}/{model.Id} (the provider sees the orders that the tool returns)");
    var session = client.Sessions.GetSessionClient(id);
    await session.PromptAsync(new SessionPromptRequest
    {
        Text = "Which orders are more than three days late? Write one friendly sentence to each of those customers.",
    }, cancellationToken: deadline.Token);
    await client.Experimental.WaitForSessionAsync(id, cancellationToken: deadline.Token);

    // The newest message comes first. A turn has one message for each step, and the last step holds the answer.
    var answer = (await session.ListMessagesAsync(cancellationToken: deadline.Token)).Messages.OfType<SessionMessageAssistant>().First();
    if (answer.Error is { } error)
    {
        await Console.Error.WriteLineAsync($"The model turn failed: {error.Message}");
        return 1;
    }

    Console.WriteLine(string.Concat(answer.Content.OfType<SessionMessageAssistantText>().Select(static part => part.Text)));
    return 0;
}
catch (Exception failure) when (failure is OpenCodeException or OperationCanceledException)
{
    await Console.Error.WriteLineAsync($"OwnTools stopped: {failure.Message}");
    return 1;
}
