using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static OpenCode.Sdk.Internal.PosixInterop;
using static OpenCode.Sdk.Internal.WindowsInterop;
using static OpenCode.Sdk.Internal.WindowsPlatform;

namespace OpenCode.Sdk.Internal;

/// <summary>
/// One detached Ensure contender: the pid the spawn reported, finished/failure observation in the
/// shape of the pinned client's <c>close</c>/<c>error</c> events, and the final 8 KiB of stderr.
/// Finished means what the pinned client's <c>exited</c> means: Node's <c>close</c> (the stderr
/// pipe reached end-of-stream and the process exit was observed), or <see cref="StderrDrain"/>
/// after a poll first observed the exit, whichever comes first, so the exit code is known whenever
/// the election reads it. From the spawn on, the contender watches for its exit on a backoff with
/// no parked thread, beside the drain rather than after it — the pipe closes a moment before the
/// process becomes reapable, and a grandchild can hold it open long after — and on Unix it reaps
/// the pid itself, even after disposal, because the host that spawned it is the only one that can.
/// The contender never kills: <see cref="Release"/> stops retention while the drain keeps
/// consuming, and disposal closes only the process handle. Either way a released contender may
/// still win the election it was started for.
/// </summary>
internal sealed class ServiceContender : IServiceContender
{
    /// <summary>The pinned client's <c>stderrLimit</c> (<c>service-contender.ts</c>): 8 KiB.</summary>
    private const int StderrLimit = 8 * 1024;

    /// <summary>What a redacted handoff ticket reads as in diagnostics.</summary>
    private const string RedactedMarker = "[redacted]";

    private static readonly byte[] RedactedMarkerBytes = Encoding.UTF8.GetBytes(RedactedMarker);

    /// <summary>Windows' still-running sentinel for <c>GetExitCodeProcess</c>.</summary>
    private const uint StillActive = 259;

    /// <summary>Windows' <c>STATUS_ILLEGAL_INSTRUCTION</c>, the pinned client's <c>windowsIllegalInstruction</c>.</summary>
    private const uint WindowsIllegalInstruction = 0xC000001D;

    /// <summary><c>SIGILL</c>, signal 4 on Linux and macOS alike (<see cref="PosixSignalNames"/>).</summary>
    private const int PosixIllegalInstruction = 4;

    /// <summary>The pinned client's <c>unsupportedCpuHint</c>, after the SDK's own closing period.</summary>
    private const string UnsupportedCpuHint =
        " If this happens on every start, this CPU may be too old for OpenCode: https://opencode.ai/docs/troubleshooting#illegal-instruction-at-startup";

    /// <summary>Return immediately rather than wait: the observation poll never blocks.</summary>
    private const int WaitNoHang = 1;

    /// <summary>The <c>waitpid</c> errno when the pid is not a live child of this process.</summary>
    private const int NoChild = 10;

    /// <summary>The exit watch's first wait; each miss doubles it up to <see cref="ExitWatchCap"/>.</summary>
    private static readonly TimeSpan ExitWatchStart = TimeSpan.FromMilliseconds(1);

    /// <summary>The exit watch's slowest cadence, the one a long-lived service settles on.</summary>
    private static readonly TimeSpan ExitWatchCap = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The pinned client's <c>stderrDrain</c> (<c>service-contender.ts</c>): how long an exited
    /// contender's stderr may stay open before it counts as finished anyway, because a process the
    /// server started can inherit the pipe and hold it open long after the server exits.
    /// </summary>
    private static readonly TimeSpan StderrDrain = TimeSpan.FromMilliseconds(100);

    private readonly Lock _gate = new();
    private readonly SafeProcessHandle? _process;
    private readonly TimeProvider _time;
    /// <summary>The handoff ticket's UTF-8 bytes, matched in the raw tail so a cut cannot split a match.</summary>
    private readonly byte[]? _redact;

    /// <summary>
    /// The raw bytes retained: the rendered 8 KiB, plus one ticket length short of it when a ticket
    /// is redacted, so a ticket the 8 KiB edge cuts through is still found whole.
    /// </summary>
    private readonly int _retainLimit;
    private byte[] _tail = [];

    private bool _released;
    private bool _endOfStderr;
    private bool _disposed;
    private Exception? _error;

    /// <summary>How the process ended, once a poll learned it; unknown when another reaper took the pid first.</summary>
    private ChildExitStatus? _exit;

