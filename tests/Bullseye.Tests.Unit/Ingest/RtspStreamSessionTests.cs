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

    private RtspStreamSession NewSession(RtspStreamCallbacks? callbacks = null, TimeSpan? silenceTimeout = null, Func<TimeSpan>? liveSilenceTimeout = null, Uri? address = null, string? userName = null, string? password = null)
    {
        var provider = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Trace)), _logWriter, TimeProvider.System);
        var options = new RtspStreamOptions
        {
            CameraId = "gate",
            Role = StreamRole.Main,
            Address = address ?? new Uri("rtsp://camera.test/stream"),
            UserName = userName,
            Password = password,
            SilenceTimeout = silenceTimeout ?? RtspStreamOptions.DefaultSilenceTimeout,
            LiveSilenceTimeout = liveSilenceTimeout,
        };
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
    public async Task A_login_kept_apart_from_a_query_with_placeholders_is_put_back_only_on_the_wire()
    {
        const string Secret = "p@ss:w0rd&more";
        using RtspStreamSession session = NewSession(
            address: new Uri($"rtsp://camera.test/stream?user={StreamLogin.UserPlaceholder}&pwd={StreamLogin.PasswordPlaceholder}&channel=1"),
            userName: "viewer",
            password: Secret);
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);

        await PlayTwoFramesAsync();
        await _cancel.CancelAsync();
        await running.WaitAsync(Guard);

        Assert.Contains(_camera.Requests, request => request.StartsWith($"DESCRIBE rtsp://camera.test/stream?user=viewer&pwd={StreamLogin.EncodeValue(Secret)}&channel=1 ", StringComparison.Ordinal));
        Assert.DoesNotContain("w0rd", Log, StringComparison.Ordinal);
        Assert.DoesNotContain(StreamLogin.EncodeValue(Secret), Log, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a_b@c%41")]
    [InlineData("50%off")]
    [InlineData("plain_pass1")]
    public async Task A_login_kept_apart_from_the_path_with_placeholders_is_put_back_on_the_wire_as_written(string secret)
    {
        using RtspStreamSession session = NewSession(
            address: new Uri($"rtsp://camera.test/user={StreamLogin.UserPlaceholder}_password={StreamLogin.PasswordPlaceholder}_channel=1_stream=0.sdp?real_stream"),
            userName: "viewer",
            password: secret);
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);

        await PlayTwoFramesAsync();
        await _cancel.CancelAsync();
        await running.WaitAsync(Guard);

        Assert.Contains(_camera.Requests, request => request.StartsWith($"DESCRIBE rtsp://camera.test/user=viewer_password={secret}_channel=1_stream=0.sdp?real_stream ", StringComparison.Ordinal));
        Assert.DoesNotContain(secret, Log, StringComparison.Ordinal);
        Assert.DoesNotContain("viewer", Log, StringComparison.Ordinal);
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
    public async Task A_camera_that_refuses_an_unknown_session_sets_up_because_the_first_setup_names_none()
    {
        // A strict camera answers 454 Session Not Found to a Session header it never gave, an empty one included.
        _camera.RefusesUnknownSessions = true;
        using RtspStreamSession session = NewSession();
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);

        Task first = await Task.WhenAny(_camera.Playing, running).WaitAsync(Guard);
        if (first == running)
        {
            RtspSessionEnd early = await running;
            Assert.Fail($"The session ended before PLAY: {early.Reason} {early.Detail}");
        }

        await _cancel.CancelAsync();
        await running.WaitAsync(Guard);

        string setup = _camera.Requests.First(request => request.StartsWith("SETUP ", StringComparison.Ordinal));
        Assert.DoesNotContain(setup.Split("\r\n"), line => line.StartsWith("Session:", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("\r\nSession: 12345678", _camera.Requests.First(request => request.StartsWith("PLAY ", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.All(
            _camera.Requests.SelectMany(request => request.Split("\r\n")).Where(line => line.StartsWith("Session:", StringComparison.OrdinalIgnoreCase)),
            line => Assert.Equal("12345678", line[8..].Trim()));
    }

    [Fact]
    public async Task A_receiver_report_that_cannot_be_sent_does_not_replace_the_real_end()
    {
        // The write of the receiver report throws an exception of no expected type, as the library
        // does when it finds the connection gone. The connection itself stays up and video is not
        // overdue, so the only thing that can end this session is the report path: if the end
        // names the report, the path was taken, and it ended the session instead of faulting it.
        using RtspStreamSession session = NewSession();
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await PlayTwoFramesAsync();

        _camera.FailInterleavedWrites();
        _camera.SendSenderReport();
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.ClosedByCamera, end.Reason);
        Assert.Contains("receiver report", end.Detail, StringComparison.Ordinal);
        Assert.Contains(nameof(FakeCamera.CameraGoneException), end.Detail, StringComparison.Ordinal);
        Assert.Equal(2, end.VideoFrames);
        Assert.Equal(0, _camera.ReceiverReports);
        Assert.True(_camera.Connected || _camera.WasClosed);
        Assert.Contains("A background task of the session failed: " + nameof(FakeCamera.CameraGoneException), Log, StringComparison.Ordinal);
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
    public async Task A_request_the_library_does_not_send_ends_the_session_as_closed_at_once()
    {
        // The connection is lost just before PLAY would go out. The library then sends nothing and
        // only returns false; without a check the session would sit until the watchdog noticed.
        using RtspStreamSession session = NewSession(new RtspStreamCallbacks { Tracks = _ => _camera.LoseConnection() });

        RtspSessionEnd end = await session.RunAsync(_cancel.Token).WaitAsync(Guard);

        Assert.Equal(RtspEndReason.ClosedByCamera, end.Reason);
        Assert.Contains("PLAY was not sent", end.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(_camera.Requests, request => request.StartsWith("PLAY", StringComparison.Ordinal));
        Assert.Contains("DBUG", Log, StringComparison.Ordinal);
        Assert.Contains("PLAY could not be sent", Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_the_watchdog_ends_before_any_keyframe_came_says_once_how_many_frames_it_dropped()
    {
        // Ten minutes of silence allowed until the frames have been handled: no clock decides whether they were in time.
        long silence = TimeSpan.FromMinutes(10).Ticks;
        using RtspStreamSession session = NewSession(liveSilenceTimeout: () => TimeSpan.FromTicks(Volatile.Read(ref silence)));
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await _camera.Playing.WaitAsync(Guard);

        for (uint i = 0; i < 7; i++)
        {
            _camera.SendFrame(1000 + (i * 3600), NonIdr);
        }

        _camera.SendSenderReport();
        await _camera.ReceiverReport.WaitAsync(Guard); // the frames before it have been handled
        Volatile.Write(ref silence, TimeSpan.FromMilliseconds(1).Ticks); // only now may the watchdog end it
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.Timeout, end.Reason);
        Assert.Equal(0, end.VideoFrames);
        string warning = Assert.Single(Log.Split(Environment.NewLine), line => line.Contains("ended with no keyframe", StringComparison.Ordinal));
        Assert.Contains("WARN", warning, StringComparison.Ordinal);
        Assert.Contains("7 frame(s)", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_that_ends_with_no_keyframe_says_what_was_thrown_away_and_why()
    {
        long silence = TimeSpan.FromMinutes(10).Ticks;
        using RtspStreamSession session = NewSession(liveSilenceTimeout: () => TimeSpan.FromTicks(Volatile.Read(ref silence)));
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await _camera.Playing.WaitAsync(Guard);

        // Keyframes that hold a start code inside their unit are thrown away; the frames between them wait for one in vain.
        byte[] keyframeWithStartCode = [0x65, 0x88, 0x00, 0x00, 0x01, 0x84];
        for (uint i = 0; i < 6; i++)
        {
            _camera.SendFrame(1000 + (i * 3600), i % 3 == 0 ? keyframeWithStartCode : NonIdr);
        }

        _camera.SendSenderReport();
        await _camera.ReceiverReport.WaitAsync(Guard);
        Volatile.Write(ref silence, TimeSpan.FromMilliseconds(1).Ticks);
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.Timeout, end.Reason);
        string[] lines = Log.Split(Environment.NewLine);
        Assert.Contains("4 frame(s) were dropped", Assert.Single(lines, line => line.Contains("ended with no keyframe", StringComparison.Ordinal)), StringComparison.Ordinal);
        string warning = Assert.Single(lines, line => line.Contains("got no keyframe threw away", StringComparison.Ordinal));
        Assert.Contains("WARN", warning, StringComparison.Ordinal);
        Assert.Contains("2 frame(s) thrown away: 2 because a unit holds 00 00 00, 00 00 01 or 00 00 02", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_stopped_before_a_keyframe_came_has_nothing_to_warn_about()
    {
        // Stopped by the host a moment after it began: no keyframe was due yet.
        using RtspStreamSession session = NewSession();
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await _camera.Playing.WaitAsync(Guard);
        _camera.SendFrame(1000, NonIdr);
        _camera.SendFrame(4600, NonIdr);
        _camera.SendSenderReport();
        await _camera.ReceiverReport.WaitAsync(Guard);

        await _cancel.CancelAsync();
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.Canceled, end.Reason);
        Assert.DoesNotContain("no keyframe", Log, StringComparison.Ordinal);
        Assert.DoesNotContain("WARN", Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_that_timed_out_after_delivering_frames_has_no_keyframe_to_complain_about()
    {
        long silence = TimeSpan.FromMinutes(10).Ticks;
        using RtspStreamSession session = NewSession(liveSilenceTimeout: () => TimeSpan.FromTicks(Volatile.Read(ref silence)));
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await PlayTwoFramesAsync();

        Volatile.Write(ref silence, TimeSpan.FromMilliseconds(1).Ticks); // only now may the watchdog end it
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.Timeout, end.Reason);
        Assert.Equal(2, end.VideoFrames);
        Assert.DoesNotContain("no keyframe", Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_silence_timeout_lowered_while_the_stream_plays_ends_the_session_that_is_already_silent_for_that_long()
    {
        long current = TimeSpan.FromMinutes(10).Ticks;
        using RtspStreamSession session = NewSession(liveSilenceTimeout: () => TimeSpan.FromTicks(Volatile.Read(ref current)));
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await PlayTwoFramesAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(600));
        Assert.False(running.IsCompleted);

        Volatile.Write(ref current, TimeSpan.FromMilliseconds(300).Ticks);
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.Timeout, end.Reason);
        Assert.Equal(2, end.VideoFrames);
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

    [Fact]
    public async Task The_warning_for_a_group_given_up_names_the_camera_and_the_stream_of_the_session()
    {
        using RtspStreamSession session = NewSession();
        Task<RtspSessionEnd> running = session.RunAsync(_cancel.Token);
        await _camera.Playing.WaitAsync(Guard);

        // A keyframe, a frame whose slice names picture set 5, which the camera never sent, and the
        // next keyframe: when that one has been delivered, the frame between has been dealt with.
        _camera.SendFrame(1000, Idr);
        _camera.SendFrame(4600, SliceFixtures.DeltaSlice(VideoCodec.H264, 5));
        _camera.SendFrame(8200, Idr);
        await _twoFrames.Task.WaitAsync(Guard);
        await _cancel.CancelAsync();
        await running.WaitAsync(Guard);

        string warning = Assert.Single(Log.Split(Environment.NewLine), line => line.Contains("a slice names picture parameter set 5", StringComparison.Ordinal));
        Assert.Contains("WARN", warning, StringComparison.Ordinal);
        Assert.Contains("the video of gate/main", warning, StringComparison.Ordinal);
    }
}
