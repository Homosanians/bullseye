using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// The pipeline's trace (analysis replay, Task 2): each verdict comes from the code that decides it, with its reason as a code, and
/// the observer changes nothing the pipeline sends.
/// </summary>
public sealed class PipelineTraceTests
{
    private static Box[] Walking(double seconds, double from = 0, double to = 8, double left = 0.05) =>
        seconds >= from && seconds < to ? [PipelineRig.Walker(left + ((seconds - from) * 0.1))] : [];

    /// <summary>A detector that sees what the script says at each frame's time.</summary>
    private static Func<DecodedFrame, float, IReadOnlyList<Detection>> Scripted(Func<double, Detection[]> script) =>
        (frame, _) => script((frame.At - PipelineRig.Start).TotalSeconds);

    private static Detection Person(Box box, float score = 0.9f) => new(box, score, "person", null);

    private static (PipelineRig Rig, RecordingTrace Trace) Traced(CameraSettings settings, Func<double, Detection[]>? script = null)
    {
        var trace = new RecordingTrace();
        return (new PipelineRig(settings, script is null ? null : Scripted(script), trace), trace);
    }

    [Fact]
    public void Every_dropped_detection_carries_its_reason()
    {
        // A vehicle where only people are looked for, a person 1.5 % of the frame high under the camera's 3 %, and a person parked
        // for 5 s, gone long enough for the track to end, then found again where they were.
        (PipelineRig rig, RecordingTrace trace) = Traced(
            PipelineRig.Settings(always: true) with { Labels = ["person"] },
            s =>
            [
                new Detection(PipelineRig.Walker(0.6), 0.9f, "vehicle", "car"),
                Person(new Box((float)(0.02 + (s * 0.01)), 0.78f, (float)(0.2 + (s * 0.01)), 0.795f)),
                .. s is < 5 or >= 10 ? [Person(PipelineRig.Walker(0.3))] : Array.Empty<Detection>(),
            ]);

        rig.Run(0, 15, _ => []);

        Assert.Contains(trace.Drops, d => d.Reason == DropReason.LabelNotLookedFor && d.Detection.Label == "vehicle");
        Assert.Contains(trace.Drops, d => d.Reason == DropReason.TooSmall && d.Detection.Box.Height < 0.03f);
        Assert.Contains(trace.Drops, d => d.Reason == DropReason.Stationary && d.At >= PipelineRig.At(10));
        Assert.DoesNotContain(trace.Drops, d => d.Reason == DropReason.Stationary && d.At < PipelineRig.At(10));

        // Each raw detection has exactly one verdict: dropped, or what the camera's tracker did with it.
        int raw = 0;
        foreach ((DateTimeOffset at, Detection[] found) in trace.Detections)
        {
            foreach (Detection detection in found)
            {
                raw++;
                int verdicts = trace.Drops.Count(d => d.At == at && d.Detection == detection)
                    + trace.Associations.Count(a => !a.Weak && a.At == at && a.Detection == detection);
                Assert.True(verdicts == 1, $"{detection} at {at:O} has {verdicts} verdicts");
            }
        }

        Assert.Equal(raw, trace.Drops.Count + trace.Associations.Count(a => !a.Weak));
        Assert.Equal(rig.DetectorCalls.Count, trace.Detections.Count);
        Assert.Equal(rig.Pipeline.TooSmall, trace.Drops.Count(d => d.Reason == DropReason.TooSmall));
    }

    [Fact]
    public void A_box_under_least_score_extends_a_live_track_as_matched_low()
    {
        // Least score 0.5: sure for 3 s, then 0.3 for 2 s.
        (PipelineRig rig, RecordingTrace trace) = Traced(
            PipelineRig.Settings(always: true),
            s => s < 5 ? [Person(PipelineRig.Walker(0.05 + (s * 0.05)), s < 3 ? 0.8f : 0.3f)] : []);

        rig.Run(0, 5, _ => []);

        var unsure = trace.Associations.Where(a => a.At >= PipelineRig.At(3)).ToList();
        Assert.NotEmpty(unsure);
        Assert.All(unsure, a =>
        {
            Assert.Equal(Association.MatchedLow, a.Outcome);
            Assert.Equal(1, a.Track);
            Assert.False(a.Weak);
        });
        Assert.Contains(trace.Associations, a => a.At < PipelineRig.At(3) && a.Outcome == Association.MatchedHigh && a.Track == 1);
    }

