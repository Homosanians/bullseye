using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// Look for applies to a track's own label, not to each box: a person read as an animal on some pictures is one track, reported as a
/// person; an event keeps the label it was opened with, and a reported track whose label changes goes on as a new track.
/// </summary>
public sealed class PipelineLabelTests
{
    private static Func<DecodedFrame, float, IReadOnlyList<Detection>> Scripted(Func<double, Detection[]> script) =>
        (frame, _) => script((frame.At - PipelineRig.Start).TotalSeconds);

    private static Detection Seen(double seconds, string label, float score) =>
        new(PipelineRig.Walker(0.05 + (seconds * 0.05)), score, label, null);

    private static (PipelineRig Rig, RecordingTrace Trace) Run(IReadOnlyList<string> labels, Func<double, Detection[]> script, double to = 10)
    {
        var trace = new RecordingTrace();
        var rig = new PipelineRig(PipelineRig.Settings(always: true) with { Labels = labels }, Scripted(script), trace);
        rig.Run(0, to, _ => []);
        rig.Pipeline.EndAll();
        return (rig, trace);
    }

    /// <summary>Each reported track's label: one per track, whatever phase.</summary>
    private static List<(long Number, string Label)> Reported(PipelineRig rig)
    {
        var tracks = rig.Tracks.Select(t => t.Report).GroupBy(r => r.Number).ToList();
        Assert.All(tracks, track => Assert.Single(track.Select(r => r.Label).Distinct()));
        return [.. tracks.Select(track => (track.Key, track.First().Label))];
    }

    // A person walking across in daylight: "animal" for the first 3 s at 0.83, then "person" at 0.82, a little less sure (as replayed).
    private static Detection[] AnimalThenPerson(double s) => s < 6 ? [Seen(s, s < 3 ? "animal" : "person", s < 3 ? 0.83f : 0.82f)] : [];

    [Fact]
    public void A_person_first_read_as_an_animal_makes_an_animal_event_then_a_person_event()
    {
        (PipelineRig rig, RecordingTrace trace) = Run(["person", "vehicle", "animal"], AnimalThenPerson);

        List<(long Number, string Label)> reported = Reported(rig);
        Assert.Equal(["animal", "person"], reported.Select(r => r.Label));
        Assert.Equal(1, rig.Phase(TrackReportPhase.Confirmed).Count(r => r.Label == "person"));

        // The animal event ends where the label changed, and the person event starts there.
        TrackReport animalEnd = Assert.Single(rig.Phase(TrackReportPhase.Ended), r => r.Label == "animal");
        TrackReport person = Assert.Single(rig.Phase(TrackReportPhase.Confirmed), r => r.Label == "person");
        Assert.True(animalEnd.End <= person.Start);
        Assert.True(person.Start >= PipelineRig.At(3));
        Assert.Contains(trace.Changes, c => c.Track == reported[0].Number && c.Change == TrackEvent.Ended && c.Hold == TrackHold.Relabelled);
        Assert.Equal("relabelled", TraceCodes.Of(TrackHold.Relabelled));
    }

    [Fact]
    public void Where_animals_are_not_looked_for_a_person_first_read_as_an_animal_is_one_person_event()
    {
        (PipelineRig rig, RecordingTrace trace) = Run(["person", "vehicle"], AnimalThenPerson);

        Assert.Equal(["person"], Reported(rig).Select(r => r.Label));
        Assert.Single(rig.Phase(TrackReportPhase.Confirmed));
        Assert.Contains(trace.Changes, c => c.Change == TrackEvent.Held && c.Hold == TrackHold.LabelNotLookedFor);
        Assert.Equal("label_not_looked_for", TraceCodes.Of(TrackHold.LabelNotLookedFor));

        // Its animal boxes were tracked, not dropped.
        Assert.DoesNotContain(trace.Drops, d => d.Reason == DropReason.LabelNotLookedFor);
    }

    [Fact]
    public void Where_animals_are_not_looked_for_an_animal_is_tracked_but_never_reported()
    {
        (PipelineRig rig, _) = Run(["person", "vehicle"], s => s < 6 ? [Seen(s, "animal", 0.8f)] : []);

        Assert.Empty(rig.Tracks);
        Assert.Equal(1, rig.TracksMade);
    }

    [Fact]
    public void Where_neither_people_nor_animals_are_looked_for_their_boxes_are_still_dropped()
    {
        (PipelineRig rig, RecordingTrace trace) = Run(["vehicle"], s => s < 6 ? [Seen(s, "animal", 0.8f)] : []);

        Assert.Empty(rig.Tracks);
        Assert.Equal(0, rig.TracksMade);
        Assert.Contains(trace.Drops, d => d.Reason == DropReason.LabelNotLookedFor && d.Detection.Label == "animal");
    }

    [Fact]
    public void A_dog_seen_as_an_animal_throughout_is_one_animal_event()
    {
        (PipelineRig rig, _) = Run(["person", "vehicle", "animal"], s => s < 6 ? [Seen(s, "animal", s % 1 < 0.5 ? 0.8f : 0.4f)] : []);

        Assert.Equal(["animal"], Reported(rig).Select(r => r.Label));
    }

    [Fact]
    public void Animal_and_person_by_turns_each_less_sure_open_at_most_two_events()
    {
        // Every picture flips the label, each box a little less sure than the one before: the label never moves off the first.
        (PipelineRig rig, _) = Run(
            ["person", "vehicle", "animal"],
            s => s < 6 ? [Seen(s, (int)Math.Round(s * 5) % 2 == 0 ? "animal" : "person", 0.95f - (float)(s * 0.05))] : []);

        Assert.InRange(Reported(rig).Count, 1, 2);
    }

    [Fact]
    public void A_surer_box_of_a_label_not_looked_for_keeps_the_report_as_it_is()
    {
        // A person reported, then one surer "animal" box on a camera not looking for animals: still the one person event.
        (PipelineRig rig, _) = Run(["person", "vehicle"], s => s < 6 ? [Seen(s, s is >= 3 and < 3.3 ? "animal" : "person", s is >= 3 and < 3.3 ? 0.95f : 0.8f)] : []);

        Assert.Equal(["person"], Reported(rig).Select(r => r.Label));
        Assert.Single(rig.Phase(TrackReportPhase.Ended));
    }
}
