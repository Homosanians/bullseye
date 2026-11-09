using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Unit.Ai;

public class CameraPipelineDriverTests
{
    private static readonly Func<DecodedFrame, float, IReadOnlyList<Detection>> Detect = PipelineRig.ColorBlob();

    [Fact]
    public void A_camera_event_camera_decodes_nothing_while_idle()
    {
        var driver = Driver(PipelineRig.Settings(source: MotionSource.Camera));

        for (int i = 0; i < 50; i++)
        {
            Assert.Null(driver.DecodeFrom(PipelineRig.At(i / 10.0)));
        }

        // The runner's rate meter learns of the pause once, at the next decoded frame.
        Assert.True(driver.TakePaused());
        Assert.False(driver.TakePaused());
    }

    [Fact]
    public void A_wake_decodes_from_its_arrival_time()
    {
        var driver = Driver(PipelineRig.Settings(source: MotionSource.Camera));
        driver.Apply(new DriverCommand.Wake(PipelineRig.At(10), ArrivedAt: PipelineRig.At(3.35)));

        Assert.Equal(PipelineRig.At(3.35), driver.DecodeFrom(PipelineRig.At(3.4)));
        Assert.Equal(PipelineRig.At(3.35), driver.DecodeFrom(PipelineRig.At(9.9)));

        // A wake that ends sooner changes neither the end nor the arrival; one that ends later moves both.
        driver.Apply(new DriverCommand.Wake(PipelineRig.At(6), ArrivedAt: PipelineRig.At(5)));
        Assert.Equal(PipelineRig.At(3.35), driver.DecodeFrom(PipelineRig.At(9.9)));
        driver.Apply(new DriverCommand.Wake(PipelineRig.At(12), ArrivedAt: PipelineRig.At(9.95)));
        Assert.Equal(PipelineRig.At(9.95), driver.DecodeFrom(PipelineRig.At(10)));

        // Expired, with no live track: nothing more.
        Assert.Null(driver.DecodeFrom(PipelineRig.At(12)));
        Assert.True(driver.TakePaused());
    }

    [Fact]
    public void Live_tracks_end_after_remove_after_with_nothing_awake()
    {
        var sink = new Sink();
        var driver = Driver(PipelineRig.Settings(source: MotionSource.Camera), sink);
        driver.Apply(new DriverCommand.Wake(PipelineRig.At(2), ArrivedAt: PipelineRig.At(0)));
        var scene = new SceneRenderer();
        for (int i = 0; i < 20; i++)
        {
            DateTimeOffset at = PipelineRig.At(i / 10.0);
            Assert.Equal(PipelineRig.At(0), driver.DecodeFrom(at));
            DecodedFrame frame = scene.Frame(at, PipelineRig.Walker(0.05 + (i * 0.01)));
            if (driver.OnFrame(frame).Due)
            {
                driver.Apply(new DriverCommand.Detections(frame, Detect(frame, CameraPipeline.DetectorFloor), PipelineRig.Model));
            }
        }

        Assert.True(driver.Pipeline.LiveTracks > 0);
        Assert.Contains(sink.Tracks, t => t.Phase == TrackReportPhase.Confirmed);

        // The wake is over, the track alive: frames go on (the 1 fps floor) for the tracker's remove-after time, then the tracks end.
        DateTimeOffset last = PipelineRig.At(2) + ByteTracker.DefaultRemoveAfter - TimeSpan.FromMilliseconds(100);
        Assert.Equal(last, driver.DecodeFrom(last));
        Assert.True(driver.Pipeline.LiveTracks > 0);
        Assert.Null(driver.DecodeFrom(PipelineRig.At(2) + ByteTracker.DefaultRemoveAfter));
        Assert.Equal(0, driver.Pipeline.LiveTracks);
        Assert.Contains(sink.Tracks, t => t.Phase == TrackReportPhase.Ended);
    }