    [Fact]
    public void A_box_between_least_score_and_the_new_track_score_is_under_new_track()
    {
        // Least score 0.5, so a new track needs 0.6: a lone 0.55 starts nothing.
        (PipelineRig rig, RecordingTrace trace) = Traced(PipelineRig.Settings(always: true), s => [Person(PipelineRig.Walker(0.05 + (s * 0.05)), 0.55f)]);

        rig.Run(0, 4, _ => []);

        Assert.NotEmpty(trace.Associations);
        Assert.All(trace.Associations, a =>
        {
            Assert.Equal(Association.UnderNewTrack, a.Outcome);
            Assert.Equal(0, a.Track);
        });
        Assert.Equal(0, rig.TracksMade);
    }

    [Fact]
    public void A_lone_box_under_least_score_is_unmatched_low()
    {
        // A lone 0.3 under the least score of 0.5, and a 0.05 under the tracker's floor of 0.1.
        (PipelineRig rig, RecordingTrace trace) = Traced(
            PipelineRig.Settings(always: true),
            s => [Person(PipelineRig.Walker(0.05 + (s * 0.05)), 0.3f), Person(PipelineRig.Walker(0.7), 0.05f)]);

        rig.Run(0, 4, _ => []);

        Assert.NotEmpty(trace.Associations);
        Assert.All(trace.Associations, a => Assert.Equal(a.Detection.Score < 0.1f ? Association.BelowFloor : Association.UnmatchedLow, a.Outcome));
        Assert.Contains(trace.Associations, a => a.Outcome == Association.BelowFloor);
        Assert.Equal(0, rig.TracksMade);
    }

    [Fact]
    public void A_track_that_never_moves_is_held_not_moved_then_remembered()
    {
        (PipelineRig rig, RecordingTrace trace) = Traced(PipelineRig.Settings(always: true), s => s < 5 ? [Person(PipelineRig.Walker(0.3))] : []);

        rig.Run(0, 10, _ => []);

        var changes = trace.Changes.Where(c => c.Track == 1).ToList();
        Assert.Equal(TrackEvent.Confirmed, changes[0].Change);
        Assert.Contains(changes, c => c.Change == TrackEvent.Held && c.Hold == TrackHold.NotMoved);
        Assert.All(changes.Where(c => c.Change == TrackEvent.Held), c => Assert.Equal(TrackHold.NotMoved, c.Hold));
        (DateTimeOffset _, long _, TrackEvent last, TrackHold hold, bool weak) = changes[^1];
        Assert.Equal(TrackEvent.Remembered, last);
        Assert.Equal(TrackHold.NotMoved, hold);
        Assert.False(weak);
        Assert.DoesNotContain(changes, c => c.Change is TrackEvent.Reported or TrackEvent.Ended);
        Assert.Empty(rig.Tracks);
    }

    [Fact]
    public void A_track_in_an_exclude_zone_is_held_excluded()
    {
        // The walker starts inside the exclude zone and leaves it (ground point past 0.35) at 2.6 s.
        (PipelineRig rig, RecordingTrace trace) = Traced(PipelineRig.Settings([PipelineRig.Zone("x", "exclude", 0f, 0f, 0.35f, 1f)]));

        rig.Run(0, 20, s => Walking(s));

        DateTimeOffset reported = Assert.Single(trace.Changes, c => c.Change == TrackEvent.Reported).At;
        Assert.Equal(rig.Tracks[0].At, reported);
        Assert.Contains(trace.Changes, c => c.Change == TrackEvent.Held && c.Hold == TrackHold.Excluded && c.At < reported);
        Assert.Contains(trace.Zones, z => z.Zone == "x" && z.Entered);
        Assert.Contains(trace.Zones, z => z.Zone == "x" && !z.Entered && z.At <= reported);
        Assert.Contains(trace.Changes, c => c.Change == TrackEvent.Ended && c.Track == 1 && c.Hold == TrackHold.None);
    }

