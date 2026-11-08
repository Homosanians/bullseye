using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class StreamOffsetsTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0);
    private readonly TempDirectory _directory = new();
    private readonly ControlDatabase _control;
    private readonly StreamOffsetStore _store;

    public StreamOffsetsTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _store = new StreamOffsetStore(_control);
    }

    public void Dispose()
    {
        _control.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Drift_past_200_ms_raises_a_warning()
    {
        var recorder = new StreamOffsetRecorder(_store, _time);

        StreamOffsetRecord first = recorder.Record("gate", Reading(300))!;
        Assert.Null(first.Drift);
        Assert.False(StreamOffsets.Warns(first));

        _time.Advance(TimeSpan.FromHours(24));
        StreamOffsetRecord near = recorder.Record("gate", Reading(480))!;
        Assert.Equal(TimeSpan.FromMilliseconds(180), near.Drift);
        Assert.False(StreamOffsets.Warns(near));

        _time.Advance(TimeSpan.FromHours(24));
        StreamOffsetRecord far = recorder.Record("gate", Reading(250))!;
        Assert.Equal(TimeSpan.FromMilliseconds(230), far.Drift);
        Assert.True(StreamOffsets.Warns(far));
        Assert.Equal(far, _store.Find("gate"));
        Assert.Equal(T0.AddHours(48), far.Measured);
    }

    [Fact]
    public void An_answer_without_a_reading_leaves_the_stored_offset_alone()
    {
        var recorder = new StreamOffsetRecorder(_store, _time);
        StreamOffsetRecord kept = recorder.Record("gate", Reading(300))!;

        Assert.Null(recorder.Record("gate", new Tier2Reply { State = "done", Reason = "no_change" }));
        Assert.Null(recorder.Record("gate", new Tier2Reply { State = "no_footage", Reason = "gone" }));
        Assert.Equal(kept, _store.Find("gate"));
    }

    [Fact]
    public void An_unmeasured_camera_widens_the_window_by_500_ms()
    {
        var recorder = new StreamOffsetRecorder(_store, _time);
        DateTimeOffset from = T0.AddSeconds(10), to = T0.AddSeconds(12);

        Assert.Equal(new Tier2Window(from.AddMilliseconds(-500), to.AddMilliseconds(500), TimeSpan.Zero), recorder.Window("gate", from, to));

        recorder.Record("gate", Reading(-120));
        Assert.Equal(new Tier2Window(from, to, TimeSpan.FromMilliseconds(-120)), recorder.Window("gate", from, to));
    }

    [Fact]
    public void A_camera_is_measured_after_adoption_then_every_24_hours_and_a_failed_attempt_waits_an_hour()
    {
        Assert.True(StreamOffsets.Due(null, null, T0));
        Assert.False(StreamOffsets.Due(null, T0, T0.AddMinutes(59)));
        Assert.True(StreamOffsets.Due(null, T0, T0.AddHours(1)));

        var measured = new StreamOffsetRecord("gate", TimeSpan.FromMilliseconds(300), T0, null);
        Assert.False(StreamOffsets.Due(measured, T0, T0.AddHours(23)));
        Assert.True(StreamOffsets.Due(measured, T0, T0.AddHours(24)));
    }

    [Fact]
    public void The_core_jobs_module_is_the_one_no_module_can_be()
    {
        Assert.Equal(Bullseye.Control.Domain.Modules.ModuleTableRules.Core, Bullseye.Ai.Host.Tier2.StreamOffsetJob.Module);
    }

    private static Tier2Reply Reading(int offsetMs) =>
        new() { State = "done", StreamOffset = new StreamOffsetReading { OffsetMs = offsetMs, Score = 0.9, SubFrames = 100, MainFrames = 250 } };
}