    [Fact]
    public void A_server_motion_camera_decodes_every_unit()
    {
        var server = Driver(PipelineRig.Settings(source: MotionSource.Server));
        var always = Driver(PipelineRig.Settings(source: MotionSource.Camera, always: true));

        for (int i = 0; i < 50; i++)
        {
            DateTimeOffset at = PipelineRig.At(i / 10.0);
            Assert.Equal(at, server.DecodeFrom(at));
            Assert.Equal(at, always.DecodeFrom(at));
        }

        Assert.False(server.TakePaused());
        Assert.False(always.TakePaused());
    }

    [Fact]
    public void A_ptz_move_decodes_and_its_end_keeps_the_floor_from_then()
    {
        var driver = Driver(PipelineRig.Settings(source: MotionSource.Camera, ptz: true));
        driver.Apply(new DriverCommand.Ptz(AtHome: false, Moving: true));

        Assert.Equal(PipelineRig.At(1), driver.DecodeFrom(PipelineRig.At(1)));
        Assert.Equal(PipelineRig.At(1.1), driver.DecodeFrom(PipelineRig.At(1.1)));

        driver.Apply(new DriverCommand.Ptz(AtHome: false, Moving: false));
        Assert.False(driver.Pipeline.Ptz.Moving);
        Assert.Null(driver.DecodeFrom(PipelineRig.At(1.2)));
    }

    [Fact]
    public void Commands_apply_in_the_order_they_came()
    {
        var driver = Driver(PipelineRig.Settings(source: MotionSource.Camera, ptz: true));

        driver.Apply(new DriverCommand.Ptz(AtHome: false, Moving: false));
        driver.Apply(new DriverCommand.Ptz(AtHome: false, Moving: true));
        Assert.True(driver.Pipeline.Ptz.Moving);

        driver.Apply(new DriverCommand.Reconfigure(PipelineRig.Settings(source: MotionSource.Camera, ptz: true, rateFps: 2)));
        driver.Apply(new DriverCommand.Reconfigure(PipelineRig.Settings(source: MotionSource.Server, ptz: true, rateFps: 7)));
        Assert.Equal(7, driver.Pipeline.Settings.RateFps);
        Assert.Equal(MotionSource.Server, driver.Pipeline.Settings.MotionSource);

        // Settings keep the move: the pipeline is the same one, configured again.
        Assert.True(driver.Pipeline.Ptz.Moving);
    }

    [Fact]
    public void Ending_the_tracks_ends_them_at_once()
    {
        var sink = new Sink();
        var driver = Driver(PipelineRig.Settings(), sink);
        var scene = new SceneRenderer();
        for (int i = 0; i < 20; i++)
        {
            DecodedFrame frame = scene.Frame(PipelineRig.At(i / 10.0), PipelineRig.Walker(0.05 + (i * 0.01)));
            if (driver.OnFrame(frame).Due)
            {
                driver.Apply(new DriverCommand.Detections(frame, Detect(frame, CameraPipeline.DetectorFloor), PipelineRig.Model));
            }
        }

        Assert.True(driver.Pipeline.LiveTracks > 0);
        driver.Apply(DriverCommand.EndTracks.Instance);
        Assert.Equal(0, driver.Pipeline.LiveTracks);
        Assert.Contains(sink.Tracks, t => t.Phase == TrackReportPhase.Ended);
    }

    [Fact]
    public void The_trace_hears_each_unit_decoded_or_skipped()
    {
        var trace = new RecordingTrace();
        var driver = Driver(PipelineRig.Settings(source: MotionSource.Camera), trace: trace);
        driver.Apply(new DriverCommand.Wake(PipelineRig.At(1), ArrivedAt: PipelineRig.At(0.5)));

        for (int i = 0; i < 20; i++)
        {
            driver.DecodeFrom(PipelineRig.At(i / 10.0));
        }

        Assert.Equal(20, trace.Decodes.Count);
        Assert.All(trace.Decodes, d => Assert.Equal(d.At < PipelineRig.At(1), d.Decoded));
    }