    /// <summary>The clock's timestamp when a poll first learned <see cref="_exit"/>; the stderr drain runs from it.</summary>
    private long _exitObservedAt;

    public ServiceContender(int processId, Stream stderr, SafeProcessHandle? process, string? redact, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(stderr);

        ProcessId = processId;
        _process = process;
        _time = time;
        _redact = string.IsNullOrEmpty(redact) ? null : Encoding.UTF8.GetBytes(redact);
        _retainLimit = StderrLimit + (_redact is null ? 0 : _redact.Length - 1);

        // Hot until the first read suspends: the drain owns no caller, only the pipe, and every
        // fault it can see is folded into the error slot — nothing escapes unobserved.
        _ = ObserveAsync(stderr);
    }

    /// <summary>Gets the spawned pid. For a Windows batch shim this is the cmd.exe host, never the server: the election reads the service pid from the registration.</summary>
    public int ProcessId { get; }

    /// <inheritdoc />
    public bool Finished
    {
        get
        {
            lock (_gate)
            {
                PollExitLocked();
                return _error is not null
                       || (ExitObservedLocked() && (_endOfStderr || _time.GetElapsedTime(_exitObservedAt) >= StderrDrain));
            }
        }
    }

    /// <inheritdoc />
    public bool ExitedZero
    {
        get
        {
            lock (_gate)
            {
                PollExitLocked();
                return _exit?.ExitCode == 0;
            }
        }
    }

    /// <summary>
    /// Gets the retained stderr tail as text: the final 8 KiB decoded as UTF-8, trimmed the way
    /// upstream trims, with the handoff ticket redacted when the spawn carried one. Empty once
    /// <see cref="Release"/> gave the retention up.
    /// </summary>
    public string Stderr
    {
        get
        {
            lock (_gate)
            {
                return RenderStderrLocked();
            }
        }
    }

    /// <summary>
    /// The pinned client's <c>contenderFailure</c>: the observation error as-is, else a nonzero
    /// exit or a terminating signal wrapped with the retained stderr tail. Null while the
    /// contender runs, when it exited 0, and when another reaper took the pid before its status
    /// could be read — upstream reports no failure when neither a code nor a signal is known.
    /// </summary>
    /// <returns>The failure, or null when there is none to report.</returns>
    public OpenCodeServerException? TryGetFailure()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            if (_error is not null)
            {
                return new OpenCodeServerException(
                    $"The background service contender (pid {ProcessId.ToString(CultureInfo.InvariantCulture)}) failed to start.",
                    _error);
            }

            PollExitLocked();
            if (_exit is { } exit && (exit.Signal is not null || exit.ExitCode is not (null or 0)))
            {
                return new OpenCodeServerException(WithStderrLocked(DescribeExit(ProcessId, exit, IsWindows)));
            }

