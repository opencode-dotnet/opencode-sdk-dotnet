using System.Globalization;
using System.Text;
using Microsoft.Win32.SafeHandles;
using OpenCode.Sdk.Internal;
using OpenCode.Sdk.Tests.Harness;
using OpenCode.Sdk.Tests.Streaming.Support;
using OpenCode.Sdk.Tests.Support;
using Testably.Abstractions;

namespace OpenCode.Sdk.Tests.Hosting.BackgroundService.Contender;

public sealed class ServiceContenderExitDrainTests
{
    private const string ExitCode = "17";
    private const string StderrTail = "storage initialization denied";
    private static readonly TimeSpan DrainWindow = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan BeforeDeadline = TimeSpan.FromTicks(1);

    [Test]
    public async Task Finished_Should_Wait_100_Milliseconds_For_Stderr_After_The_Exit()
    {
        var time = new ManualTimeProvider();
        var pendingRead = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stderr = OpenStderr(pendingRead);
        using var contender = Spawn(stderr, time, out var process);
        Action? closeStderr = null;
        try
        {
            closeStderr = await pendingRead.Task.WaitAsync(HangGuard.Bound);

            // The contender learns the exit itself, with stderr still open and its clock frozen.
            var failure = await LiveReadiness.WaitAsync(
                _ => Task.FromResult(contender.TryGetFailure()),
                static observed => observed is not null,
                "the contender to observe the child's nonzero exit",
                CancellationToken.None);
            var expectedFailure =
                $"The background service contender (pid {contender.ProcessId.ToString(CultureInfo.InvariantCulture)}) "
                + $"exited with code {ExitCode}.\n{StderrTail}";
            await Assert.That(failure?.Message).IsEqualTo(expectedFailure);
            await Assert.That(contender.Finished).IsFalse().Because("exit alone leaves a window to drain stderr");

            time.Advance(DrainWindow - BeforeDeadline);
            await Assert.That(contender.Finished).IsFalse().Because("stderr stays open just before the 100 ms drain deadline");
            time.Advance(BeforeDeadline);
            await Assert.That(contender.Finished).IsTrue()
                .Because("the 100 ms drain deadline finishes the exited contender while stderr is open");

            await Assert.That(contender.TryGetFailure()?.Message).IsEqualTo(expectedFailure);
        }
        finally
        {
            closeStderr?.Invoke();
            await EndChildAsync(contender, process);
            // Release a pending backoff poll after the contender has observed the exit.
            time.Advance(TimeSpan.FromSeconds(1));
        }
    }

    private static ControlledReadStream OpenStderr(TaskCompletionSource<Action> pendingRead)
    {
        var tail = Encoding.UTF8.GetBytes(StderrTail);
        var sent = false;
        return new ControlledReadStream((buffer, _) =>
        {
            if (sent)
            {
                // Allow the contender's read continuation to run inline when the test delivers EOF.
                var eof = new TaskCompletionSource<int>();
                pendingRead.SetResult(() => eof.TrySetResult(0));
                return eof.Task;
            }

            tail.AsMemory().CopyTo(buffer);
            sent = true;
            return Task.FromResult(tail.Length);
        });
    }

    private static ServiceContender Spawn(Stream stderr, ManualTimeProvider time, out SafeProcessHandle? process)
    {
        if (OperatingSystem.IsWindows())
        {
            var fixture = new ServiceFixtureCommand(new RealFileSystem()).Resolve();
            var command = WindowsCommandLine.For(
                new ResolvedExecutable(fixture[0], fixture[0], IsBatchScript: false), [fixture[1], "exit-code", ExitCode], []);
            var child = new WindowsSpawn().Spawn(new WindowsSpawnRequest
            {
                ApplicationPath = command.ApplicationPath,
                CommandLine = command.CommandLine,
                Detached = true,
            });
            process = child.Process;
            return new ServiceContender(child.ProcessId, stderr, process, redact: null, time);
        }

        // The fixture's exit-code mode is Windows-only. Spawn the shell directly so the
        // contender can reap it and read its status without a managed Process racing to reap it.
        var posix = new PosixSpawn().Spawn(new PosixSpawnRequest
        {
            ExecutablePath = "/bin/sh",
            Arguments = ["-c", "exit " + ExitCode],
            Environment = LauncherSeams.ForCurrentProcess().HostEnvironment,
            StandardInput = ChildStreamRoute.Null,
            StandardOutput = ChildStreamRoute.Null,
            StandardError = ChildStreamRoute.Null,
        });
        process = null;
        return new ServiceContender(posix.ProcessId, stderr, process, redact: null, time);
    }

    private static async Task EndChildAsync(ServiceContender contender, SafeProcessHandle? process)
    {
        if (process is not null)
        {
            if (contender.TryGetFailure() is null)
            {
                _ = WindowsInterop.TerminateProcess(process, 1);
            }

            // The watch takes the handle for teardown; record the exit before it closes it.
            using var watch = WindowsExitWatch.Start(process);
            Task[] exits = [watch.Exited];
            await Task.WhenAll(exits).WaitAsync(HangGuard.Bound);
            _ = contender.TryGetFailure();
            return;
        }

        if (contender.TryGetFailure() is null)
        {
            ProcessObservation.KillIfRunning(contender.ProcessId);
            _ = await LiveReadiness.WaitAsync(
                _ => Task.FromResult(contender.TryGetFailure() is not null || !ProcessObservation.IsRunning(contender.ProcessId)),
                static reaped => reaped,
                "the contender to reap the child during cleanup",
                CancellationToken.None);
        }
    }
}
