using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Tracking;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.AiHost;

public class TriggerTests
{
    private static TriggerRequest Trigger(string camera, double untilSeconds) =>
        new() { CameraId = camera, UntilUnixMs = RuntimeRig.Start.AddSeconds(untilSeconds).ToUnixTimeMilliseconds(), Source = "camera", Kind = "motion" };

    [Fact]
    public async Task A_camera_trigger_calls_the_detector_until_it_expires()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var rig = new RuntimeRig(time);
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate", motionSource: "camera")));

        // The camera's own motion is the gate: with no trigger its units are read and not decoded.
        rig.PumpUnits("gate", 0, 2);
        Assert.Empty(rig.Feeds.DecodedUnits("gate"));
        Assert.Empty(rig.Factory.Loads);

        time.Advance(TimeSpan.FromSeconds(2));
        rig.Runtime.Trigger(Trigger("gate", 4));
        rig.PumpUnits("gate", 2, 6);

        FakeDetector detector = Assert.Single(rig.Factory.Built);
        List<DateTimeOffset> seen;
        lock (detector.Seen)
        {
            seen = [.. detector.Seen];
        }

        Assert.NotEmpty(seen);
        Assert.All(seen, at => Assert.True(at < RuntimeRig.Start.AddSeconds(4), $"a detection at {at:HH:mm:ss.f}, after the trigger expired"));
        Assert.Contains(seen, at => at >= RuntimeRig.Start.AddSeconds(3.5));

        // Expired, with no track alive: decoding stops too.
        Assert.DoesNotContain(rig.Feeds.DecodedUnits("gate"), unit => unit.At >= RuntimeRig.Start.AddSeconds(4));
    }

    [Fact]
    public async Task A_camera_trigger_decodes_from_the_newest_keyframe_in_the_packet_buffer_not_the_next_one()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var rig = new RuntimeRig(time);
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate", motionSource: "camera")));

        // Keyframes at units 1, 11 and 21 (0, 1 and 2 s). Units 1 to 15 are read, none decoded.
        rig.PumpUnits("gate", 0, 1.5);
        Assert.Empty(rig.Feeds.DecodedUnits("gate"));

        // The camera's event comes at 1.45 s: the decoder starts at unit 11, the keyframe before it, and decodes forward to the
        // newest unit at once, rather than waiting for unit 21. No unit is decoded twice.
        time.Advance(TimeSpan.FromSeconds(1.45));
        rig.Runtime.Trigger(Trigger("gate", 10));
        rig.PumpUnits("gate", 1.5, 1.7);

        List<ulong> decoded = [.. rig.Feeds.DecodedUnits("gate").Select(unit => unit.Sequence)];
        Assert.Equal([11ul, 12, 13, 14, 15, 16, 17], decoded);
        Assert.True(rig.Feeds.DecodedUnits("gate")[0].Keyframe);
    }

    [Fact]
    public async Task A_track_that_stays_matched_after_the_trigger_expires_does_not_keep_the_camera_decoding()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var rig = new RuntimeRig(time);
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate", motionSource: "camera")));

        // Someone walks in and then stands still in view: matched at every detection of the 1 fps floor, so the tracker never
        // sees the track go.
        rig.Scenes["gate"] = s => [PipelineRig.Walker(0.05 + (Math.Min(s, 2) * 0.1))];
        rig.Runtime.Trigger(Trigger("gate", 3));
        rig.PumpUnits("gate", 0, 12);

        Assert.Contains(rig.Tracks("gate"), t => t.Phase == "confirmed");
        List<EncodedUnit> decoded = rig.Feeds.DecodedUnits("gate");

        // The 1 fps floor goes on past the trigger, for the tracker's remove-after time; then the track ends and decoding stops.
        DateTimeOffset stop = RuntimeRig.Start.AddSeconds(3) + ByteTracker.DefaultRemoveAfter;
        Assert.Contains(decoded, unit => unit.At >= RuntimeRig.Start.AddSeconds(4));
        Assert.DoesNotContain(decoded, unit => unit.At >= stop);
        RuntimeRig.Until(() => rig.Tracks("gate").Any(t => t.Phase == "ended"), "the ended change");
    }

    [Fact]
    public async Task A_camera_woken_always_decodes_every_unit_and_calls_the_detector_at_its_cap_with_nothing_moving()
    {
        CameraAnalysis always = RuntimeRig.Camera("gate");
        always.WakeAlways = true;
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", always));

        rig.PumpUnits("gate", 0, 2);

        Assert.Equal(Enumerable.Range(1, 20).Select(n => (ulong)n), rig.Feeds.DecodedUnits("gate").Select(unit => unit.Sequence));
        FakeDetector detector = Assert.Single(rig.Factory.Built);
        int Seen()
        {
            lock (detector.Seen)
            {
                return detector.Seen.Count;
            }
        }

        // Two seconds of a still scene at a cap of 5 a second: about ten calls, with no motion and no trigger.
        RuntimeRig.Until(() => Seen() >= 9, "the detector at its cap");
        Assert.InRange(Seen(), 9, 11);
    }

    [Fact]
    public async Task A_camera_woken_by_camera_events_or_sound_alone_decodes_nothing_until_a_trigger()
    {
        CameraAnalysis sound = RuntimeRig.Camera("gate", motionSource: "server");
        sound.WakeSound = true;
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", sound));

        // The wake fields win over the motion_source an older AI host would read.
        rig.PumpUnits("gate", 0, 2);

        Assert.Empty(rig.Feeds.DecodedUnits("gate"));
    }

    [Fact]
    public async Task A_camera_on_both_motion_sources_decodes_every_unit_for_server_motion()
    {
        await using var rig = new RuntimeRig();
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate", motionSource: "both")));

        rig.PumpUnits("gate", 0, 1);

        Assert.Equal(Enumerable.Range(1, 10).Select(n => (ulong)n), rig.Feeds.DecodedUnits("gate").Select(unit => unit.Sequence));
    }
}
