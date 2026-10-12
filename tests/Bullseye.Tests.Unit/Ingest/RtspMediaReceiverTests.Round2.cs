using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>Cases found in the second review: markers that complete nothing, and the wait for a keyframe.</summary>
public sealed partial class RtspMediaReceiverTests
{
    /// <summary>The middle of a fragmented unit (no start bit, no end bit), with the marker set although it ends nothing.</summary>
    private byte[] MarkedContinuation(uint timestamp) =>
        Rtp(VideoPayloadType, timestamp, marker: true, [0x7C, 0x05, .. new byte[900]]);

    [Fact]
    public void Continuation_fragments_that_carry_the_marker_cannot_grow_the_fragment_buffer()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        // The library appends each of these to its fragment buffer and returns no frame. The marker
        // must not start the byte count over, or the buffer would grow for as long as they come.
        for (int i = 0; i < 50; i++)
        {
            receiver.Receive(VideoData, MarkedContinuation(1000));
        }

        Assert.InRange(receiver.AbandonedFrames, 10, 13);
        Assert.Empty(_video);
    }

    [Fact]
    public void Marked_continuation_fragments_between_ordinary_frames_are_thrown_away_each_time()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));

        // Ordinary frames complete and would start the count over; the fragment kept from the packet
        // before must not survive them, so the depacketizer that holds it is replaced first.
        for (uint i = 1; i <= 40; i++)
        {
            receiver.Receive(VideoData, MarkedContinuation(1000 + (i * 7200)));
            receiver.Receive(VideoData, Frame(4600 + (i * 7200), NonIdr));
        }

        Assert.Equal(40, receiver.AbandonedFrames);
        Assert.Equal(41, _video.Count);
        Assert.All(_video.Skip(1), unit => Assert.Equal([NonIdr], NalUnits.Split(unit.Data).Select(nal => nal.ToArray())));
    }

    [Fact]
    public void The_packet_that_starts_the_next_frame_is_not_joined_to_the_frame_after_it()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));

        // Two frames in a row lose their marker; the third has one. Each new timestamp throws the
        // packets before it away, so the third arrives alone, not with the second in front of it.
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: false, [0x41, 0x01]));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 8200, marker: false, [0x41, 0x02]));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 11800, marker: true, [0x41, 0x03]));

        Assert.Equal(2, receiver.AbandonedFrames);
        Assert.Equal(2, _video.Count);
        Assert.Equal([[0x41, 0x03]], NalUnits.Split(_video[1].Data).Select(nal => nal.ToArray()));
    }

    [Fact]
    public void A_stream_that_sends_no_keyframe_does_not_feed_the_watchdog()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        for (uint i = 0; i < 100; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(40));
            receiver.Receive(VideoData, Frame(1000 + (i * 3600), NonIdr));
        }

        // Frames arrive, but nothing can be delivered: to the watchdog that is silence, so the
        // session ends with a timeout and the stream is connected to again.
        Assert.Empty(_video);
        Assert.Equal(100, receiver.FramesBeforeKeyframe);
        Assert.Equal(TimeSpan.FromSeconds(4), _watchdog.Silence);

        receiver.Receive(VideoData, Frame(400_000, Idr));
        Assert.Equal(TimeSpan.Zero, _watchdog.Silence);
    }

    [Fact]
    public void A_session_that_ends_without_a_keyframe_says_once_how_many_frames_it_dropped_waiting()
    {
        RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        for (uint i = 0; i < 100; i++)
        {
            receiver.Receive(VideoData, Frame(1000 + (i * 3600), NonIdr));
        }

        receiver.Dispose();
        receiver.Dispose();

        string[] warnings = [.. _log.ToString().Split(Environment.NewLine).Where(line => line.Contains("WARN", StringComparison.Ordinal))];
        string warning = Assert.Single(warnings);
        Assert.Contains("100 frame(s)", warning, StringComparison.Ordinal);
        Assert.Contains("no keyframe", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void A_session_that_got_its_keyframe_has_nothing_to_warn_about_when_it_ends()
    {
        RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, NonIdr));
        receiver.Receive(VideoData, Frame(4600, Idr));

        receiver.Dispose();

        Assert.DoesNotContain("WARN", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_frame_count_can_be_read_from_another_thread_while_frames_arrive()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));
        using var stop = new CancellationTokenSource();
        long last = 0;
        bool wentBack = false;
        Task reading = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                long now = receiver.VideoFrames;
                wentBack |= now < last;
                last = now;
            }
        });

        for (uint i = 1; i <= 20_000; i++)
        {
            receiver.Receive(VideoData, Frame(1000 + (i * 3600), NonIdr));
        }

        await stop.CancelAsync();
        await reading;

        Assert.False(wentBack);
        Assert.Equal(20_001, receiver.VideoFrames);
    }
}
