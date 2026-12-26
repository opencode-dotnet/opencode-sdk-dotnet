using System.Text.Json.Nodes;
using System.Threading.Channels;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Machines.Internal.Link;
using OpenCode.Sdk.Machines.Tests.Support;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Machines.Tests;

public sealed class OpenCodeMachineTests
{
    private const string Text = "bmV3";

    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    [Test]
    public async Task JoinAsync_Should_Introduce_The_Machine_And_Keep_What_Connects_It_Again()
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new RecordingFiles());

        var hello = await server.NextAsync();
        await Assert.That(machine.Name).IsEqualTo("gpu");
        await Assert.That(hello["type"]!.GetValue<string>()).IsEqualTo("hello");
        await Assert.That(hello["protocol"]!.GetValue<int>()).IsEqualTo(3);
        await Assert.That(hello["home"]!.GetValue<string>()).IsEqualTo("/");
        await Assert.That(new MachinePairing(machine.Pairing.Secret).Secret).IsEqualTo(machine.Pairing.Secret);
        await Assert.That(machine.Pairing.ToString()).IsEqualTo(nameof(MachinePairing));
    }

    /// <summary>opencode's CLI writes the whole link into the join string, its API the address that the caller gave.</summary>
    [Test]
    [Arguments("http://127.0.0.1:4096", "ws://127.0.0.1:4096/api/experimental/machine/link")]
    [Arguments("https://server.test/proxy/", "wss://server.test/proxy/api/experimental/machine/link")]
    [Arguments("wss://server.test/api/experimental/machine/link", "wss://server.test/api/experimental/machine/link")]
    public async Task JoinAsync_Should_Find_The_Link_Of_An_Address(string address, string link)
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new RecordingFiles(), address);

        await Assert.That(server.Link!.AbsoluteUri).IsEqualTo(link);
    }

    [Test]
    public async Task JoinAsync_Should_Refuse_Other_Text_Without_Repeating_It()
    {
        var refusal = await Assert.That(async () => _ = await OpenCodeMachine.JoinAsync("ocjoin_secret", new MachineOptions { Files = new RecordingFiles() }))
            .Throws<ArgumentException>();

        await Assert.That(refusal!.ToString()).DoesNotContain("ocjoin_secret");
    }

    /// <summary>As every other door of the SDK: a caller that compares tokens finds its own.</summary>
    [Test]
    [Arguments("upgrade")]
    [Arguments("handshake")]
    public async Task JoinAsync_Should_Name_The_Callers_Token_When_It_Is_Canceled(string stallsAt)
    {
        using var caller = new CancellationTokenSource();
        using var server = await MachinePeer.CreateAsync(stallsAt);
        var joining = server.JoinAsync(new RecordingFiles(), cancellationToken: caller.Token);
        _ = await server.Stalled.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);
        await caller.CancelOnWorkerAsync();

        var canceled = await Assert.That(joining.WaitAsync(HangGuard)).Throws<OperationCanceledException>();
        await Assert.That(canceled!.CancellationToken == caller.Token).IsTrue();
    }

    /// <summary>
    /// The server pairs the machine before its last message, so a loss there spends the join string. It lets the same key
    /// in again (upstream <c>machine-link.test.ts</c>, "whose welcome was lost after pairing"). A paired machine loses nothing.
    /// </summary>
    [Test]
    [Arguments(false, 2)]
    [Arguments(true, 1)]
    public async Task JoinAsync_Should_Come_Back_Once_When_The_Welcome_Was_Lost(bool isPaired, int connections)
    {
        using var lost = await MachinePeer.CreateAsync(stallsAt: "welcome");
        using var again = await MachinePeer.CreateAsync();

        if (isPaired)
        {
            _ = await Assert.That(async () => _ = await lost.JoinAsync(new RecordingFiles(), isPaired: true, next: again)).Throws<OpenCodeTransportException>();
        }
        else
        {
            await using var machine = await lost.JoinAsync(new RecordingFiles(), next: again);
            await Assert.That(machine.Name).IsEqualTo("gpu");
        }

        await Assert.That(lost.Connections).IsEqualTo(connections);
    }

    [Test]
    [Arguments("stat", RecordingFiles.File, """{"type":"file","size":22,"mtimeMs":1767225600000}""")]
    [Arguments("stat", RecordingFiles.Folder, """{"type":"directory","size":0,"mtimeMs":0}""")]
    [Arguments("list", RecordingFiles.Folder, """[{"name":"note.txt","type":"file"},{"name":"old","type":"directory"}]""")]
    [Arguments("read", RecordingFiles.File, """{"info":{"type":"file","size":22,"mtimeMs":1767225600000},"bytes":"SGVsbG8gZnJvbSB0aGUgYXJjaGl2ZQ=="}""")]
    public async Task Files_Should_Be_Described_Listed_And_Read(string call, string path, string result)
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new RecordingFiles());
        _ = await server.NextAsync();

        var answer = await server.CallAsync(call, path);

        await Assert.That(answer["req"]!.GetValue<int>()).IsEqualTo(7);
        await Assert.That(answer["result"]!.ToJsonString()).IsEqualTo(result);
    }

    [Test]
    [Arguments(6, 4, "ZnJvbQ==")]
    [Arguments(18, 100, "aGl2ZQ==")]
    [Arguments(22, 100, "")]
    public async Task Read_Should_Return_The_Piece_That_Was_Asked_For(int offset, int length, string bytes)
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new RecordingFiles());
        _ = await server.NextAsync();

        var answer = await server.CallAsync("read", RecordingFiles.File, new KeyValuePair<string, JsonNode?>("range", new JsonObject { ["offset"] = offset, ["length"] = length }));

        await Assert.That(answer["result"]!["bytes"]!.GetValue<string>()).IsEqualTo(bytes);
    }

    /// <summary>With "not found" instead of "wrong kind" the agent could not list any folder.</summary>
    [Test]
    [Arguments("read", RecordingFiles.Folder, "wrong_kind", "directory")]
    [Arguments("list", RecordingFiles.File, "wrong_kind", "file")]
    [Arguments("stat", "/missing", "not_found", null)]
    public async Task Files_Should_Say_What_A_Path_Is_Instead(string call, string path, string kind, string? actual)
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new RecordingFiles());
        _ = await server.NextAsync();

        var error = (await server.CallAsync(call, path))["error"]!;

        await Assert.That(error["kind"]!.GetValue<string>()).IsEqualTo(kind);
        await Assert.That(error["actual"]?.GetValue<string>()).IsEqualTo(actual);
    }

    [Test]
    public async Task Changes_Should_Reach_The_Application_With_Their_Path_As_It_Was_Sent()
    {
        var files = new RecordingFiles();
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(files);
        _ = await server.NextAsync();

        foreach (var (call, path, more) in new (string, string, KeyValuePair<string, JsonNode?>[])[]
        {
            ("write", "/a/../b.txt", [new("bytes", Text)]), ("append", "/b.txt", [new("bytes", Text)]),
            ("move", "/b.txt", [new("to", "/c.txt")]), ("mkdir", "/d", []), ("remove", "/d", []),
        })
        {
            var answer = await server.CallAsync(call, path, more);
            await Assert.That(answer["ok"]!.GetValue<bool>()).IsTrue();
            await Assert.That(answer["result"]).IsNull();
        }

        await Assert.That(files.Changes).IsEquivalentTo(
            ["write /a/../b.txt new", "append /b.txt new", "move /b.txt /c.txt", "create /d", "delete /d"], CollectionOrdering.Matching);
    }

    /// <summary>A store that only reads must not have to say so.</summary>
    [Test]
    [Arguments("write")]
    [Arguments("append")]
    [Arguments("move")]
    [Arguments("mkdir")]
    [Arguments("remove")]
    public async Task Changes_Should_Be_Refused_Unless_The_Application_Allows_Them(string call)
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(MachineFiles.From(new Microsoft.Extensions.FileProviders.NullFileProvider()));
        _ = await server.NextAsync();

        var error = (await server.CallAsync(call, "/note.txt", new("bytes", Text), new("to", "/other.txt")))["error"]!;

        await Assert.That(error["kind"]!.GetValue<string>()).IsEqualTo("failed");
        await Assert.That(error["message"]!.GetValue<string>()).IsEqualTo("This machine lends its files for reading only.");
    }

    [Test]
    [Arguments("""{"type":"start","id":"p1","argv":["ls"],"cwd":"/","env":{},"stdin":false,"outputFile":"/x"}""", "failed")]
    [Arguments("""{"type":"stdin","id":"p1","req":3,"data":null}""", "stdin")]
    [Arguments("""{"type":"peer-connect","req":3,"link":"a","key":"b"}""", "peer")]
    [Arguments("""{"type":"update","req":3,"version":"1.0.0"}""", "update")]
    public async Task Other_Requests_Should_Get_A_Refusal_That_Explains_Itself(string request, string type)
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new RecordingFiles());
        _ = await server.NextAsync();
        server.Send(JsonNode.Parse(request)!.AsObject());

        var answer = await server.NextAsync();

        await Assert.That(answer["type"]!.GetValue<string>()).IsEqualTo(type);
        await Assert.That(answer["message"]!.GetValue<string>()).StartsWith("This machine ");
        await Assert.That((answer["ok"] ?? answer["request"])!.ToJsonString()).IsEqualTo(type is "failed" ? "\"start\"" : "false");
    }

    [Test]
    public async Task Completion_Should_Fail_When_The_Server_Closes()
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new RecordingFiles());
        server.Close();

        _ = await Assert.That(machine.Completion.WaitAsync(HangGuard)).Throws<OpenCodeTransportException>();
        await Assert.That(server.Disposed.Reader.TryPeek(out _)).IsTrue();
    }

    [Test]
    public async Task Completion_Should_Succeed_When_The_Application_Closes()
    {
        using var server = await MachinePeer.CreateAsync();
        var machine = await server.JoinAsync(new RecordingFiles());
        await machine.DisposeAsync().AsTask().WaitAsync(HangGuard);

        await machine.Completion.WaitAsync(HangGuard);
    }

    /// <summary>An application joins again when this ends, and the server may then ask for the same path.</summary>
    [Test]
    public async Task Completion_Should_Wait_For_A_Change_That_The_End_Of_The_Connection_Does_Not_Interrupt()
    {
        var release = Channel.CreateUnbounded<bool>();
        var files = new RecordingFiles { Gate = release };
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(files);
        server.Send(new JsonObject { ["type"] = "fs", ["req"] = 7, ["call"] = "write", ["path"] = "/b.txt", ["bytes"] = Text });
        _ = await files.Entered.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);
        server.Close();
        _ = await server.Disposed.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);

        await Assert.That(machine.Completion.IsCompleted).IsFalse();
        _ = release.Writer.TryWrite(true);

        _ = await Assert.That(machine.Completion.WaitAsync(HangGuard)).Throws<OpenCodeTransportException>();
        await Assert.That(files.Changes).IsEquivalentTo(["write /b.txt new"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DisposeAsync_Should_Interrupt_A_Change_That_Hangs()
    {
        var files = new RecordingFiles { Gate = Channel.CreateUnbounded<bool>() };
        using var server = await MachinePeer.CreateAsync();
        var machine = await server.JoinAsync(files);
        server.Send(new JsonObject { ["type"] = "fs", ["req"] = 7, ["call"] = "write", ["path"] = "/b.txt", ["bytes"] = Text });
        _ = await files.Entered.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);

        await machine.DisposeAsync().AsTask().WaitAsync(HangGuard);

        // It ends only after the write, which nothing but its token could end.
        await Assert.That(machine.Completion.IsCompleted).IsTrue();
        await Assert.That(files.Changes).IsEmpty();
    }

    /// <summary>The server had gone before the application closed the machine, which only a running change delayed.</summary>
    [Test]
    public async Task Completion_Should_Fail_When_The_Application_Closes_After_The_Server()
    {
        var files = new RecordingFiles { Gate = Channel.CreateUnbounded<bool>() };
        using var server = await MachinePeer.CreateAsync();
        var machine = await server.JoinAsync(files);
        server.Send(new JsonObject { ["type"] = "fs", ["req"] = 7, ["call"] = "write", ["path"] = "/b.txt", ["bytes"] = Text });
        _ = await files.Entered.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);
        server.Close();
        _ = await server.Disposed.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);

        await machine.DisposeAsync().AsTask().WaitAsync(HangGuard);

        _ = await Assert.That(machine.Completion.WaitAsync(HangGuard)).Throws<OpenCodeTransportException>().WithMessageContaining("1008", StringComparison.Ordinal);
    }

    /// <summary>A store that opens its file for writing empties it before it looks at its token, as <c>File.Create</c> does.</summary>
    [Test]
    public async Task DisposeAsync_Should_Start_No_Change()
    {
        using var files = new EmptyingFiles();
        using var server = await MachinePeer.CreateAsync();
        var machine = await server.JoinAsync(files);
        _ = await server.NextAsync();
        server.Send(new JsonObject { ["type"] = "fs", ["req"] = 1, ["call"] = "write", ["path"] = EmptyingFiles.Slow, ["bytes"] = Text });
        _ = await files.Entered.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);

        var closing = machine.DisposeAsync().AsTask();
        _ = await files.Canceled.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);
        var answer = await server.CallAsync("write", "/b.txt", new KeyValuePair<string, JsonNode?>("bytes", Text));
        files.Release.Set();
        await closing.WaitAsync(HangGuard);

        await Assert.That(answer["error"]!["kind"]!.GetValue<string>()).IsEqualTo("failed");
        await Assert.That(files.Content).IsEqualTo("old");
    }

    /// <summary>The first piece of a write arrives, then the connection breaks or a frame is not authentic.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Write_That_Did_Not_Arrive_Whole_Should_Not_Reach_The_Application(bool broken)
    {
        var files = new RecordingFiles();
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(files);
        server.SendFirstPiece(new JsonObject { ["type"] = "fs", ["req"] = 7, ["call"] = "write", ["path"] = "/b.txt", ["bytes"] = new string('A', 100_000) });
        if (broken)
        {
            server.SendRaw(new byte[100]);
        }
        else
        {
            server.Close();
        }

        _ = await Assert.That(machine.Completion.WaitAsync(HangGuard)).Throws<OpenCodeTransportException>();
        await Assert.That(files.Changes).IsEmpty();
        await Assert.That(files.Entered.Reader.TryPeek(out _)).IsFalse();
    }

    [Test]
    public async Task A_Frame_That_Is_Too_Long_Should_End_The_Machine()
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new RecordingFiles());
        server.SendRaw(new byte[65_536]);

        _ = await Assert.That(machine.Completion.WaitAsync(HangGuard)).Throws<OpenCodeTransportException>().WithMessageContaining("too long", StringComparison.Ordinal);
    }

    /// <summary>As upstream: a message that is not in the protocol ends the link instead of leaving the server to wait.</summary>
    [Test]
    [Arguments("""{"type":"bogus","req":3}""")]
    [Arguments("""{"type":"fs","req":-1,"call":"stat","path":"/"}""")]
    [Arguments("""{"type":"fs","req":3,"call":"truncate","path":"/"}""")]
    [Arguments("""{"type":"fs","req":3,"call":"stat","path":null}""")]
    [Arguments("""{"type":"fs","req":3,"call":"move","from":"/a","to":null}""")]
    [Arguments("""{"type":"start"}""")]
    [Arguments("""{"type":"stdin","id":"p1"}""")]
    [Arguments("""{"type":"fs","req":3,"call":"read","path":"/","range":{"offset":-1,"length":1}}""")]
    [Arguments("""{"type":"fs","req":3,"call":"read","path":"/docs/note.txt","range":null}""")]
    [Arguments("""{"type":"fs","req":3,"call":"read","path":"/docs/note.txt","range":[]}""")]
    [Arguments("""{"type":"fs","req":3,"call":"write","path":"/b.txt","bytes":"%"}""")]
    public async Task A_Message_Outside_The_Protocol_Should_End_The_Machine(string message)
    {
        var files = new RecordingFiles();
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(files);
        server.Send(JsonNode.Parse(message)!.AsObject());

        _ = await Assert.That(machine.Completion.WaitAsync(HangGuard)).Throws<OpenCodeTransportException>();
        await Assert.That(files.Changes).IsEmpty();
    }

    /// <summary>Answers of more than one frame go out while others are ready; mixed frames would not decrypt or not parse.</summary>
    [Test]
    public async Task Answers_That_Are_Ready_Together_Should_Not_Mix()
    {
        const int calls = 20;
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new LargeFiles());
        _ = await server.NextAsync();
        for (var number = 0; number < calls; number++)
        {
            server.Send(new JsonObject { ["type"] = "fs", ["req"] = number, ["call"] = "read", ["path"] = "/large" });
        }

        var answered = new List<int>();
        for (var number = 0; number < calls; number++)
        {
            var answer = await server.NextAsync();
            answered.Add(answer["req"]!.GetValue<int>());
            await Assert.That(answer["result"]!["bytes"]!.GetValue<string>().Length).IsEqualTo(LargeFiles.EncodedSize);
        }

        await Assert.That(answered.Order()).IsEquivalentTo(Enumerable.Range(0, calls), CollectionOrdering.Matching);
    }

    /// <summary>
    /// The connection takes nothing for a while. Writes are not limited, and each one here waits for the one before, so the
    /// reads have had time enough to go on. A read whose answer waits still holds its file, and there are eight places.
    /// </summary>
    [Test]
    public async Task Reads_Should_Keep_Their_Place_Until_Their_Answer_Is_Sent()
    {
        const int calls = 64;
        var files = new LargeFiles();
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(files);
        _ = await server.NextAsync();
        var gate = Channel.CreateUnbounded<bool>();
        server.SendGate = gate;
        for (var number = 0; number < calls; number++)
        {
            server.Send(new JsonObject { ["type"] = "fs", ["req"] = number, ["call"] = "read", ["path"] = "/large" });
        }

        for (var number = calls; number < calls * 2; number++)
        {
            server.Send(new JsonObject { ["type"] = "fs", ["req"] = number, ["call"] = "write", ["path"] = "/large", ["bytes"] = Text });
            _ = await files.Entered.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);
        }

        var opened = files.Opened;
        _ = gate.Writer.TryComplete();
        for (var number = 0; number < calls * 2; number++)
        {
            _ = await server.NextAsync();
        }

        await Assert.That(opened).IsLessThanOrEqualTo(8);
        await Assert.That(files.Opened).IsEqualTo(calls);
    }

    /// <summary>A store can list without end, so the list is measured while it grows.</summary>
    [Test]
    public async Task A_List_That_Is_Too_Long_Should_Not_Be_Collected()
    {
        var files = new LargeFiles();
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(files);
        _ = await server.NextAsync();

        var answer = await server.CallAsync("list", LargeFiles.Folder);

        await Assert.That(answer["error"]!["kind"]!.GetValue<string>()).IsEqualTo("failed");
        await Assert.That(files.Listed).IsLessThanOrEqualTo(LinkFrame.MaxMessageSize / LargeFiles.NameLength);
    }

    /// <summary>A send can fail in a way that the socket's core does not know. The machine must still end, and let its owner go.</summary>
    [Test]
    public async Task DisposeAsync_Should_End_After_A_Send_Failed_Unexpectedly()
    {
        using var server = await MachinePeer.CreateAsync();
        var machine = await server.JoinAsync(new RecordingFiles());
        _ = await server.NextAsync();
        server.RefusesSends = true;
        server.Send(new JsonObject { ["type"] = "fs", ["req"] = 3, ["call"] = "stat", ["path"] = "/" });

        _ = await Assert.That(machine.Completion.WaitAsync(HangGuard)).Throws<OpenCodeTransportException>();
        await machine.DisposeAsync().AsTask().WaitAsync(HangGuard);
    }

    /// <summary>The store does not answer, and the server asks on: 320 MiB at 64 KiB for each call are 5,120 calls.</summary>
    [Test]
    public async Task Calls_Without_End_Should_End_The_Machine()
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new LargeFiles { Hangs = true });
        for (var number = 0; number <= 5_120; number++)
        {
            server.Send(new JsonObject { ["type"] = "fs", ["req"] = number, ["call"] = "read", ["path"] = "/large" });
        }

        _ = await Assert.That(machine.Completion.WaitAsync(HangGuard)).Throws<OpenCodeTransportException>().WithMessageContaining("more at once", StringComparison.Ordinal);
    }

    /// <summary>
    /// The end interrupts a read, which runs the application's own code. Its error must not hide why the connection ended.
    /// </summary>
    [Test]
    public async Task The_End_Should_Interrupt_A_Read_And_Keep_Its_Reason_When_The_Application_Fails()
    {
        using var server = await MachinePeer.CreateAsync();
        var files = new LargeFiles { Hangs = true, Interrupted = static () => throw new InvalidOperationException("The application failed.") };
        var machine = await server.JoinAsync(files);
        server.Send(new JsonObject { ["type"] = "fs", ["req"] = 3, ["call"] = "read", ["path"] = "/large" });
        _ = await files.Entered.Reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(HangGuard);
        server.Close();

        _ = await Assert.That(machine.Completion.WaitAsync(HangGuard)).Throws<OpenCodeTransportException>().WithMessageContaining("1008", StringComparison.Ordinal);
        await machine.DisposeAsync().AsTask().WaitAsync(HangGuard);
    }

    [Test]
    [Arguments("stat")]
    [Arguments("read")]
    public async Task A_Size_That_The_Server_Cannot_Read_Should_Be_An_Error_And_Not_The_End(string call)
    {
        using var server = await MachinePeer.CreateAsync();
        await using var machine = await server.JoinAsync(new LargeFiles { Size = -1 });
        _ = await server.NextAsync();

        var answer = await server.CallAsync(call, "/large");

        await Assert.That(answer["error"]!["kind"]!.GetValue<string>()).IsEqualTo("failed");
        await Assert.That(machine.Completion.IsCompleted).IsFalse();
    }
}
