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
        Assert.Equal(Frame(25), started.At); // stamped at the first of the two hits: the first sample that saw the block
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

            if (detector.SamplesExamined > before && detector.LastSampleHit)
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
    public void A_light_switch_followed_by_a_second_of_settling_starts_no_motion_and_a_walker_after_it_does()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        var settlingShares = new List<float>();
        var changes = new List<MotionChange>();

        for (int n = 0; n < 250; n++)
        {
            // The light comes on at 2 s; over the next 0.4 s the exposure settles unevenly, first on the left two
            // fifths of the picture, then on the next third, each change too partial to be a whole-frame change.
            planes.Light = n < 50 ? 0 : 90;
            planes.Patch = n switch
            {
                < 55 => null,
                < 60 => (64, -60),
                _ => (110, -60),
            };
            GreyPlane plane = n < 125 ? planes.Next() : planes.Next(block: Walker(n, fromFrame: 125));
            long before = detector.SamplesExamined;
            if (detector.Offer(Frame(n), plane) is { } change)
            {
                changes.Add(change);
            }

            if (n is 55 or 60 && detector.SamplesExamined > before)
            {
                settlingShares.Add(detector.LastChangedShare);
                Assert.False(detector.LastSampleHit);
            }
        }

        // Both settling samples changed enough to be hits, and two hits would have started motion; the settle
        // window took them in as background instead. The walker five seconds later starts motion as usual.
        Assert.Equal(2, settlingShares.Count);
        Assert.All(settlingShares, share => Assert.True(share >= MotionDetector.MinChangedShare));
        MotionChange started = Assert.Single(changes);
        Assert.True(started.Started);
        Assert.Equal(Frame(125), started.At);
    }

    [Fact]
    public void An_uneven_brightness_change_from_a_gain_starts_no_motion()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        float largestShare = 0;
        byte[] before = [];
        int differing = 0;

        for (int n = 0; n < 250; n++)
        {
            // Exposure rises: bright surfaces gain far more grey levels than dark ones, so only part of the picture
            // crosses the threshold, and not 60 % of it.
            planes.Gain = n switch
            {
                < 50 => 1.0,
                < 60 => 1.17,
                _ => 1.25,
            };
            GreyPlane plane = planes.Next();
            if (n == 49)
            {
                before = plane.Pixels.ToArray();
            }
            else if (n == 50)
            {
                ReadOnlySpan<byte> after = plane.Pixels.Span;
                for (int i = 0; i < before.Length; i++)
                {
                    differing += Math.Abs(after[i] - before[i]) > MotionDetector.ThresholdFor(50) ? 1 : 0;
                }
            }

            long samples = detector.SamplesExamined;
            Assert.Null(detector.Offer(Frame(n), plane));
            if (detector.SamplesExamined > samples)
            {
                largestShare = Math.Max(largestShare, detector.LastChangedShare);
            }
        }

        // A plain difference would have seen a large part of the picture change; matched for brightness, nothing did.
        Assert.InRange((float)differing / before.Length, 0.1f, MotionDetector.WholeFrameShare);
        Assert.False(detector.Active);
        Assert.True(largestShare < MotionDetector.MinChangedShare, $"share {largestShare}");
    }

    [Theory]
    [InlineData(72, 80, 90)] // a close subject at the IR lens: 40 % of the picture, lit
    [InlineData(60, 60, 60)] // a near person or car, moderately lit: 25 % of the picture
    public void A_large_lit_subject_on_a_dark_night_scene_starts_motion(int width, int height, byte level)
    {
        // The scene at grey 20 or so (the textured scene at a fifth of its brightness), as an IR picture at night.
        var planes = new SyntheticPlanes { Gain = 0.2, Noise = 3 };
        MotionDetector detector = NewDetector();
        var changes = new List<MotionChange>();

        for (int n = 0; n < 100; n++)
        {
            GreyPlane plane = n < 25 ? planes.Next() : planes.Next(block: (5 + (0.6 * (n - 25)), 5, width, height, level));
            if (detector.Offer(Frame(n), plane) is { } change)
            {
                changes.Add(change);
            }
        }

        // Not a light change: one part of the picture brightened, the rest did not, so no brightness matching hides it.
        MotionChange started = Assert.Single(changes);
        Assert.True(started.Started);
        Assert.Equal(Frame(25), started.At);
    }

    [Fact]
    public void A_gap_in_the_frames_ends_motion_at_the_last_hit_plus_five_seconds_and_starts_the_background_again()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        var changes = new List<MotionChange>();
        DateTimeOffset lastHit = default;

        for (int n = 0; n < 100; n++)
        {
            GreyPlane plane = n < 25 ? planes.Next() : planes.Next(block: Walker(n));
            if (detector.Offer(Frame(n), plane) is { } change)
            {
                changes.Add(change);
            }

            lastHit = n % 5 == 0 && detector.LastSampleHit ? Frame(n) : lastHit;
        }

        Assert.True(detector.Active);

        // A minute without frames (a reconnect). The scene has changed in it: a block now stands still elsewhere.
        DateTimeOffset resumed = Frame(100) + TimeSpan.FromMinutes(1);
        for (int k = 0; k < 250; k++)
        {
            if (detector.Offer(resumed + (FrameStep * k), planes.Next(block: (120, 20, 12, 30, 230))) is { } change)
            {
                changes.Add(change);
            }
        }

        Assert.Equal(2, changes.Count);
        Assert.False(changes[1].Started);
        Assert.Equal(lastHit + MotionDetector.EndAfter, changes[1].At);
        Assert.False(detector.Active); // the stale background was dropped: the standing block is no motion
    }

    [Fact]
    public void A_short_gap_ends_motion_no_later_than_the_frames_resuming()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        for (int n = 0; n < 100; n++)
        {
            detector.Offer(Frame(n), n < 25 ? planes.Next() : planes.Next(block: Walker(n)));
        }

        Assert.True(detector.Active);
        DateTimeOffset resumed = Frame(99) + TimeSpan.FromSeconds(3);
        MotionChange? ended = detector.Offer(resumed, planes.Next());

        Assert.Equal(new MotionChange(false, resumed), ended);
    }

    [Fact]
    public void Time_going_back_while_motion_is_active_ends_it_in_the_old_timeline()
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        MotionChange? started = null;
        DateTimeOffset lastHit = default;
        for (int n = 0; n < 100; n++)
        {
            MotionChange? change = detector.Offer(Frame(n), n < 25 ? planes.Next() : planes.Next(block: Walker(n)));
            started ??= change;
            lastHit = n % 5 == 0 && detector.LastSampleHit ? Frame(n) : lastHit;
        }

        Assert.NotNull(started);
        Assert.True(detector.Active);

        MotionChange? ended = detector.Offer(Frame(10), planes.Next());

        Assert.NotNull(ended);
        Assert.False(ended.Started);
        Assert.Equal(lastHit + MotionDetector.EndAfter, ended.At);
        Assert.True(ended.At > started.At);
        Assert.False(detector.Active);
    }

    [Fact]
    public void A_camera_masked_down_to_a_strip_still_needs_a_minimum_of_changed_pixels()
    {
        bool Starts(int blockSize, out float largestShare)
        {
            // Only rows 40 to 49 are watched: 1,600 pixels, of which 0.3 % is under 5.
            var top = new Polygon([(0f, 0f), (1f, 0f), (1f, 0.44f), (0f, 0.44f)]);
            var bottom = new Polygon([(0f, 0.56f), (1f, 0.56f), (1f, 1f), (0f, 1f)]);
            MotionDetector detector = NewDetector(mask: MotionMask.From([top, bottom], SyntheticPlanes.Width, SyntheticPlanes.Height));
            var planes = new SyntheticPlanes();
            bool started = false;
            largestShare = 0;
            for (int n = 0; n < 250; n++)
            {
                (double, double, int, int, byte) block = (10 + (0.6 * n), 45 - (blockSize / 2), blockSize, blockSize, 230);
                long before = detector.SamplesExamined;
                started |= detector.Offer(Frame(n), planes.Next(block: block)) is { Started: true };
                if (detector.SamplesExamined > before)
                {
                    largestShare = Math.Max(largestShare, detector.LastChangedShare);
                }
            }

            return started;
        }

        // A 4 px speck (7 x 4 with its trail) is over 0.3 % of the strip, but under the floor of 0.1 % of the whole plane (14 pixels).
        Assert.False(Starts(4, out float speckShare));
        Assert.True(speckShare >= MotionDetector.MinChangedShare);
        Assert.True(Starts(8, out _));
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
    public void A_higher_sensitivity_starts_on_a_fainter_blob()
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

    /// <summary>The faint blob of the test above, through one detector with a wake and an event cutoff.</summary>
    private static (bool Woke, bool Event, long Samples) FaintBlob(int wake, int eventSensitivity)
    {
        var planes = new SyntheticPlanes { Noise = 2 };
        var detector = new MotionDetector(wake, eventSensitivity, MotionMask.From([], SyntheticPlanes.Width, SyntheticPlanes.Height));
        bool woke = false, started = false;
        for (int n = 0; n < 250; n++)
        {
            GreyPlane plane = n < 25 ? planes.Next() : planes.Next(softBlock: (20 + ((n - 25) / 2), 45, 8, 40));
            if (detector.Offer(Frame(n), plane) is { } change)
            {
                // The returned change is the event's: it agrees with EventActive.
                Assert.Equal(change.Started, detector.EventActive);
                started |= change.Started;
            }

            woke |= detector.Active;
        }

        return (woke, started, detector.SamplesExamined);
    }

    [Fact]
    public void A_faint_blob_over_the_wake_cutoff_but_under_the_event_cutoff_wakes_and_makes_no_event()
    {
        (bool woke, bool started, long samples) = FaintBlob(wake: 100, eventSensitivity: 50);

        Assert.True(woke);
        Assert.False(started);

        // One measure: the two cutoffs share the samples, so the frames are examined once.
        Assert.Equal(50, samples);
    }

    [Fact]
    public void A_faint_blob_over_the_event_cutoff_but_under_the_wake_cutoff_makes_an_event_and_does_not_wake()
    {
        (bool woke, bool started, _) = FaintBlob(wake: 50, eventSensitivity: 100);

        Assert.False(woke);
        Assert.True(started);
    }

    [Fact]
    public void Configure_moves_the_event_cutoff_and_keeps_the_background()
    {
        var planes = new SyntheticPlanes { Noise = 2 };
        var detector = new MotionDetector(100, 50, MotionMask.From([], SyntheticPlanes.Width, SyntheticPlanes.Height));
        for (int n = 0; n < 25; n++)
        {
            Assert.Null(detector.Offer(Frame(n), planes.Next()));
        }

        detector.Configure(100, 100, MotionMask.From([], SyntheticPlanes.Width, SyntheticPlanes.Height));
        bool started = false;
        for (int n = 25; n < 250; n++)
        {
            started |= detector.Offer(Frame(n), planes.Next(softBlock: (20 + ((n - 25) / 2), 45, 8, 40))) is { Started: true };
        }

        Assert.True(started);
        Assert.True(detector.Active);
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
    public void Sampling_keeps_five_a_second_at_odd_frame_rates_and_with_jitter()
    {
        var planes = new SyntheticPlanes();

        // 12 fps for ten seconds: a schedule anchored to the last frame would sample every 250 ms (40 times).
        MotionDetector twelve = NewDetector();
        for (int n = 0; n < 120; n++)
        {
            twelve.Offer(Start + TimeSpan.FromTicks(TimeSpan.TicksPerSecond * n / 12), planes.Next());
        }

        Assert.InRange(twelve.SamplesExamined, 49, 51);

        // 25 fps whose frames arrive up to 15 ms early or late, from a fixed seed.
        var random = new Random(7);
        MotionDetector jittery = NewDetector();
        for (int n = 0; n < 250; n++)
        {
            jittery.Offer(Frame(n) + TimeSpan.FromMilliseconds(random.Next(-15, 16)), planes.Next());
        }

        Assert.InRange(jittery.SamplesExamined, 49, 51);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_last_sample_says_its_share_its_wake_line_and_only_when_asked_its_cells(bool captureCells)
    {
        var planes = new SyntheticPlanes();
        MotionDetector detector = NewDetector();
        detector.CaptureCells = captureCells;
        MotionSample hit = default;
        for (int n = 0; n < 50 && !detector.Active; n++)
        {
            detector.Offer(Frame(n), n < 25 ? planes.Next() : planes.Next(block: Walker(n)));
            if (detector.LastSampleHit)
            {
                hit = detector.Last;
            }
        }

        Assert.True(detector.Active);
        Assert.Equal(detector.LastChangedShare, detector.Last.ChangedShare);
        Assert.True(detector.Last.Active);

        // The wake line of an unmasked 160 × 90 plane is MinChangedShare of it.
        Assert.Equal(MotionDetector.MinChangedShare, hit.WakeShare, 5);
        Assert.True(hit.ChangedShare >= hit.WakeShare);
        if (!captureCells)
        {
            Assert.True(hit.Cells.IsEmpty);
            return;
        }

        // The walker's cells: about 5 to 25 px across of the 160, 40 to 68 px down of the 90, on the 16 × 9 grid of 10 px cells.
        byte[] cells = hit.Cells.ToArray();
        Assert.Equal(18, cells.Length);
        for (int cell = 0; cell < 144; cell++)
        {
            bool set = (cells[cell / 8] & (1 << (cell % 8))) != 0;
            (int column, int row) = (cell % 16, cell / 16);
            if (set)
            {
                Assert.InRange(column, 0, 3);
                Assert.InRange(row, 3, 7);
            }
        }

        Assert.Contains(cells, b => b != 0);
    }
}
