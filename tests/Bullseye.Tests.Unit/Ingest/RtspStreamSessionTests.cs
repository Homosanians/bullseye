using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// The session's own state machine and shutdown, run against <see cref="FakeCamera"/>
/// instead of a socket. These tests wait for events, never for time to pass, except
/// where they have to show that something does not happen yet.
/// </summary>
public sealed class RtspStreamSessionTests : IDisposable
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly byte[] Idr = [0x65, 0x88, 0x84, 0x00];
    private static readonly byte[] NonIdr = [0x41, 0x9A, 0x01];

    private readonly FakeCamera _camera = new();
    private readonly StringWriter _log = new();
    private readonly TextWriter _logWriter;
    private readonly CancellationTokenSource _cancel = new();
    private readonly Lock _gate = new();
    private readonly List<AccessUnit> _video = [];
    private readonly TaskCompletionSource _twoFrames = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public RtspStreamSessionTests()
    {
        _logWriter = TextWriter.Synchronized(_log);
    }

    public void Dispose()
    {
        _camera.Dispose();
        _cancel.Dispose();
        _logWriter.Dispose();
    }

    private string Log
    {
        get
        {
            lock (_logWriter)
            {
                return _log.ToString();
            }
        }
    }

    private RtspStreamSession NewSession(RtspStreamCallbacks? callbacks = null)
    {
        var provider = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Trace)), _logWriter, TimeProvider.System);
        var options = new RtspStreamOptions { CameraId = "gate", Role = StreamRole.Main, Address = new Uri("rtsp://camera.test/stream") };
        callbacks ??= new RtspStreamCallbacks { Video = Collect };
        return new RtspStreamSession(
            options,
            new RtspStreamTimelines(new UnifiedClock(TimeProvider.System)),
            callbacks,
            TimeProvider.System,
            provider.CreateLogger("Bullseye.Media.Ingest.Rtsp"))
        {
            ConnectOverride = _ => _camera,
        };
    }

    private void Collect(AccessUnit unit)
    {
        lock (_gate)
        {
            _video.Add(unit);
            if (_video.Count == 2)
            {
                _twoFrames.TrySetResult();
            }
        }
    }

    private async Task PlayTwoFramesAsync()
    {
        await _camera.Playing.WaitAsync(Guard);
        _camera.SendFrame(1000, Idr);
        _camera.SendFrame(4600, NonIdr);
        await _twoFrames.Task.WaitAsync(Guard);
    }

    [Fact]
    public async Task The_handshake_runs_in_order_and_frames_are_delivered()
    {
        using RtspStreamSession session = NewSession();
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);

        await PlayTwoFramesAsync();
        await _cancel.CancelAsync();
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(["OPTIONS", "DESCRIBE", "SETUP", "PLAY", "TEARDOWN"], _camera.Requests.Select(request => request.Split(' ')[0]));
        Assert.Equal(RtspEndReason.Canceled, end.Reason);
        Assert.Equal(2, end.VideoFrames);
        Assert.True(_video[0].IsKeyframe);
        Assert.True(_camera.WasClosed);
    }

    [Fact]
    public async Task A_receiver_report_that_cannot_be_sent_does_not_replace_the_real_end()
    {
        // The connection goes while a sender report is being handled, so the receiver report owed
        // for it is sent into a dead transport, where the library throws a bare System.Exception.
        using RtspStreamSession session = NewSession(new RtspStreamCallbacks
        {
            Video = Collect,
            SenderReport = _ => _camera.LoseConnection(),
        });
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await PlayTwoFramesAsync();

        _camera.SendSenderReport();
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.ClosedByCamera, end.Reason);
        Assert.Equal(2, end.VideoFrames);
        Assert.Equal(0, _camera.ReceiverReports);
    }

    [Fact]
    public async Task A_receiver_report_is_sent_for_a_sender_report()
    {
        using RtspStreamSession session = NewSession();
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await PlayTwoFramesAsync();

        _camera.SendSenderReport();
        await _camera.ReceiverReport.WaitAsync(Guard);
        await _cancel.CancelAsync();
        await running.WaitAsync(Guard);

        Assert.Equal(1, _camera.ReceiverReports);
        Assert.DoesNotContain("FAIL", Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stopping_does_not_wait_for_a_send_stuck_behind_a_camera_that_stopped_reading()
    {
        using RtspStreamSession session = NewSession();
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await PlayTwoFramesAsync();

        // The receiver report for this sender report blocks in the write, holding the send lock.
        _camera.StopReading();
        _camera.SendSenderReport();
        await _camera.WriteBlocked.WaitAsync(Guard);

        await _cancel.CancelAsync();
        RtspSessionEnd end = await running.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(RtspEndReason.Canceled, end.Reason);
        Assert.Equal(2, end.VideoFrames);
        Assert.DoesNotContain(_camera.Requests, request => request.StartsWith("TEARDOWN", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stopping_waits_for_a_callback_that_is_still_running_whoever_closes()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using RtspStreamSession session = NewSession(new RtspStreamCallbacks
        {
            Video = _ =>
            {
                entered.Set();
                release.Wait(Guard);
            },
        });
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await _camera.Playing.WaitAsync(Guard);
        _camera.SendFrame(1000, Idr);
        Assert.True(entered.Wait(Guard));

        // Two closers: the run that was cancelled, and a caller disposing the session. Neither may
        // return while the callback runs, or the caller would tear down what the callback still uses.
        await _cancel.CancelAsync();
        Task disposing = Task.Run(session.Dispose);
        Task first = await Task.WhenAny(running, disposing, Task.Delay(TimeSpan.FromMilliseconds(400)));
        bool returnedEarly = first == running || first == disposing;

        release.Set();
        await Task.WhenAll(running, disposing).WaitAsync(Guard);

        Assert.False(returnedEarly, "A close returned while the caller's callback was still running.");
        Assert.Equal(RtspEndReason.Canceled, (await running).Reason);
    }
}