            return null;
        }
    }

    /// <summary>
    /// The failure sentence for an exit, before the stderr tail. It carries the pinned client's
    /// <c>unsupportedCpuHint</c> (<c>service-contender.ts</c>) only when the platform itself reports
    /// an illegal instruction — a POSIX termination by <c>SIGILL</c>, or Windows' exit status
    /// <c>STATUS_ILLEGAL_INSTRUCTION</c> — as upstream's <c>contenderFailure</c> does. It is advice,
    /// not a diagnosis: an exit status cannot tell a missing CPU feature from another cause.
    /// </summary>
    /// <param name="processId">The contender's pid.</param>
    /// <param name="exit">How the contender ended.</param>
    /// <param name="isWindows">Whether the status is a Windows exit code rather than a POSIX wait status.</param>
    /// <returns>The sentence, ending with the advisory when it applies.</returns>
    internal static string DescribeExit(int processId, ChildExitStatus exit, bool isWindows)
    {
        var sentence = $"The background service contender (pid {processId.ToString(CultureInfo.InvariantCulture)}) {exit.Describe()}.";
        var illegalInstruction = isWindows
            ? exit.ExitCode is { } code && unchecked((uint)code) == WindowsIllegalInstruction
            : exit.Signal == PosixIllegalInstruction;
        return illegalInstruction ? sentence + UnsupportedCpuHint : sentence;
    }

    /// <summary>
    /// Gives the retention up the way upstream's <c>release</c> does: the tail is dropped and
    /// nothing further is kept, but the background drain keeps consuming until the pipe closes so
    /// a full pipe can never wedge the contender. Never signals or kills.
    /// </summary>
    public void Release()
    {
        lock (_gate)
        {
            _released = true;
            _tail = [];
        }
    }

    /// <summary>
    /// Closes the process handle without signalling or killing. The pipe stays with the drain,
    /// which closes it at end-of-stream: a process the contender started can outlive it and still
    /// write there, and upstream keeps reading a forgotten contender too. On Unix the exit watch
    /// outlives disposal until it reaps the pid; on Windows there is nothing to reap.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            // Under the gate: the exit poll reads this handle only under the gate, so it never
            // sees one closing beneath it.
            _disposed = true;
            _process?.Dispose();
        }
    }

    /// <summary>
    /// Reads the retained tail as one string in arrival order. Truncation can split a UTF-8
    /// sequence at the 8 KiB edge, which decodes the way a streaming decode does — with
    /// replacement characters, the same compromise upstream's buffer-to-string makes.
    /// </summary>
    private string RenderStderrLocked()
    {
        if (_released || _tail.Length == 0)
        {
            return string.Empty;
        }

        var start = Math.Max(0, _tail.Length - StderrLimit);
        var text = _redact is null
            ? Encoding.UTF8.GetString(_tail, start, _tail.Length - start)
            : RedactTicket(_tail, start, _redact);
        return text.Trim();
    }

    /// <summary>
    /// Renders the bytes from <paramref name="start"/> with every byte a handoff ticket covers
    /// replaced, each covered run by one marker, before any decoding. Every occurrence counts,
    /// overlapping ones too; a ticket the 8 KiB edge cuts through is matched whole in the retained
    /// bytes before the edge, and a ticket the pipe has not finished writing ends the tail as a
    /// prefix and is covered as one.
    /// </summary>
    private static string RedactTicket(byte[] tail, int start, byte[] ticket)
    {
        var covered = new bool[tail.Length - start];
        var searchFrom = Math.Max(0, start - (ticket.Length - 1));
        while (searchFrom < tail.Length && tail.AsSpan(searchFrom).IndexOf(ticket) is >= 0 and var offset)
        {
            var index = searchFrom + offset;
            Cover(covered, start, index, index + ticket.Length);
            searchFrom = index + 1;
        }

        var unfinished = UnfinishedTicketLength(tail, ticket);
        Cover(covered, start, tail.Length - unfinished, tail.Length);

        using var rendered = new MemoryStream(covered.Length);
        for (var position = 0; position < covered.Length; position++)
        {
            if (!covered[position])
            {
                rendered.WriteByte(tail[start + position]);
            }
            else if (position == 0 || !covered[position - 1])
            {
                rendered.Write(RedactedMarkerBytes, 0, RedactedMarkerBytes.Length);
            }
        }

        return Encoding.UTF8.GetString(rendered.GetBuffer(), 0, (int)rendered.Length);
    }

    /// <summary>Marks the tail bytes [<paramref name="from"/>, <paramref name="to"/>) that fall inside the window at <paramref name="start"/>.</summary>
    private static void Cover(bool[] covered, int start, int from, int to)
    {
        for (var index = Math.Max(from, start); index < to; index++)
        {
            covered[index - start] = true;
        }
    }

    /// <summary>The length of the longest proper ticket prefix the retained tail ends with; zero when none.</summary>
    private static int UnfinishedTicketLength(byte[] tail, byte[] ticket)
    {
        for (var length = Math.Min(ticket.Length - 1, tail.Length); length > 0; length--)
        {
            if (tail.AsSpan().EndsWith(ticket.AsSpan(0, length)))
            {
                return length;
            }
        }

        return 0;
    }

    private string WithStderrLocked(string message)
    {
        var tail = RenderStderrLocked();
        return tail.Length == 0 ? message : message + "\n" + tail;
    }

    /// <summary>
    /// Keeps the end of the pipe the way upstream's <c>onStderr</c> does: the chunk's own last
    /// bytes, behind as much of the previous tail as still fits. The limit is 8 KiB, plus the
    /// ticket slack when a ticket is redacted; rendering still shows only the final 8 KiB. A
    /// released contender still drains, into nothing.
    /// </summary>
    private void AppendTailLocked(byte[] buffer, int count)
    {
        if (_released)
        {
            return;
        }

        var kept = Math.Min(count, _retainLimit);
        var carried = Math.Min(_tail.Length, _retainLimit - kept);
        var next = new byte[carried + kept];
        Buffer.BlockCopy(_tail, _tail.Length - carried, next, 0, carried);
        Buffer.BlockCopy(buffer, count - kept, next, carried, kept);
        _tail = next;
    }

    /// <summary>Whether a poll has learned how the process ended, or learned that another reaper took it.</summary>
    private bool ExitObservedLocked() => _exit is not null;

    /// <summary>
    /// The one non-blocking exit look every observation shares. Windows reads the process handle
    /// while it is open; Unix reaps through <c>waitpid</c> with <c>WNOHANG</c>, which needs no handle
    /// and so keeps working after disposal. An <c>ECHILD</c> means someone else already reaped the
    /// pid (a host started with SIGCHLD ignored reaps every child), so there is nothing left to poll.
    /// </summary>
    private void PollExitLocked()
    {
        if (IsWindows)
        {
            if (_exit is null &&
                _process is { IsInvalid: false, IsClosed: false } handle &&
                GetExitCodeProcess(handle, out var code) &&
                code != StillActive)
            {
                ObserveExitLocked(new ChildExitStatus { ExitCode = (int)code });
            }

            return;
        }

        if (_exit is not null)
        {
            return;
        }

        var waited = WaitPid(ProcessId, out var status, WaitNoHang);
        if (waited == ProcessId)
        {
            ObserveExitLocked(ChildExitStatus.FromWaitStatus(status));
        }
        else if (waited < 0 && Marshal.GetLastWin32Error() == NoChild)
        {
            ObserveExitLocked(ChildExitStatus.Unknown);
        }
    }

    /// <summary>Records the exit the first poll learned, and when, so the stderr drain can run from it.</summary>
    private void ObserveExitLocked(ChildExitStatus exit)
    {
        _exit = exit;
        _exitObservedAt = _time.GetTimestamp();
    }

    /// <summary>The contender's whole observation: the exit watch and the stderr drain, side by side.</summary>
    private async Task ObserveAsync(Stream stderr)
    {
        var watch = WatchExitAsync();
        await DrainStderrAsync(stderr).ConfigureAwait(false);
        await watch.ConfigureAwait(false);
    }

    private async Task DrainStderrAsync(Stream stderr)
    {
        try
        {
            // The pipe stream the spawner handed over: on Unix its reads wait on the runtime's
            // event loop, on Windows on the completion port of the overlapped read end, so a
            // pending read holds no thread on either. The drain owns the stream from here and
            // closes it at end-of-stream.
#if NET
            await using (stderr.ConfigureAwait(false))
            {
                await DrainPipeAsync(stderr).ConfigureAwait(false);
            }
#else
            using (stderr)
            {
                await DrainPipeAsync(stderr).ConfigureAwait(false);
            }
#endif
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                // A disposed contender has no failure left to report.
                if (!_disposed)
                {
                    _error ??= exception;
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _endOfStderr = true;
            }
        }
    }

    /// <summary>Consumes the pipe to end-of-stream, retaining the final 8 KiB unless released.</summary>
    private async Task DrainPipeAsync(Stream stderr)
    {
        var buffer = new byte[4096];
        while (true)
        {
#if NET
            var read = await stderr.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
#else
            var read = await stderr.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
#endif
            if (read == 0)
            {
                break;
            }

            lock (_gate)
            {
                AppendTailLocked(buffer, read);
            }
        }
    }

    /// <summary>
    /// Looks for the exit until it is observed: 1 ms first, doubling to a one-second cadence, on
    /// timers rather than a parked thread. Node learns the same fact from libuv's SIGCHLD handling,
    /// whatever the pipe is doing; .NET does not extend its own to children it did not start
    /// through <c>Process</c>. The election's reads poll too, so a contender it watches is seen at
    /// the loop's own cadence. Windows stops with disposal, which closes the handle it reads; Unix
    /// keeps going, since only this host can reap the pid.
    /// </summary>
    private async Task WatchExitAsync()
    {
        var delay = ExitWatchStart;
        while (true)
        {
            lock (_gate)
            {
                PollExitLocked();
                if (ExitObservedLocked() || (IsWindows && _disposed))
                {
                    return;
                }
            }

#if NET
            await Task.Delay(delay, _time).ConfigureAwait(false);
#else
            await _time.Delay(delay).ConfigureAwait(false);
#endif
            delay = delay + delay < ExitWatchCap ? delay + delay : ExitWatchCap;
        }
    }
}