    [Fact]
    public void A_fast_car_seen_before_the_motion_wake_is_confirmed_with_lookback_and_not_without()
    {
        var without = new Sink();
        Drive(Driver(PipelineRig.Settings() with { MotionLookbackSeconds = 0 }, without), FastCar);
        var with = new Sink();
        Drive(Driver(PipelineRig.Settings() with { MotionLookbackSeconds = 1 }, with), FastCar);

        Assert.DoesNotContain(without.Tracks, t => t.Phase == TrackReportPhase.Confirmed);
        Assert.Contains(with.Tracks, t => t.Phase == TrackReportPhase.Confirmed);
    }

    [Fact]
    public void The_lookback_is_the_frames_before_the_wake_oldest_first_at_the_rate_and_said_in_the_trace()
    {
        var trace = new RecordingTrace();
        var driver = Driver(PipelineRig.Settings(rateFps: 5) with { MotionLookbackSeconds = 1 }, trace: trace);
        List<DateTimeOffset> lent = [];
        DateTimeOffset? wake = null;
        Drive(driver, FastCar, fps: 10, onLookback: (frames, at) =>
        {
            lent.AddRange(frames.Select(f => f.At));
            wake ??= at;
        });

        Assert.NotNull(wake);
        Assert.NotEmpty(lent);
        Assert.True(lent.Count <= 5);
        Assert.Equal(lent.Order(), lent);
        Assert.All(lent, at => Assert.InRange(at, wake.Value.AddSeconds(-1), wake.Value.AddTicks(-1)));
        Assert.All(lent.Zip(lent.Skip(1)), pair => Assert.True(pair.Second - pair.First >= TimeSpan.FromMilliseconds(180)));
        Assert.Equal(lent, trace.Gates.Where(g => g.Cause == GateCause.MotionLookback).Select(g => g.At));
        Assert.All(trace.Gates.Where(g => g.Cause == GateCause.MotionLookback), g => Assert.True(g.Due));
    }

    [Fact]
    public void No_lookback_for_a_camera_already_awake_or_with_lookback_off()
    {
        static int Lent(CameraSettings settings)
        {
            int lent = 0;
            Drive(Driver(settings), FastCar, onLookback: (frames, _) => lent += frames.Count);
            return lent;
        }

        Assert.Equal(0, Lent(PipelineRig.Settings() with { MotionLookbackSeconds = 0 }));
        Assert.Equal(0, Lent(PipelineRig.Settings(always: true) with { MotionLookbackSeconds = 1 }));
        Assert.Equal(0, Lent(PipelineRig.Settings(source: MotionSource.Camera) with { MotionLookbackSeconds = 1 }));
        Assert.True(Lent(PipelineRig.Settings(source: MotionSource.Both) with { MotionLookbackSeconds = 1 }) > 0);
    }

    [Fact]
    public void Frames_lent_before_new_settings_go_back_to_the_ring_that_lent_them()
    {
        var driver = Driver(PipelineRig.Settings(rateFps: 5) with { MotionLookbackSeconds = 1 });
        var renderer = new SceneRenderer();
        List<DecodedFrame> first = [], second = [];
        LookbackRing? firstRing = null;
        for (int i = 0; i < 150; i++)
        {
            double s = i / 10.0;
            if (s == 3)
            {
                // New settings while the first wake's frames are still with the worker: another ring, of 10 frames.
                firstRing = driver.Pipeline.Ring;
                driver.Apply(new DriverCommand.Reconfigure(PipelineRig.Settings(rateFps: 10) with { MotionLookbackSeconds = 1 }));
                Assert.Equal(1, driver.Pipeline.RetiredRings);
            }

            driver.DecodeFrom(PipelineRig.At(s));
            Box[] car = FastCar(s is >= 12 ? s - 10 : s);
            driver.OnFrame(renderer.Frame(PipelineRig.At(s), car));
            (s < 3 ? first : second).AddRange(driver.Lookback);
        }

        LookbackRing ring = driver.Pipeline.Ring!;
        Assert.NotSame(firstRing, ring);
        Assert.NotEmpty(first);
        Assert.NotEmpty(second);
        Assert.Equal(second.Count, ring.Lent);

        // The first wake's frames come back: the new ring still waits for its own, and keeps nothing over them.
        foreach (DecodedFrame frame in first)
        {
            driver.ReturnLookback(frame);
        }

        Assert.Equal(second.Count, ring.Lent);
        Assert.Equal(0, driver.Pipeline.RetiredRings);
        Assert.Equal(0, firstRing!.Lent);
        foreach (DecodedFrame frame in second)
        {
            driver.ReturnLookback(frame);
        }

        Assert.Equal(0, ring.Lent);
    }

