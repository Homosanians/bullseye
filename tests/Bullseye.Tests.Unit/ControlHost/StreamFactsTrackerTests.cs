using Bullseye.Control.Host.Health;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Media;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Per-stream frames and session ends, read off the media core's status and timed on the monotonic clock.</summary>
public sealed class StreamFactsTrackerTests
{
    private static readonly TimeSpan Pass = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    private const long Started = 1_700_000_000_000;

    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.Zero));
    private readonly StreamFactsTracker _tracker;

    public StreamFactsTrackerTests() => _tracker = new StreamFactsTracker(_time);

    [Fact]
    public void RisingFramesKeepSinceLastFrameSmall()
    {
        for (int pass = 0; pass < 10; pass++)
        {
            _tracker.Observe(Status(frames: 100 + (pass * 25)));
            Assert.True(Facts().SinceLastFrame <= Pass, $"pass {pass}: {Facts().SinceLastFrame}");
            _time.Advance(Pass);
        }
    }

    [Fact]
    public void FlatFramesGrowSinceLastFrame()
    {
        _tracker.Observe(Status(frames: 100));
        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 125));
        for (int pass = 0; pass < 7; pass++)
        {
            _time.Advance(Pass);
            _tracker.Observe(Status(frames: 125));
        }

        StreamFacts facts = Facts();
        Assert.Equal(TimeSpan.FromSeconds(35), facts.SinceLastFrame);
        Assert.True(facts.ReceivedThisLifetime);
    }

    [Fact]
    public void SilenceCountsOnlyUpToTheLastStatusRead()
    {
        // No status read for 40 s (the server stalled): nothing is known of those 40 s, so they are not silence.
        _tracker.Observe(Status(frames: 100));
        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 125));
        _time.Advance(TimeSpan.FromSeconds(40));

        Assert.Equal(TimeSpan.Zero, Facts().SinceLastFrame);
    }

    [Fact]
    public void AStallBetweenTwoReadsIsNotSilence()
    {
        // A read with a rise, then the next read 40 s later: the time past one poll is the server's own stall, not the stream's.
        _tracker.Observe(Status(frames: 100));
        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 125));
        _time.Advance(TimeSpan.FromSeconds(40));
        _tracker.Observe(Status(frames: 125));

        Assert.True(Facts().SinceLastFrame <= Pass, $"{Facts().SinceLastFrame}");

        // Still flat on the polls after it: silence counts again from there.
        for (int pass = 0; pass < 6; pass++)
        {
            _time.Advance(Pass);
            _tracker.Observe(Status(frames: 125));
        }

        Assert.True(Facts().SinceLastFrame >= TimeSpan.FromSeconds(30), $"{Facts().SinceLastFrame}");
    }

    [Fact]
    public void ReconnectRisesAreSessionEnds()
    {
        for (int reconnects = 0; reconnects <= 3; reconnects++)
        {
            _tracker.Observe(Status(frames: 100, reconnects: reconnects));
            _time.Advance(TimeSpan.FromMinutes(2));
        }

        Assert.Equal(3, Facts().SessionEndsInWindow);

        _time.Advance(TimeSpan.FromMinutes(11));
        _tracker.Observe(Status(frames: 100, reconnects: 3));
        Assert.Equal(0, Facts().SessionEndsInWindow);
    }

    [Fact]
    public void CounterDropIsAResetNotNegative()
    {
        _tracker.Observe(Status(frames: 900, reconnects: 7));
        _time.Advance(TimeSpan.FromSeconds(40));

        _tracker.Observe(Status(frames: 10, reconnects: 0));

        StreamFacts facts = Facts();
        Assert.Equal(TimeSpan.Zero, facts.SinceLastFrame);
        Assert.True(facts.SessionEndsInWindow >= 0);
    }

    [Fact]
    public void NewStartedUnixMsResetsLifetime()
    {
        _tracker.Observe(Status(frames: 100));
        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 125));
        Assert.True(Facts().ReceivedThisLifetime);

        // The media core restarted: its counters start again, and nothing has arrived in this lifetime yet.
        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 0, started: Started + 60_000));
        Assert.False(Facts().ReceivedThisLifetime);

        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 25, started: Started + 60_000));
        Assert.True(Facts().ReceivedThisLifetime);
    }

    [Fact]
    public void WallClockStepChangesNoFact()
    {
        _tracker.Observe(Status(frames: 100));
        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 125));

        // The wall clock jumps an hour on, and 10 seconds pass without a frame: 10 seconds, not an hour and 10 seconds.
        _time.StepWallClock(TimeSpan.FromHours(1));
        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 125));
        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 125));
        Assert.Equal(TimeSpan.FromSeconds(10), Facts().SinceLastFrame);

        // It jumps two hours back, and 5 more seconds pass: 15 seconds, never less than nothing.
        _time.StepWallClock(TimeSpan.FromHours(-2));
        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 125));
        Assert.Equal(TimeSpan.FromSeconds(15), Facts().SinceLastFrame);

        _time.Advance(Pass);
        _tracker.Observe(Status(frames: 150));
        Assert.True(Facts().SinceLastFrame <= Pass);
        Assert.Equal(0, Facts().SessionEndsInWindow);
    }

    [Fact]
    public void MissingExpectedStreamGrowsDown()
    {
        _tracker.Observe(new Wire.StatusReply { StartedUnixMs = Started });
        Assert.Equal(TimeSpan.Zero, Facts().SinceLastFrame);

        for (int pass = 0; pass < 7; pass++)
        {
            _time.Advance(Pass);
            _tracker.Observe(new Wire.StatusReply { StartedUnixMs = Started });
        }

        StreamFacts facts = Facts();
        Assert.Equal(TimeSpan.FromSeconds(35), facts.SinceLastFrame);
        Assert.False(facts.ReceivedThisLifetime);
    }

    [Fact]
    public void TheFirstLookIsNotAFrame()
    {
        // A tracker that starts beside a running media core sees counters that rose before it: not a frame of its own.
        _tracker.Observe(Status(frames: 5000));

        Assert.False(Facts().ReceivedThisLifetime);
    }

    [Fact]
    public void RestartStartsEveryStreamAsJustSeen()
    {
        _tracker.Observe(Status(frames: 100));
        for (int pass = 0; pass < 36; pass++)
        {
            _time.Advance(Pass);
            _tracker.Observe(Status(frames: 100));
        }

        Assert.Equal(TimeSpan.FromMinutes(3), Facts().SinceLastFrame);

        _tracker.Restart();

        StreamFacts facts = Facts();
        Assert.Equal(TimeSpan.Zero, facts.SinceLastFrame);
        Assert.False(facts.ReceivedThisLifetime);
    }

    [Fact]
    public void HasSubOnlyOnceASubStreamWasSeen()
    {
        _tracker.Observe(Status(frames: 100));
        Assert.False(_tracker.HasSub("gate"));

        var both = Status(frames: 100);
        both.Streams.Add(new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Sub, FramesReceived = 50 });
        _tracker.Observe(both);
        Assert.True(_tracker.HasSub("gate"));

        _tracker.Forget("gate");
        Assert.False(_tracker.HasSub("gate"));
    }

    private StreamFacts Facts() => _tracker.Facts("gate", StreamRole.Main, Window);

    private static Wire.StatusReply Status(long frames, long reconnects = 0, long started = Started)
    {
        var status = new Wire.StatusReply { StartedUnixMs = started };
        status.Streams.Add(new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Main, FramesReceived = frames, Reconnects = reconnects });
        return status;
    }
}
