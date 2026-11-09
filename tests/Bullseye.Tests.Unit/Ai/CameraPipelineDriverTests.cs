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