    [Fact]
    public void A_camera_awake_a_long_while_gives_its_ring_buffers_back()
    {
        var driver = Driver(PipelineRig.Settings() with { MotionLookbackSeconds = 1 });
        var renderer = new SceneRenderer();
        int seconds = 4 + (int)LookbackRing.FreeAfterAwake.TotalSeconds;
        for (int i = 0; i < seconds * 5; i++)
        {
            double s = i / 5.0;
            driver.DecodeFrom(PipelineRig.At(s));

            // Quiet, then something moving all the time.
            driver.OnFrame(renderer.Frame(PipelineRig.At(s), s < 2 ? [] : [PipelineRig.Walker(0.1 + ((i % 20) * 0.03))]));
            foreach (DecodedFrame frame in driver.Lookback.ToArray())
            {
                driver.ReturnLookback(frame);
            }

            if (s == 3)
            {
                Assert.True(driver.Pipeline.Ring!.Bytes > 0);
            }
        }

        Assert.True(driver.Pipeline.MotionActive);
        Assert.Equal(0, driver.Pipeline.Ring!.Bytes);
    }

    // Quiet, then a car 0.25 wide crossing fast, gone 0.8 s after it came (4 frames at 5 a second): motion wakes the detector at its second, too late for the tracker to confirm and see it move.
    private static Box[] FastCar(double s) => s is >= 2 and < 2.7 ? [new Box((float)(0.1 + ((s - 2) * 0.4)), 0.4f, (float)(0.35 + ((s - 2) * 0.4)), 0.8f)] : [];

    // As a runner drives it: the lookback frames' detections first, oldest first, then the frame's own.
    private static void Drive(CameraPipelineDriver driver, Func<double, Box[]> scene, double fps = 5, Action<IReadOnlyList<DecodedFrame>, DateTimeOffset>? onLookback = null)
    {
        var renderer = new SceneRenderer();
        for (int i = 0; i < (int)(6 * fps); i++)
        {
            double s = i / fps;
            DateTimeOffset at = PipelineRig.At(s);
            if (driver.DecodeFrom(at) is null)
            {
                continue;
            }

            DecodedFrame frame = renderer.Frame(at, scene(s));
            FrameVerdict verdict = driver.OnFrame(frame);
            IReadOnlyList<DecodedFrame> lookback = driver.Lookback;
            if (lookback.Count > 0)
            {
                onLookback?.Invoke(lookback, at);
                foreach (DecodedFrame old in lookback)
                {
                    driver.OnDetections(old, Detect(old, CameraPipeline.DetectorFloor), PipelineRig.Model);
                }

                foreach (DecodedFrame old in lookback.ToArray())
                {
                    driver.ReturnLookback(old);
                }
            }

            if (verdict.Due)
            {
                driver.OnDetections(frame, Detect(frame, CameraPipeline.DetectorFloor), PipelineRig.Model);
            }
        }
    }

    private static CameraPipelineDriver Driver(CameraSettings settings, Sink? sink = null, IPipelineTrace? trace = null)
    {
        long numbers = 0;
        return new CameraPipelineDriver(settings, () => ++numbers, sink ?? new Sink(), trace);
    }

    private sealed class Sink : IPipelineSink
    {
        public List<TrackReport> Tracks { get; } = [];

        public void Motion(string cameraId, MotionChange change)
        {
        }

        public void Track(TrackReport report) => Tracks.Add(report);

        public byte[] EncodeBestFrame(DecodedFrame frame) => [];
    }
}
