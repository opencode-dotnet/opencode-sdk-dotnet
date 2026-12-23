using System.Text;
using System.Text.Json.Nodes;
using OpenCode.Sdk.Machines;
using OpenCode.Sdk.Models;
using OpenCode.Sdk.Tests.Experimental.Support;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Sessions.Support;
using OpenCode.Sdk.Tests.Support;

namespace OpenCode.Sdk.Tests.Experimental;

[ClassDataSource<SimulatedDriveServerFixture>(Shared = SharedType.PerTestSession)]
[NotInParallel(ParallelConstraintKeys.ServerProcess)]
public sealed class MachineLiveTests(SimulatedDriveServerFixture server)
{
    private const string WriteCallId = "call_write";

    /// <summary>
    /// The agent writes a file on the machine and reads it back. The model repeats what the read tool gave it, so the
    /// content came through the machine and not from the test.
    /// </summary>
    [Test]
    [Timeout(240_000)]
    public async Task An_Agent_Should_Write_And_Read_A_File_Of_A_Machine_Through_The_Real_Server(CancellationToken cancellationToken)
    {
        var name = "archive-" + Guid.NewGuid().ToString("N")[..8];
        var content = "stored-" + Guid.NewGuid().ToString("N");
        using var client = server.CreateClient();
        var added = await client.Experimental.AddMachineAsync(
            new ExperimentalMachineAddRequest { Name = name, Reach = [new MachineReach { Url = server.Endpoint.AbsoluteUri }] }, cancellationToken: cancellationToken);
        var files = new MemoryFiles();
        var options = new MachineOptions { Files = files };
        var joined = await OpenCodeMachine.JoinAsync(added.MachineAdd.Join, options, cancellationToken);
        await Assert.That(joined.Name).IsEqualTo(name);
        await joined.DisposeAsync();

        await using var machine = await OpenCodeMachine.ConnectAsync(new MachinePairing(joined.Pairing.Secret), options, cancellationToken);
        var scenario = await OwnedToolScenario.CreateAsync(server, "machine-live", cancellationToken);
        await scenario.RunAsync(async () =>
        {
            var sessionId = scenario.SessionId;
            _ = await scenario.Session.PromptAsync(new SessionPromptRequest { Text = "use the machine" }, cancellationToken: cancellationToken);
            await scenario.ScriptToolCallAsync(await scenario.WaitForModelRequestAsync(), WriteCallId, "write",
                new JsonObject { ["path"] = $"{name}:/note.txt", ["content"] = content });
            await scenario.ScriptToolCallAsync(await scenario.WaitForModelRequestAsync(), OwnedToolScenario.ReadCallId, "read",
                new JsonObject { ["path"] = $"{name}:/note.txt" });
            await AllowReadAsync(scenario, cancellationToken);

            var last = await scenario.WaitForModelRequestAsync();
            var answer = OwnedToolScenario.RequireToolResult(last, OwnedToolScenario.ReadCallId);
            await scenario.ScriptFinalTextAsync(last, answer);
            using var barrier = SessionEventProbe.Barrier(cancellationToken);
            var text = await scenario.Probe.WaitForAsync<SessionTextEnded>(
                ended => ended.Data.SessionId == sessionId, "session.text.ended", barrier.Token);
            _ = await scenario.Probe.WaitForAsync<SessionExecutionSucceeded>(
                succeeded => succeeded.Data.SessionId == sessionId, "session.execution.succeeded", barrier.Token);
            scenario.MarkTerminal();

            await Assert.That(text.Data.Text).Contains(content);
        });

        await Assert.That(Encoding.UTF8.GetString(files.Files["/note.txt"])).IsEqualTo(content);
        _ = await client.Experimental.RemoveMachineAsync(name, cancellationToken: cancellationToken);
        _ = await Assert.That(machine.Completion.WaitAsync(HangGuard.Bound, cancellationToken)).Throws<OpenCodeTransportException>();
    }

    /// <summary>The scenario's agent asks before it reads.</summary>
    private static async Task AllowReadAsync(OwnedToolScenario scenario, CancellationToken cancellationToken)
    {
        using var barrier = SessionEventProbe.Barrier(cancellationToken);
        var asked = await scenario.Probe.WaitForAsync<PermissionAsked>(
            asked => asked.Data.SessionId == scenario.SessionId && asked.Data.Source?.Id == OwnedToolScenario.ReadCallId, "permission.asked for the read", barrier.Token);
        _ = await scenario.Session.ReplyToPermissionAsync(asked.Data.Id, new SessionPermissionReplyRequest { Decision = PermissionReply.Once },
            cancellationToken: cancellationToken);
    }
}
