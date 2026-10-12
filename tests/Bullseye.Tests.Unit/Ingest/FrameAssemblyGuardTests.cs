using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class FrameAssemblyGuardTests
{
    [Fact]
    public void Packets_of_one_frame_pass_until_the_frame_is_completed()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);

        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 400));
        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 400));
        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 200));
    }

    [Fact]
    public void The_count_starts_over_after_every_completed_frame()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);

        for (uint frame = 0; frame < 100; frame++)
        {
            Assert.Equal(FrameProgress.Continue, guard.Add(frame * 3600, 900));
            guard.Completed();
        }
    }

    [Fact]
    public void A_frame_that_passes_the_cap_before_it_is_completed_is_too_large()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 600);

        Assert.Equal(FrameProgress.TooLarge, guard.Add(9000, 401));
    }

    [Fact]
    public void Only_a_completed_frame_starts_the_count_over_whatever_markers_the_packets_carried()
    {
        // The guard is not told about marker bits at all: a camera can set one on a packet that
        // completes nothing, and the bytes the depacketizer keeps for it must still be counted.
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);

        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 300));
        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 300));
        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 300));
        Assert.Equal(FrameProgress.TooLarge, guard.Add(9000, 300));
    }

    [Fact]
    public void After_too_large_the_count_starts_over_so_an_endless_frame_is_cut_again_and_again()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 1001);

        Assert.Equal(FrameProgress.Continue, guard.Add(9000, 600));
        Assert.Equal(FrameProgress.TooLarge, guard.Add(9000, 600));
    }

    [Fact]
    public void A_new_timestamp_before_the_frame_is_completed_reports_the_change()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 900);

        Assert.Equal(FrameProgress.TimestampChanged, guard.Add(12600, 900));
    }

    [Fact]
    public void The_packet_that_changed_the_timestamp_is_remembered_as_the_start_of_the_next_frame()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 100);
        guard.Add(12600, 900);

        // Its 900 bytes count toward the new frame, and yet another timestamp is another change.
        Assert.Equal(FrameProgress.TooLarge, guard.Add(12600, 101));
        guard.Add(16200, 100);
        Assert.Equal(FrameProgress.TimestampChanged, guard.Add(19800, 100));
        Assert.Equal(FrameProgress.TimestampChanged, guard.Add(23400, 100));
    }

    [Fact]
    public void A_new_timestamp_after_a_completed_frame_is_just_the_next_frame()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 900);
        guard.Completed();

        Assert.Equal(FrameProgress.Continue, guard.Add(12600, 900));
    }

    [Fact]
    public void Reset_forgets_the_frame_in_progress()
    {
        var guard = new FrameAssemblyGuard(maxFrameBytes: 1000);
        guard.Add(9000, 900);

        guard.Reset();

        Assert.Equal(FrameProgress.Continue, guard.Add(12600, 900));
    }
}
