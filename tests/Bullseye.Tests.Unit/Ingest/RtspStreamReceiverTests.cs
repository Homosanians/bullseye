using System.Threading.Channels;
using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Ingest;

public sealed class RtspStreamReceiverTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    private readonly ManualTimeProvider _time = new(Start);
    private readonly StringWriter _log = new();
    private readonly Channel<TaskCompletionSource<RtspSessionEnd>> _attempts =
        Channel.CreateUnbounded<TaskCompletionSource<RtspSessionEnd>>();

    private readonly List<RtspSessionEnd> _ended = [];
    private readonly CancellationTokenSource _cancel = new();
    private int _attemptCount;

    public void Dispose()
    {
        _cancel.Dispose();
        _log.Dispose();
    }

    private RtspStreamReceiver NewStream(RtspSessionRunner? runner = null)
    {
        var provider = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Trace)), _log, _time);
        var options = new RtspStreamOptions
        {
            CameraId = "gate",
            Role = StreamRole.Sub,
            Address = new Uri("rtsp://admin:hunter2@camera.test:8554/stream2"),
        };
        var callbacks = new RtspStreamCallbacks { SessionEnded = _ended.Add };
        return new RtspStreamReceiver(options, runner ?? FakeSession, callbacks, _time, provider.CreateLogger("Bullseye.Media.Ingest.Rtsp"));
    }

    /// <summary>A session the test ends by hand. Like the real one, it ends at once when cancelled.</summary>
    private Task<RtspSessionEnd> FakeSession(CancellationToken cancellation)
    {
        Interlocked.Increment(ref _attemptCount);
        var session = new TaskCompletionSource<RtspSessionEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellation.Register(() => session.TrySetResult(new RtspSessionEnd(RtspEndReason.Canceled, 0, "cancelled")));
        _attempts.Writer.TryWrite(session);
        return session.Task;
    }

    private async Task<TaskCompletionSource<RtspSessionEnd>> NextAttemptAsync() =>
        await _attempts.Reader.ReadAsync().AsTask().WaitAsync(Guard);

    private async Task EndNextAttemptAsync(RtspEndReason reason, long videoFrames = 0) =>
        (await NextAttemptAsync()).SetResult(new RtspSessionEnd(reason, videoFrames, "test"));

    /// <summary>Ends the next attempt, checks the wait that follows, and lets that wait pass.</summary>
    private async Task FailAndExpectWaitAsync(double expectedSeconds, RtspEndReason reason = RtspEndReason.Refused, long videoFrames = 0)
    {
        await EndNextAttemptAsync(reason, videoFrames);
        TimeSpan wait = await _time.NextDelayAsync();
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), wait);
        _time.Advance(wait);
    }

    [Fact]
    public async Task Failed_attempts_wait_one_two_four_then_five_seconds()
    {
        Task<RtspSessionEnd> running = NewStream().RunAsync(_cancel.Token);

        await FailAndExpectWaitAsync(1);
        await FailAndExpectWaitAsync(2);
        await FailAndExpectWaitAsync(4);
        await FailAndExpectWaitAsync(5);
        await FailAndExpectWaitAsync(5, RtspEndReason.Timeout);
        await FailAndExpectWaitAsync(5, RtspEndReason.ClosedByCamera);

        await NextAttemptAsync();
        Assert.Equal(7, _attemptCount);
        Assert.False(running.IsCompleted);
        Assert.Equal(Start.AddSeconds(22), _time.GetUtcNow());
    }

    [Fact]
    public async Task The_next_attempt_does_not_start_before_the_wait_is_over()
    {
        _ = NewStream().RunAsync(_cancel.Token);
        await EndNextAttemptAsync(RtspEndReason.Refused);
        TimeSpan wait = await _time.NextDelayAsync();

        _time.Advance(wait - TimeSpan.FromMilliseconds(1));
        int before = _attemptCount;
        _time.Advance(TimeSpan.FromMilliseconds(1));
        await NextAttemptAsync();

        Assert.Equal(1, before);
        Assert.Equal(2, _attemptCount);
    }

    [Fact]
    public async Task The_wait_starts_over_after_a_session_that_delivered_frames()
    {
        _ = NewStream().RunAsync(_cancel.Token);
        await FailAndExpectWaitAsync(1);
        await FailAndExpectWaitAsync(2);
        await FailAndExpectWaitAsync(4);

        await FailAndExpectWaitAsync(1, RtspEndReason.Timeout, videoFrames: 250);
        await FailAndExpectWaitAsync(2);
    }

    [Fact]
    public async Task A_session_that_connected_but_delivered_nothing_does_not_start_the_wait_over()
    {
        _ = NewStream().RunAsync(_cancel.Token);
        await FailAndExpectWaitAsync(1);
        await FailAndExpectWaitAsync(2, RtspEndReason.Timeout, videoFrames: 0);
        await FailAndExpectWaitAsync(4, RtspEndReason.ClosedByCamera, videoFrames: 0);
    }

    [Fact]
    public async Task An_authentication_failure_stops_for_good_and_is_reported()
    {
        Task<RtspSessionEnd> running = NewStream().RunAsync(_cancel.Token);

        await EndNextAttemptAsync(RtspEndReason.AuthenticationFailed);
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.AuthenticationFailed, end.Reason);
        Assert.Equal(1, _attemptCount);
        Assert.Equal(Start, _time.GetUtcNow());
        Assert.Contains("WARN", _log.ToString(), StringComparison.Ordinal);
        Assert.Contains("will not retry", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_sink_stops_for_good_like_a_rejected_login()
    {
        Task<RtspSessionEnd> running = NewStream().RunAsync(_cancel.Token);
        await FailAndExpectWaitAsync(1, RtspEndReason.Timeout, videoFrames: 40);

        (await NextAttemptAsync()).SetResult(new RtspSessionEnd(RtspEndReason.SinkFailed, 3, "the Video callback threw InvalidOperationException"));
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.SinkFailed, end.Reason);
        Assert.Equal(2, _attemptCount);
        Assert.Contains("FAIL", _log.ToString(), StringComparison.Ordinal);
        Assert.Contains("the Video callback threw", _log.ToString(), StringComparison.Ordinal);
        Assert.Contains("will not reconnect", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_session_ended_sink_that_throws_stops_the_receiver_and_is_reported()
    {
        var provider = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Trace)), _log, _time);
        var options = new RtspStreamOptions { CameraId = "gate", Role = StreamRole.Sub, Address = new Uri("rtsp://camera.test:8554/stream2") };
        var callbacks = new RtspStreamCallbacks { SessionEnded = _ => throw new InvalidOperationException("listener gone") };
        var stream = new RtspStreamReceiver(options, FakeSession, callbacks, _time, provider.CreateLogger("Bullseye.Media.Ingest.Rtsp"));
        Task<RtspSessionEnd> running = stream.RunAsync(_cancel.Token);

        await EndNextAttemptAsync(RtspEndReason.Timeout);
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.SinkFailed, end.Reason);
        Assert.Contains("SessionEnded", end.Detail, StringComparison.Ordinal);
        Assert.Equal(1, _attemptCount);
        Assert.Contains("listener gone", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_is_not_reported_as_a_session_end()
    {
        Task<RtspSessionEnd> running = NewStream().RunAsync(_cancel.Token);
        await NextAttemptAsync();

        await _cancel.CancelAsync();
        await running.WaitAsync(Guard);

        Assert.Empty(_ended);
    }

    [Fact]
    public async Task An_authentication_failure_after_a_good_session_also_stops()
    {
        Task<RtspSessionEnd> running = NewStream().RunAsync(_cancel.Token);
        await FailAndExpectWaitAsync(1, RtspEndReason.Timeout, videoFrames: 1000);

        await EndNextAttemptAsync(RtspEndReason.AuthenticationFailed);
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.AuthenticationFailed, end.Reason);
        Assert.Equal(2, _attemptCount);
    }

    [Fact]
    public async Task Cancelling_during_the_wait_stops_at_once_without_another_attempt()
    {
        Task<RtspSessionEnd> running = NewStream().RunAsync(_cancel.Token);
        await EndNextAttemptAsync(RtspEndReason.Refused);
        await _time.NextDelayAsync();

        await _cancel.CancelAsync();
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.Canceled, end.Reason);
        Assert.Equal(1, _attemptCount);
        Assert.Equal(Start, _time.GetUtcNow());
    }

    [Fact]
    public async Task Cancelling_during_a_session_stops_at_once()
    {
        Task<RtspSessionEnd> running = NewStream().RunAsync(_cancel.Token);
        await NextAttemptAsync();

        await _cancel.CancelAsync();
        RtspSessionEnd end = await running.WaitAsync(Guard);

        Assert.Equal(RtspEndReason.Canceled, end.Reason);
        Assert.Equal(1, _attemptCount);
    }

    [Fact]
    public async Task Starting_already_cancelled_makes_no_attempt()
    {
        await _cancel.CancelAsync();

        RtspSessionEnd end = await NewStream().RunAsync(_cancel.Token).WaitAsync(Guard);

        Assert.Equal(RtspEndReason.Canceled, end.Reason);
        Assert.Equal(0, _attemptCount);
    }

    [Fact]
    public async Task A_session_that_throws_is_retried_like_any_other_failure()
    {
        int calls = 0;
        Task<RtspSessionEnd> Throwing(CancellationToken cancellation) =>
            ++calls == 1 ? throw new InvalidOperationException("boom") : FakeSession(cancellation);

        _ = NewStream(Throwing).RunAsync(_cancel.Token);
        TimeSpan wait = await _time.NextDelayAsync();
        _time.Advance(wait);
        await NextAttemptAsync();

        Assert.Equal(TimeSpan.FromSeconds(1), wait);
        Assert.Contains("boom", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_session_end_is_reported_to_the_caller()
    {
        Task<RtspSessionEnd> running = NewStream().RunAsync(_cancel.Token);
        await FailAndExpectWaitAsync(1, RtspEndReason.Timeout, videoFrames: 12);
        await EndNextAttemptAsync(RtspEndReason.AuthenticationFailed);
        await running.WaitAsync(Guard);

        Assert.Equal([RtspEndReason.Timeout, RtspEndReason.AuthenticationFailed], _ended.Select(end => end.Reason));
        Assert.Equal(12, _ended[0].VideoFrames);
    }

    [Fact]
    public async Task Every_log_line_carries_the_camera_and_the_stream()
    {
        Task<RtspSessionEnd> running = NewStream().RunAsync(_cancel.Token);
        await FailAndExpectWaitAsync(1);
        await FailAndExpectWaitAsync(1, RtspEndReason.Timeout, videoFrames: 5);
        await EndNextAttemptAsync(RtspEndReason.AuthenticationFailed);
        await running.WaitAsync(Guard);

        string[] lines = _log.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.True(lines.Length >= 5, _log.ToString());
        Assert.All(lines, line => Assert.EndsWith("{Camera=gate, Stream=sub}", line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_address_is_logged_without_its_user_name_and_password()
    {
        Task<RtspSessionEnd> running = NewStream().RunAsync(_cancel.Token);
        await FailAndExpectWaitAsync(1);
        await EndNextAttemptAsync(RtspEndReason.AuthenticationFailed);
        await running.WaitAsync(Guard);

        string log = _log.ToString();
        Assert.Contains("rtsp://camera.test:8554/stream2", log, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", log, StringComparison.Ordinal);
        Assert.DoesNotContain("admin", log, StringComparison.Ordinal);
    }
}
