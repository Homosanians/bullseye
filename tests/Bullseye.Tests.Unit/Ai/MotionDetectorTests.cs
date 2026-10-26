using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Zones;

namespace Bullseye.Tests.Unit.AiDomain;

public sealed class MotionDetectorTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan FrameStep = TimeSpan.FromMilliseconds(40);

    private static DateTimeOffset Frame(int n) => Start + (FrameStep * n);

    private static MotionDetector NewDetector(int sensitivity = 50, MotionMask? mask = null) =>
        new(sensitivity, mask ?? MotionMask.From([], SyntheticPlanes.Width, SyntheticPlanes.Height));

    /// <summary>A tall block (10 × 28 px of the 160 px plane, like a person) walking 0.6 px a frame from 1 s on.</summary>
    private static (double, double, int, int, byte) Walker(int n, int fromFrame = 25) =>
        (5 + (0.6 * (n - fromFrame)), 40, 10, 28, 220);

    [Fact]
    public void A_block_moving_across_a_still_scene_starts_motion_within_two_samples()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        var changes = new List<MotionChange>();

        for (int n = 0; n < 75; n++)
        {
            GreyPlane plane = n < 25 ? planes.Next() : planes.Next(block: Walker(n));
            if (detector.Offer(Frame(n), plane) is { } change)
            {
                changes.Add(change);
            }
        }

        MotionChange started = Assert.Single(changes);
        Assert.True(started.Started);
        Assert.True(detector.Active);
        Assert.InRange(started.At, Frame(25), Frame(25) + (MotionDetector.SampleEvery * 2));
    }

    [Fact]
    public void Motion_ends_five_seconds_after_the_block_stops()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        var changes = new List<MotionChange>();
        DateTimeOffset? lastHit = null;
        const int StopFrame = 100; // the block walks from 1 s to 4 s, then stands where it is

        for (int n = 0; n < 750; n++)
        {
            GreyPlane plane = n < 25 ? planes.Next() : planes.Next(block: Walker(Math.Min(n, StopFrame)));
            long before = detector.SamplesExamined;
            if (detector.Offer(Frame(n), plane) is { } change)
            {
                changes.Add(change);
            }

            if (detector.SamplesExamined > before && detector.LastChangedShare >= MotionDetector.MinChangedShare)
            {
                lastHit = Frame(n);
            }
        }

        Assert.Equal(2, changes.Count);
        Assert.True(changes[0].Started);
        Assert.False(changes[1].Started);
        Assert.False(detector.Active);

        // A block that stops stays "changed" until the running background (alpha 0.05) takes it in; motion then
        // ends exactly five seconds after the last sample over the share, and never sooner than five seconds after the stop.
        Assert.NotNull(lastHit);
        Assert.Equal(lastHit.Value + MotionDetector.EndAfter, changes[1].At);
        Assert.True(changes[1].At >= Frame(StopFrame) + MotionDetector.EndAfter);
    }

    [Fact]
    public void Noise_alone_at_sensitivity_fifty_starts_no_motion()
    {
        var planes = new SyntheticPlanes { Noise = 15, SpikeShare = 0.01 };
        MotionDetector detector = NewDetector(sensitivity: 50);

        for (int n = 0; n < 1500; n++)
        {
            Assert.Null(detector.Offer(Frame(n), planes.Next()));
        }

        Assert.False(detector.Active);
        Assert.True(detector.LastChangedShare < MotionDetector.MinChangedShare);
    }

    [Fact]
    public void A_one_pixel_strand_flickering_in_the_wind_starts_no_motion()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector(sensitivity: 100);

        for (int n = 0; n < 750; n++)
        {
            // On and off from one sample to the next: a spider's thread catching the IR light.
            bool on = (n / 5) % 2 == 1;
            Assert.Null(detector.Offer(Frame(n), planes.Next(strandX: 80, strandOn: on)));
        }

        Assert.False(detector.Active);
    }

    [Fact]
    public void A_whole_frame_change_starts_no_motion_and_resets_the_background()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        float shareAfterSwitch = -1;

        for (int n = 0; n < 250; n++)
        {
            planes.Light = n < 50 ? 0 : 90; // the light comes on at 2 s and stays on
            long before = detector.SamplesExamined;
            Assert.Null(detector.Offer(Frame(n), planes.Next()));
            if (n > 50 && shareAfterSwitch < 0 && detector.SamplesExamined > before)
            {
                shareAfterSwitch = detector.LastChangedShare;
            }
        }

        Assert.False(detector.Active);

        // The sample after the switch compares with the new lighting, not the old: nothing has changed.
        Assert.InRange(shareAfterSwitch, 0f, MotionDetector.MinChangedShare / 10);
    }

    [Fact]
    public void Movement_inside_a_motion_mask_starts_no_motion()
    {
        var planes = new SyntheticPlanes();
        var mask = new Polygon([(0f, 0.3f), (1f, 0.3f), (1f, 0.85f), (0f, 0.85f)]);
        MotionDetector detector = NewDetector(mask: MotionMask.From([mask], SyntheticPlanes.Width, SyntheticPlanes.Height));

        for (int n = 0; n < 250; n++)
        {
            GreyPlane plane = n < 25 ? planes.Next() : planes.Next(block: Walker(n));
            Assert.Null(detector.Offer(Frame(n), plane));
        }

        Assert.False(detector.Active);

        // The same walk without the mask starts motion.
        detector.Configure(50, MotionMask.From([], SyntheticPlanes.Width, SyntheticPlanes.Height));
        bool started = false;
        for (int n = 250; n < 300; n++)
        {
            started |= detector.Offer(Frame(n), planes.Next(block: Walker(n, fromFrame: 125))) is { Started: true };
        }

        Assert.True(started);
    }

    [Fact]
    public void A_higher_sensitivity_starts_on_a_smaller_block()
    {
        bool StartsAt(int sensitivity)
        {
            var planes = new SyntheticPlanes { Noise = 2 };
            MotionDetector detector = NewDetector(sensitivity);
            bool started = false;
            for (int n = 0; n < 250; n++)
            {
                // A faint, soft-edged blob drifting across: only its centre stands out from the scene.
                GreyPlane plane = n < 25 ? planes.Next() : planes.Next(softBlock: (20 + ((n - 25) / 2), 45, 8, 40));
                started |= detector.Offer(Frame(n), plane) is { Started: true };
            }

            return started;
        }

        Assert.False(StartsAt(50));
        Assert.True(StartsAt(100));
    }

    [Fact]
    public void Frames_between_samples_are_not_examined()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();

        // Ten seconds at 25 fps is 250 frames and 50 samples, one every 200 ms.
        for (int n = 0; n < 250; n++)
        {
            detector.Offer(Frame(n), planes.Next());
        }

        Assert.Equal(50, detector.SamplesExamined);

        // Sampling follows time, not frame count: at 5 fps every frame is a sample, at 50 fps one in ten.
        MotionDetector slow = NewDetector();
        for (int n = 0; n < 50; n++)
        {
            slow.Offer(Start + (MotionDetector.SampleEvery * n), planes.Next());
        }

        Assert.Equal(50, slow.SamplesExamined);

        MotionDetector fast = NewDetector();
        for (int n = 0; n < 500; n++)
        {
            fast.Offer(Start + (TimeSpan.FromMilliseconds(20) * n), planes.Next());
        }

        Assert.Equal(50, fast.SamplesExamined);
    }

    [Fact]
    public void A_sample_allocates_nothing()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        GreyPlane plane = planes.Next();
        for (int n = 0; n < 10; n++)
        {
            detector.Offer(Start + (MotionDetector.SampleEvery * n), plane);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int n = 10; n < 110; n++)
        {
            detector.Offer(Start + (MotionDetector.SampleEvery * n), plane);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(100 + 10, detector.SamplesExamined);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Time_going_back_starts_the_background_again_instead_of_failing()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        for (int n = 0; n < 50; n++)
        {
            detector.Offer(Frame(n), planes.Next());
        }

        long before = detector.SamplesExamined;
        Assert.Null(detector.Offer(Frame(0), planes.Next()));
        Assert.Equal(before + 1, detector.SamplesExamined);
        Assert.False(detector.Active);
    }

    [Fact]
    public void A_mask_is_drawn_on_pixel_centres_and_follows_a_new_plane_size()
    {
        var left = new Polygon([(0f, 0f), (0.5f, 0f), (0.5f, 1f), (0f, 1f)]);
        MotionMask mask = MotionMask.From([left], 4, 2);

        Assert.True(mask.IsMasked(0, 0));
        Assert.True(mask.IsMasked(1, 1));
        Assert.False(mask.IsMasked(2, 0));
        Assert.False(mask.IsMasked(3, 1));
        Assert.Equal(4, mask.UnmaskedCount);

        MotionMask bigger = mask.ForSize(8, 4);
        Assert.True(bigger.IsMasked(3, 3));
        Assert.False(bigger.IsMasked(4, 0));
        Assert.Equal(16, bigger.UnmaskedCount);
    }
}
