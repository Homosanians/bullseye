using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Component;

/// <summary>How a session ends when the camera is not there or stops, and how the receiver comes back.</summary>
[Collection(SimulatorTestGroup.Name)]
public class ReconnectTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FrameStep = TimeSpan.FromMilliseconds(40);

    /// <summary>How many frames of the session after a reconnect are looked at: two seconds of video.</summary>
    private const int AfterReconnect = 50;

    private static List<TimeSpan> Steps(IEnumerable<MediaTime> times)
    {
        MediaTime[] all = [.. times];
        return [.. all.Skip(1).Zip(all, (later, earlier) => later.Since(earlier))];
    }

    [Fact]
    public async Task Nothing_listening_ends_as_refused_and_is_retried_with_growing_waits()
    {
        // A port that was free a moment ago: bind to any, note it, let it go.
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        await using StreamRun run = StreamRun.Start(new Uri($"rtsp://127.0.0.1:{port}/cam1/main"));
        await run.UntilAsync(r => r.EndCount >= 3, TimeSpan.FromSeconds(40), "three failed attempts");
        RtspSessionEnd stopped = await run.StopAsync();

        IReadOnlyList<Arrival<RtspSessionEnd>> ends = run.Ends;
        Assert.All(ends, end => Assert.Equal(RtspEndReason.Refused, end.Item.Reason));
        Assert.Contains("Reconnecting in 1 s", run.Log, StringComparison.Ordinal);
        Assert.Contains("Reconnecting in 2 s", run.Log, StringComparison.Ordinal);

        // Lower bounds only: a busy runner makes a wait longer, never shorter, so these cannot fail for the runner's sake.
        Assert.True(ends[1].At.Since(ends[0].At) >= TimeSpan.FromSeconds(0.9), run.Log);
        Assert.True(ends[2].At.Since(ends[1].At) >= TimeSpan.FromSeconds(1.9), run.Log);
        Assert.Equal(RtspEndReason.Canceled, stopped.Reason);
    }

    [Fact]
    public async Task A_camera_that_accepts_the_connection_and_says_nothing_ends_as_a_timeout()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        int port = ((IPEndPoint)silent.LocalEndpoint).Port;
        var accepted = new List<TcpClient>();
        using var stop = new CancellationTokenSource();
        Task accepting = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    accepted.Add(await silent.AcceptTcpClientAsync(stop.Token));
                }
            }
            catch (OperationCanceledException)
            {
                // The test is over.
            }
        });

        try
        {
            await using StreamRun run = StreamRun.Start(new Uri($"rtsp://127.0.0.1:{port}/quiet"), handshakeTimeout: TimeSpan.FromSeconds(1));
            await run.UntilAsync(r => r.EndCount >= 1, Soon, "the watchdog");

            Arrival<RtspSessionEnd> end = run.Ends[0];
            Assert.Equal(RtspEndReason.Timeout, end.Item.Reason);
            Assert.Equal(0, end.Item.VideoFrames);
            Assert.Contains("during the handshake", end.Item.Detail, StringComparison.Ordinal);
        }
        finally
        {
            await stop.CancelAsync();
            await accepting;
            accepted.ForEach(client => client.Dispose());
        }
    }

    [Fact]
    public async Task A_camera_that_hangs_up_ends_as_closed_by_camera_and_not_as_a_timeout()
    {
        using var rude = new TcpListener(IPAddress.Loopback, 0);
        rude.Start();
        int port = ((IPEndPoint)rude.LocalEndpoint).Port;
        Task hangingUp = Task.Run(async () =>
        {
            using TcpClient client = await rude.AcceptTcpClientAsync();
            byte[] request = new byte[512];
            _ = await client.GetStream().ReadAsync(request);
        });

        await using StreamRun run = StreamRun.Start(new Uri($"rtsp://127.0.0.1:{port}/gone"));
        await run.UntilAsync(r => r.EndCount >= 1, Soon, "the session to notice");
        await hangingUp;

        // The reason is the proof that the session saw the connection go, and did not sit out the
        // silence: a session that only noticed that nothing came would have ended as a Timeout, with
        // "no answer for ... s" as its detail. How many seconds the runner took over it is not asked.
        Arrival<RtspSessionEnd> end = run.Ends[0];
        Assert.Equal(RtspEndReason.ClosedByCamera, end.Item.Reason);
        Assert.DoesNotContain("no answer", end.Item.Detail, StringComparison.Ordinal);
    }

    [SimulatorFact]
    public async Task A_path_the_camera_does_not_have_ends_as_refused_and_is_retried()
    {
        await using StreamRun run = StreamRun.Start(CameraSim.Address("cam9/none"));

        await run.UntilAsync(r => r.EndCount >= 2, Soon, "two failed attempts");

        Assert.All(run.Ends, end => Assert.Equal(RtspEndReason.Refused, end.Item.Reason));

        // MediaMTX answers 400 for a path it has no entry for; a camera would say 404. Either is an error status.
        Assert.StartsWith("DESCRIBE answered 4", run.Ends[0].Item.Detail, StringComparison.Ordinal);
        Assert.Equal(0, run.VideoCount);
    }

    [SimulatorPauseFact]
    public async Task A_stalled_camera_trips_the_watchdog_and_the_stream_comes_back_with_time_still_rising()
    {
        await using StreamRun run = StreamRun.Start(CameraSim.Address("cam1/sub"));
        await run.UntilFramesAsync(50, "two seconds of video");

        MediaTime paused = run.Clock.Now;
        try
        {
            await CameraSim.PauseAsync();
            try
            {
                // Nothing closes the connection, so only the watchdog can end the session. The wait is
                // patient: that the watchdog fires is asked here, how late a busy runner runs its timer is not.
                await run.UntilAsync(r => r.EndCount >= 1, StreamRun.Patient, "the watchdog");
                await run.UntilAsync(r => r.Clock.Now.Since(paused) >= TimeSpan.FromSeconds(7), Soon, "the pause to last seven seconds");
            }
            finally
            {
                await CameraSim.UnpauseAsync();
            }

            MediaTime ended = run.Ends[0].At;
            await run.UntilAsync(r => r.Video.Count(arrival => arrival.At > ended) >= AfterReconnect, StreamRun.Patient, "two seconds of video after the pause");
            await run.StopAsync();
        }
        finally
        {
            // Leave the simulator on the clock for the tests that follow.
            await CameraSim.RestartAsync();
        }

        Arrival<RtspSessionEnd> firstEnd = run.Ends[0];
        Arrival<AccessUnit>[] video = [.. run.Video];
        Arrival<AccessUnit>[] firstSession = [.. video.Where(arrival => arrival.At < firstEnd.At)];
        Arrival<AccessUnit>[] afterwards = [.. video.Where(arrival => arrival.At > firstEnd.At)];
        Assert.Equal(RtspEndReason.Timeout, firstEnd.Item.Reason);
        Assert.Contains("no video frame", firstEnd.Item.Detail, StringComparison.Ordinal);

        // The session counts exactly what it delivered: the frames that arrived before it ended.
        Assert.Equal(firstSession.Length, firstEnd.Item.VideoFrames);

        // The watchdog waits out the silence: it fires no sooner than the timeout after the last frame.
        // A lower bound, which a busy runner cannot break: it only makes a timer later. There is no
        // upper bound beyond the wait above.
        TimeSpan silence = firstEnd.At.Since(firstSession[^1].At);
        Assert.True(silence >= SilenceTimeout - TimeSpan.FromMilliseconds(500), $"The watchdog fired {silence.TotalSeconds:F1} s after the last frame.\n{run.Log}");
        Assert.Contains("Reconnecting in 1 s", run.Log, StringComparison.Ordinal);
        Assert.Contains("(attempt 2)", run.Log, StringComparison.Ordinal);

        // Every session maps onto one timeline, restarted when the session begins: time never goes
        // backward across the reconnect, and the outage shows as a gap of at least its real length.
        List<TimeSpan> steps = Steps(video.Select(arrival => arrival.Item.Time));
        Assert.All(steps, step => Assert.True(step > TimeSpan.Zero, "Time went backward across the reconnect."));
        Assert.InRange(afterwards[0].Item.Time.Since(firstSession[^1].Item.Time).TotalSeconds, SilenceTimeout.TotalSeconds, 60);

        // The new session sits at the clock again. It is anchored to the clock's reading when the first
        // frame of the session is mapped: after the old session ended, and before the first frame
        // delivered reached the test, less the frames dropped ahead of it while waiting for a keyframe.
        // Readings of one clock in an order no runner can turn around; a busy one only moves them apart.
        // A session placed on the old one's timeline begins where that one stopped, the whole silence
        // before the old session's end. How late the frames then arrive is the simulator's doing after
        // a pause, and is printed with the log, not judged.
        Match dropped = Regex.Match(run.Log, @"Dropped (\d+) frame\(s\) before the first keyframe", RegexOptions.CultureInvariant | RegexOptions.RightToLeft);
        Assert.True(dropped.Success, run.Log);
        MediaTime anchor = afterwards[0].Item.Time.Add(-int.Parse(dropped.Groups[1].Value, CultureInfo.InvariantCulture) * FrameStep);
        double[] behind = [.. afterwards.Take(AfterReconnect).Select(arrival => arrival.At.Since(arrival.Item.Time).TotalMilliseconds)];
        string what =
            $"The new session is anchored {anchor.Since(firstEnd.At).TotalSeconds:F3} s after the old one ended and {afterwards[0].At.Since(anchor).TotalSeconds:F3} s before its first frame arrived; " +
            $"its first {behind.Length} frames arrived {behind.Min():F0} to {behind.Max():F0} ms after their time, median {Timing.Median(behind):F0} ms.\n{run.Log}";
        Assert.True(behind.Length == AfterReconnect, what);

        // The millisecond is for the timeline following the clock, by at most 0.05 % of the second or less before the keyframe.
        Assert.True(anchor >= firstEnd.At.Add(-TimeSpan.FromMilliseconds(1)), what);
        Assert.True(anchor <= afterwards[0].At.Add(TimeSpan.FromMilliseconds(1)), what);

        // And within the new session time keeps the camera's pace, frame by frame.
        Assert.All(Steps(afterwards.Take(AfterReconnect).Select(arrival => arrival.Item.Time)), step => Assert.InRange(step.TotalMilliseconds, FrameStep.TotalMilliseconds - 5, FrameStep.TotalMilliseconds + 5));
    }
}
