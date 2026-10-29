using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Recording;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Host;

/// <summary>D5: audio goes through the stream's write queue and its budget, and gives way before any video.</summary>
public class RecordingFeedAudioTests
{
    private static readonly int KeyBytes = TestStreams.Keyframe264().Length;
    private static readonly int DeltaBytes = TestStreams.Delta264().Length;

    private readonly Queue<Action> _queued = new();
    private readonly InMemorySegmentStore _store = new();
    private readonly RecordedLog _log = new();

    private bool Post(Action work)
    {
        _queued.Enqueue(work);
        return true;
    }

    private void RunQueued()
    {
        while (_queued.TryDequeue(out Action? work))
        {
            work();
        }
    }

    private RecordingFeed Feed(StreamRole role, WriteQueueBudget budget)
    {
        var recorder = new StreamRecorder("gate", role, _store, new StreamRecorderOptions(), _log) { RecordAudio = true };
        var feed = new RecordingFeed(recorder, Post, budget, _log);
        feed.BeginSession(VideoCodec.H264);
        feed.BeginAudio(AudioRun.Aac);
        return feed;
    }

    private static AudioUnit Audio(long ticks, int bytes = 200) => new(At(ticks), 1024, new byte[bytes]);

    [Theory]
    [InlineData(WriteQueuePriority.Equal, StreamRole.Main)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, StreamRole.Main)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, StreamRole.Sub)]
    [InlineData(WriteQueuePriority.ProtectHighQuality, StreamRole.Main)]
    [InlineData(WriteQueuePriority.ProtectHighQuality, StreamRole.Sub)]
    public void Under_disk_pressure_audio_is_dropped_before_any_video(WriteQueuePriority priority, StreamRole role)
    {
        // A disk that has stalled: nothing is written while the queue fills, video frame after video frame.
        var budget = new WriteQueueBudget(64 * 1024, priority);
        RecordingFeed feed = Feed(role, budget);
        RecordingFeed other = Feed(role == StreamRole.Main ? StreamRole.Sub : StreamRole.Main, budget);
        long ticks = 0;
        feed.Append(Key(ticks));
        long audioRefusedAt = -1;
        while (feed.SlowDisk.FramesDroppedSlowDisk == 0)
        {
            ticks += F;
            feed.AppendAudio(Audio(ticks));
            if (audioRefusedAt < 0 && feed.AudioFramesDropped > 0)
            {
                audioRefusedAt = budget.UsedBytes;
            }

            feed.Append(Delta(ticks));
        }

        // Audio was refused first, with half the budget or less in use, while video frames still went in after it.
        Assert.True(audioRefusedAt > 0);
        Assert.InRange(audioRefusedAt, 1, budget.TotalBytes / 2);
        Assert.True(budget.UsedBytes > budget.TotalBytes / 2, $"{budget.UsedBytes} of {budget.TotalBytes}");

        // Nor does the other class's audio get in while this one's video is refused.
        Assert.False(budget.TryReserveAudio(other.Recorder.Stream, 1, out _));
        Assert.Equal(0, other.AudioFramesDropped);
        RunQueued();
    }

    [Theory]
    [InlineData(WriteQueuePriority.Equal)]
    [InlineData(WriteQueuePriority.ProtectLowQuality)]
    [InlineData(WriteQueuePriority.ProtectHighQuality)]
    public void Audio_is_refused_where_the_next_video_frame_is_still_taken(WriteQueuePriority priority)
    {
        foreach (StreamRole role in new[] { StreamRole.Main, StreamRole.Sub })
        {
            var budget = new WriteQueueBudget(1000, priority);
            long share = WriteQueueBudget.ShareFor(budget.Snapshot(), role);
            Assert.True(budget.TryReserve(role, (share / 2) - 10, out WriteQueueReservation? held));

            Assert.False(budget.TryReserveAudio(role, 20, out _));
            Assert.True(budget.TryReserve(role, 20, out WriteQueueReservation? video));
            video.Release();
            held.Release();
            Assert.True(budget.TryReserveAudio(role, 20, out WriteQueueReservation? audio));
            audio.Release();
            Assert.Equal(0, budget.UsedBytes);
        }
    }

    [Fact]
    public void The_audio_of_a_dropped_group_of_pictures_goes_with_it()
    {
        // Room for a keyframe and a little more: the second group's delta frames begin a drop.
        var budget = new WriteQueueBudget((2 * KeyBytes) + (40 * DeltaBytes), WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);
        feed.Append(Key(0));
        long ticks = 0;
        while (!feed.SlowDisk.Dropping)
        {
            ticks += F;
            feed.Append(Delta(ticks));
        }

        long before = feed.AudioFramesDropped;
        feed.AppendAudio(Audio(ticks, bytes: 1));

        Assert.Equal(before + 1, feed.AudioFramesDropped);
        Assert.True(feed.SlowDisk.Dropping);
        RunQueued();
    }

    [Fact]
    public void Dropped_audio_is_counted_and_logged_at_most_once_a_minute_of_stream_time()
    {
        var budget = new WriteQueueBudget(64 * 1024, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);

        // Larger than half the budget: never taken.
        for (long ticks = 0; ticks < 90 * S; ticks += S)
        {
            feed.AppendAudio(Audio(ticks, bytes: 40 * 1024));
        }

        Assert.Equal(90, feed.AudioFramesDropped);
        Assert.True(SpinWait.SpinUntil(() => _log.Lines.Count(line => line.Message.Contains("audio frame(s)", StringComparison.Ordinal)) >= 2, TimeSpan.FromSeconds(10)));
        Thread.Sleep(100);
        Assert.Equal(2, _log.Lines.Count(line => line.Message.Contains("audio frame(s)", StringComparison.Ordinal)));
        Assert.All(_log.Lines.Where(line => line.Message.Contains("audio frame(s)", StringComparison.Ordinal)), line => Assert.Equal("gate", line.Properties["Camera"]));
    }

    [Fact]
    public void Queued_audio_reaches_the_recorder_and_gives_its_bytes_back()
    {
        var budget = new WriteQueueBudget(64 * 1024, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);
        feed.Append(Key(0));
        feed.AppendAudio(Audio(0));
        Assert.True(budget.UsedBytes > KeyBytes);

        RunQueued();

        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(0, feed.AudioFramesDropped);
        Assert.True(feed.Recorder.WantsAudio);
    }
}
