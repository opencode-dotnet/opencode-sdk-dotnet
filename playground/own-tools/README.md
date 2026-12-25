# OwnTools

Let the agent call a function of your own program. The program has a shop's orders in its memory and asks the agent
which ones are late. The agent calls `find_orders`, your code runs, and the answer comes back:

```text
The agent can now call shop_find_orders.
model: <provider>/<model> (the provider sees the orders that the tool returns)
[your code] find_orders({"minDaysLate":3}) returns A-1002
<the model's sentence to Grace, whose office chair is six days late>
```

It needs a default model: `opencode run "hello"` must answer. With the
[playground prerequisites](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/playground/README.md#prerequisites):

```sh
dotnet run --project "<path-to-clone>/playground/own-tools/OpenCode.Playground.OwnTools"
```

**OpenCode calls this feature experimental,** so it can change without notice. The project file accepts that with
`<NoWarn>$(NoWarn);OPENCODE001</NoWarn>`; without that line the build stops.

- **`Orders.cs`** holds the data and the tool: a name, a description for the model, the arguments as a C# record, and
  the code that runs. To try your own function, change this file.
- **`Program.cs`** connects the tool with `client.Experimental.ConnectClientMcp`. Your program opens the connection,
  so it listens on no port. The tool is there as long as the connection is open.
- **The session's rules** allow the shop's tool and deny everything else, so the agent reads no file and runs no command.
- **What the tool returns goes to the model's provider,** as your prompt does.

The sample uses a project reference. In your own app, install the SDK instead:

```sh
dotnet add package OpenCodeDotNet.Sdk
```

The server uses your normal opencode data: this session lands in your opencode history.
[Client-hosted MCP](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md#client-hosted-mcp)
in the guide has the rest: images, failures, reconnects and browsers.
