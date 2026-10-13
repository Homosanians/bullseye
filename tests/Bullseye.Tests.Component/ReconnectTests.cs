using System.Net;
using System.Net.Sockets;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Component;

/// <summary>How a session ends when the camera is not there or stops, and how the receiver comes back.</summary>
[Collection(SimulatorTestGroup.Name)]
public class ReconnectTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(5);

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
    public async Task A_camera_that_hangs_up_ends_as_closed_by_camera_well_before_the_timeout()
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
        MediaTime started = run.Clock.Now;
        await run.UntilAsync(r => r.EndCount >= 1, Soon, "the session to notice");
        await hangingUp;

        Arrival<RtspSessionEnd> end = run.Ends[0];
        Assert.Equal(RtspEndReason.ClosedByCamera, end.Item.Reason);
        Assert.True(end.At.Since(started) < SilenceTimeout - TimeSpan.FromSeconds(2), run.Log);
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
        await run.UntilAsync(r => r.VideoCount >= 50, Soon, "two seconds of video");

        MediaTime paused = run.Clock.Now;
        MediaTime resumed;
        int before;
        try
        {
            await CameraSim.PauseAsync();
            try
            {
                // Nothing closes the connection, so only the watchdog can end the session.
                await run.UntilAsync(r => r.EndCount >= 1, SilenceTimeout + TimeSpan.FromSeconds(5), "the watchdog");
                await run.UntilAsync(r => r.Clock.Now.Since(paused) >= TimeSpan.FromSeconds(7), Soon, "the pause to last seven seconds");
            }
            finally
            {
                await CameraSim.UnpauseAsync();
                resumed = run.Clock.Now;
            }

            before = run.Video.Count(arrival => arrival.At < paused);
            await run.UntilAsync(r => r.Video.Count(arrival => arrival.At > resumed) >= 50, TimeSpan.FromSeconds(40), "two seconds of video after the pause");
            await run.StopAsync();
        }
        finally
        {
            // Leave the simulator on the clock for the tests that follow.
            await CameraSim.RestartAsync();
        }

        Arrival<RtspSessionEnd> firstEnd = run.Ends[0];
        Assert.Equal(RtspEndReason.Timeout, firstEnd.Item.Reason);
        Assert.Contains("no video frame", firstEnd.Item.Detail, StringComparison.Ordinal);
        Assert.InRange(firstEnd.Item.VideoFrames, before, before + 25);
        Assert.InRange(firstEnd.At.Since(paused).TotalSeconds, SilenceTimeout.TotalSeconds - 1, SilenceTimeout.TotalSeconds + 2);
        Assert.Contains("Reconnecting in 1 s", run.Log, StringComparison.Ordinal);

        // Every session maps onto one timeline, restarted when the session begins: time never goes
        // backward across the reconnect, the outage shows as a gap of at least its real length, and
        // the first frame of the new session sits at the clock again.
        Arrival<AccessUnit>[] video = [.. run.Video];
        List<TimeSpan> steps = Steps(video.Select(arrival => arrival.Item.Time));
        Assert.All(steps, step => Assert.True(step > TimeSpan.Zero, "Time went backward across the reconnect."));
        Arrival<AccessUnit> lastBefore = video.Last(arrival => arrival.At < paused);
        Arrival<AccessUnit> firstAfter = video.First(arrival => arrival.At > firstEnd.At);
        Assert.Contains("(attempt 2)", run.Log, StringComparison.Ordinal);
        Assert.InRange(firstAfter.Item.Time.Since(lastBefore.Item.Time).TotalSeconds, SilenceTimeout.TotalSeconds, 60);
        Assert.InRange(firstAfter.At.Since(firstAfter.Item.Time).TotalMilliseconds, -500, 500);
    }
}