    [Fact]
    public void A_ptz_move_ends_tracks_with_ended_by_ptz()
    {
        (PipelineRig rig, RecordingTrace trace) = Traced(PipelineRig.Settings(ptz: true));
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 4, s => Walking(s));
        Assert.Contains(trace.Changes, c => c.Change == TrackEvent.Reported && c.Track == 1);

        rig.Pipeline.SetPtz(atHome: false, moving: true);
        rig.Pipeline.SetPtz(atHome: false, moving: false);

        (DateTimeOffset at, long _, TrackEvent _, TrackHold _, bool _) = Assert.Single(trace.Changes, c => c.Change == TrackEvent.Ended && c.Hold == TrackHold.EndedByPtz && c.Track == 1);
        Assert.Equal(rig.Now, at);
        Assert.Single(rig.Phase(TrackReportPhase.Ended));
    }

    [Fact]
    public void A_track_seen_away_from_home_is_marked_ptz_away()
    {
        (PipelineRig rig, RecordingTrace trace) = Traced(PipelineRig.Settings(ptz: true));
        rig.Pipeline.SetPtz(atHome: false, moving: false);
        rig.Pipeline.Trigger(PipelineRig.At(60));

        rig.Run(0, 4, s => Walking(s));

        Assert.Contains(trace.Changes, c => c.Change == TrackEvent.Reported && c.Hold == TrackHold.PtzAway);
    }

    [Fact]
    public void The_gate_says_why_a_frame_was_or_was_not_due()
    {
        // Always: at the cap of 5 a second, frames at 10 a second; every other frame is too soon.
        (PipelineRig always, RecordingTrace alwaysTrace) = Traced(PipelineRig.Settings(always: true));
        always.Run(0, 2, _ => []);
        Assert.Equal([(GateCause.Always, true), (GateCause.Rate, false)], alwaysTrace.Gates.Select(g => (g.Cause, g.Due)).Distinct().Order());

        // Server motion: asleep until the walker is seen moving.
        (PipelineRig motion, RecordingTrace motionTrace) = Traced(PipelineRig.Settings());
        motion.Run(0, 6, s => Walking(s, from: 2));
        Assert.Equal((GateCause.Asleep, false), (motionTrace.Gates[0].Cause, motionTrace.Gates[0].Due));
        Assert.Contains(motionTrace.Gates, g => g is { Cause: GateCause.Motion, Due: true });

        // A camera event until 3 s, then the 1 fps floor while the reported walker is alive, then asleep once the track ends.
        (PipelineRig trigger, RecordingTrace triggerTrace) = Traced(PipelineRig.Settings(source: MotionSource.Camera));
        trigger.Pipeline.Trigger(PipelineRig.At(3));
        trigger.Run(0, 16, s => Walking(s));
        Assert.All(triggerTrace.Gates.Where(g => g.Due && g.At < PipelineRig.At(3)), g => Assert.Equal(GateCause.Trigger, g.Cause));
        Assert.All(triggerTrace.Gates.Where(g => g.Due && g.At >= PipelineRig.At(3)), g => Assert.Equal(GateCause.Floor, g.Cause));
        Assert.Contains(triggerTrace.Gates, g => g is { Cause: GateCause.Floor, Due: true });
        Assert.Contains(triggerTrace.Gates, g => g is { Cause: GateCause.Rate, Due: false } && g.At > PipelineRig.At(3));
        Assert.Equal((GateCause.Asleep, false), (triggerTrace.Gates[^1].Cause, triggerTrace.Gates[^1].Due));

        // A PTZ camera that is moving.
        (PipelineRig ptz, RecordingTrace ptzTrace) = Traced(PipelineRig.Settings(ptz: true, source: MotionSource.Camera));
        ptz.Pipeline.SetPtz(atHome: false, moving: true);
        ptz.Run(0, 1, _ => []);
        Assert.Contains(ptzTrace.Gates, g => g is { Cause: GateCause.Ptz, Due: true });

        // One verdict for each frame, its due agreeing with the detector's calls.
        Assert.Equal(160, triggerTrace.Gates.Count);
        Assert.Equal(trigger.DetectorCalls, triggerTrace.Gates.Where(g => g.Due).Select(g => g.At));
    }

    [Fact]
    public void Motion_reports_its_share_against_the_wake_line()
    {
        (PipelineRig rig, RecordingTrace trace) = Traced(PipelineRig.Settings());

        rig.Run(0, 6, s => Walking(s, from: 2));

        // A sample every 200 ms: every other frame at 10 a second.
        Assert.InRange(trace.Motions.Count, 29, 31);
        Assert.All(trace.Motions, m => Assert.True(m.Sample.WakeShare > 0));
        Assert.All(trace.Motions.Where(m => m.At < PipelineRig.At(2)), m =>
        {
            Assert.True(m.Sample.ChangedShare < m.Sample.WakeShare);
            Assert.False(m.Sample.Active);
            Assert.All(m.Cells, b => Assert.Equal(0, b));
        });

        (DateTimeOffset _, MotionSample hit, byte[] cells) = trace.Motions.First(m => m.Sample.ChangedShare >= m.Sample.WakeShare);
        Assert.Equal(18, cells.Length);
        Assert.Contains(cells, b => b != 0);
        Assert.False(hit.Settling);
        Assert.Contains(trace.Motions, m => m.Sample.Active);
        Assert.True(rig.Pipeline.MotionActive);
    }

    [Fact]
    public void Weak_tracker_outcomes_are_marked_weak()
    {
        // Least score 0.5, the weak floor 0.2: a walker at 0.25 is the weak tracker's alone.
        (PipelineRig rig, RecordingTrace trace) = Traced(
            PipelineRig.Settings(always: true) with { WeakFloor = 0.2f },
            s => s < 6 ? [Person(PipelineRig.Walker(0.05 + (s * 0.1)), 0.25f)] : []);

        rig.Run(0, 12, _ => []);

        // The camera's tracker left each one under its least score; the weak tracker started a track from it and fed it.
        Assert.All(trace.Associations.Where(a => !a.Weak), a => Assert.Equal(Association.UnmatchedLow, a.Outcome));
        var weak = trace.Associations.Where(a => a.Weak).ToList();
        Assert.Equal(trace.Associations.Count(a => !a.Weak), weak.Count);
        Assert.Equal(Association.Started, weak[0].Outcome);
        Assert.All(weak.Skip(1), a => Assert.Equal(Association.MatchedHigh, a.Outcome));
        Assert.Contains(weak, a => a.Track == CameraPipeline.WeakNumbersFrom + 1);

        Assert.All(trace.Changes, c =>
        {
            Assert.True(c.Weak);
            Assert.Equal(CameraPipeline.WeakNumbersFrom + 1, c.Track);
        });
        Assert.Contains(trace.Changes, c => c.Change == TrackEvent.Confirmed);
        Assert.Contains(trace.Changes, c => c.Change == TrackEvent.Reported);
        Assert.Equal(TrackEvent.Ended, trace.Changes[^1].Change);
        Assert.Equal(0, rig.TracksMade);
    }

    [Fact]
    public void A_weak_track_folded_into_a_live_one_says_so()
    {
        // A weak walker alone for 3 s, then a sure one over it (F7): the weak track is that object seen less surely, so it ends,
        // and its end says why.
        (PipelineRig rig, RecordingTrace trace) = Traced(
            PipelineRig.Settings(always: true) with { WeakFloor = 0.2f },
            s => s < 8
                ? [Person(PipelineRig.Walker(0.05 + (s * 0.05)), 0.25f), .. s >= 3 ? [Person(PipelineRig.Walker(0.07 + (s * 0.05)))] : Array.Empty<Detection>()]
                : []);

        rig.Run(0, 12, _ => []);

        (DateTimeOffset _, long track, TrackEvent change, TrackHold hold, bool weak) = Assert.Single(trace.Changes, c => c.Hold == TrackHold.MergedIntoLive);
        Assert.Equal(CameraPipeline.WeakNumbersFrom + 1, track);
        Assert.Equal(TrackEvent.Ended, change);
        Assert.True(weak);
        Assert.Equal("merged_into_live", TraceCodes.Of(hold));
        Assert.DoesNotContain(trace.Changes, c => !c.Weak && c.Hold == TrackHold.MergedIntoLive);
    }

    [Fact]
    public void Live_analysis_leaves_the_motion_cells_off()
    {
        var rig = new PipelineRig(PipelineRig.Settings(), trace: null);

        rig.Run(0, 2, s => Walking(s));

        Assert.False(Assert.IsType<MotionDetector>(rig.Pipeline.Motion).CaptureCells);
    }

    [Fact]
    public void Every_verdict_has_its_own_snake_case_code()
    {
        string[] codes =
        [
            .. Enum.GetValues<GateCause>().Select(TraceCodes.Of),
            .. Enum.GetValues<DropReason>().Select(TraceCodes.Of),
            .. Enum.GetValues<Association>().Select(TraceCodes.Of),
            .. Enum.GetValues<TrackEvent>().Select(TraceCodes.Of),
            .. Enum.GetValues<TrackHold>().Select(TraceCodes.Of),
        ];

        Assert.All(codes, code => Assert.Matches("^[a-z]+(_[a-z]+)*$", code));
        Assert.Equal("under_new_track", TraceCodes.Of(Association.UnderNewTrack));
        Assert.Equal("label_not_looked_for", TraceCodes.Of(DropReason.LabelNotLookedFor));
        Assert.Equal("ended_by_ptz", TraceCodes.Of(TrackHold.EndedByPtz));

        // Within each kind a code is the value's name, so no two values share one.
        Assert.All(Enum.GetValues<Association>(), a => Assert.Equal(a.ToString(), TraceCodes.Of(a).Replace("_", string.Empty), ignoreCase: true));
        Assert.All(Enum.GetValues<GateCause>(), a => Assert.Equal(a.ToString(), TraceCodes.Of(a).Replace("_", string.Empty), ignoreCase: true));
        Assert.All(Enum.GetValues<DropReason>(), a => Assert.Equal(a.ToString(), TraceCodes.Of(a).Replace("_", string.Empty), ignoreCase: true));
        Assert.All(Enum.GetValues<TrackEvent>(), a => Assert.Equal(a.ToString(), TraceCodes.Of(a).Replace("_", string.Empty), ignoreCase: true));
        Assert.All(Enum.GetValues<TrackHold>(), a => Assert.Equal(a.ToString(), TraceCodes.Of(a).Replace("_", string.Empty), ignoreCase: true));
    }

    public static TheoryData<string> Scenes => [.. SceneScripts.Keys];

    private sealed record Scene(CameraSettings Settings, Func<double, Detection[]>? Script, Action<PipelineRig> Drive);

    private static readonly Dictionary<string, Scene> SceneScripts = new(StringComparer.Ordinal)
    {
        ["server motion through an alert and an exclude zone"] = new(
            PipelineRig.Settings([PipelineRig.Zone("a", "alert", 0.4f, 0f, 0.6f, 1f), PipelineRig.Zone("x", "exclude", 0.8f, 0f, 1f, 1f)]),
            null,
            rig => rig.Run(0, 60, s => s < 30 ? Walking(s, from: 2, to: 12) : Walking(s, from: 30, to: 36, left: 0.3))),
        ["a camera event, the floor and a parked object"] = new(
            PipelineRig.Settings(source: MotionSource.Camera),
            null,
            rig =>
            {
                rig.Pipeline.Trigger(PipelineRig.At(20));
                rig.Run(0, 60, s => s is < 5 or (>= 10 and < 15) ? [PipelineRig.Walker(0.3)] : Walking(s, from: 16, to: 26));
            }),
        ["weak detections, labels and small boxes"] = new(
            PipelineRig.Settings(always: true) with { WeakFloor = 0.2f, Labels = ["person"] },
            s => s >= 20 ? [] :
            [
                Person(PipelineRig.Walker(0.05 + (s * 0.04)), (int)(s * 5) % 4 == 0 ? 0.25f : 0.7f),
                Person(PipelineRig.Walker(0.8 - (s * 0.03)), 0.25f),
                new Detection(PipelineRig.Walker(0.5), 0.9f, "vehicle", "car"),
                Person(new Box(0.1f, 0.78f, 0.3f, 0.795f)),
            ],
            rig => rig.Run(0, 60, _ => [])),
        ["a PTZ move"] = new(
            PipelineRig.Settings([PipelineRig.Zone("a", "alert", 0.4f, 0f, 0.6f, 1f)], ptz: true),
            null,
            rig =>
            {
                rig.Pipeline.Trigger(PipelineRig.At(60));
                rig.Run(0, 10, s => Walking(s, to: 20));
                rig.Pipeline.SetPtz(atHome: false, moving: true);
                rig.Run(10, 12, s => Walking(s, to: 20));
                rig.Pipeline.SetPtz(atHome: false, moving: false);
                rig.Run(12, 40, s => Walking(s, to: 20));
                rig.Pipeline.SetPtz(atHome: true, moving: false);
                rig.Run(40, 60, s => Walking(s, from: 42, to: 50));
            }),
    };

    [Theory]
    [MemberData(nameof(Scenes))]
    public void The_trace_observer_off_changes_nothing_in_live_analysis(string name)
    {
        Scene scene = SceneScripts[name];
        var off = new PipelineRig(scene.Settings, scene.Script is null ? null : Scripted(scene.Script));
        scene.Drive(off);
        var trace = new RecordingTrace();
        var on = new PipelineRig(scene.Settings, scene.Script is null ? null : Scripted(scene.Script), trace);
        scene.Drive(on);

        Assert.Equal(Output(off), Output(on));
        Assert.NotEmpty(off.Tracks);
        Assert.NotEmpty(trace.Gates);
        Assert.NotEmpty(trace.Detections);
        Assert.NotEmpty(trace.Associations);
        Assert.NotEmpty(trace.Changes);
    }

    /// <summary>Everything the pipeline sent, and what it holds, in one comparable list.</summary>
    private static List<string> Output(PipelineRig rig)
    {
        List<string> lines =
        [
            .. rig.Tracks.Select(t =>
            {
                TrackReport r = t.Report;
                return string.Join('|', t.At.ToUnixTimeMilliseconds(), r.Number, r.Phase, r.Label, r.SubLabel, r.MaxScore, r.Start.ToUnixTimeMilliseconds(),
                    r.End?.ToUnixTimeMilliseconds(), Convert.ToHexString(r.BoxPath), Convert.ToHexString(r.GroundPath), string.Join(',', r.EnteredNow),
                    string.Join(',', r.Zones.Select(z => $"{z.ZoneId}:{z.In.ToUnixTimeMilliseconds()}:{z.Out?.ToUnixTimeMilliseconds()}")),
                    r.BestFrameAt?.ToUnixTimeMilliseconds(), Convert.ToHexString(r.BestFrameJpeg), r.PtzAway, r.Weak);
            }),
            .. rig.Motions.Select(m => $"motion|{m.Started}|{m.At.ToUnixTimeMilliseconds()}"),
            .. rig.DetectorCalls.Select(at => $"detector|{at.ToUnixTimeMilliseconds()}"),
            $"encodes|{rig.Encodes}|tooSmall|{rig.Pipeline.TooSmall}|stationary|{rig.Pipeline.Stationary}|made|{rig.TracksMade}|live|{rig.Pipeline.LiveTracks}",
        ];
        return lines;
    }
}
