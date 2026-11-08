using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class StreamOffsetsTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0);
    private readonly TempDirectory _directory = new();
    private readonly ControlDatabase _control;
    private readonly StreamOffsetStore _store;
    private readonly StreamOffsetRecorder _recorder;

    public StreamOffsetsTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _store = new StreamOffsetStore(_control);
        _recorder = new StreamOffsetRecorder(_store, _time);
        AddCamera("gate");
    }

    public void Dispose()
    {
        _control.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Drift_past_200_ms_raises_a_warning()
    {
        StreamOffsetUpdate first = _recorder.Record("gate", Reading(300))!;
        Assert.Null(first.Record.Drift);
        Assert.False(first.Warns);

        _time.Advance(TimeSpan.FromHours(24));
        StreamOffsetUpdate near = _recorder.Record("gate", Reading(480))!;
        Assert.Equal(TimeSpan.FromMilliseconds(180), near.Record.Drift);
        Assert.False(near.Warns);

        _time.Advance(TimeSpan.FromHours(24));
        StreamOffsetUpdate far = _recorder.Record("gate", Reading(250))!;
        Assert.Equal(TimeSpan.FromMilliseconds(230), far.Record.Drift);
        Assert.True(far.Warns);
        Assert.Equal(far.Record, _store.Find("gate"));
        Assert.Equal(T0.AddHours(48), far.Record.Measured);
    }

    [Fact]
    public void A_coarse_measurement_warns_only_past_twice_its_resolution()
    {
        // A 4 fps sub stream: good to 125 ms, so two readings may differ by 250 ms without anything having moved.
        Assert.Equal(TimeSpan.FromMilliseconds(125), StreamOffsets.Resolution(subFps: 4, mainFps: 25));
        Assert.Equal(TimeSpan.FromMilliseconds(250), StreamOffsets.DriftThreshold(TimeSpan.FromMilliseconds(125)));
        Assert.Equal(StreamOffsets.DriftWarning, StreamOffsets.DriftThreshold(TimeSpan.FromMilliseconds(50)));

        _recorder.Record("gate", Reading(300, resolutionMs: 125));
        StreamOffsetUpdate moved = _recorder.Record("gate", Reading(540, resolutionMs: 125))!;
        Assert.False(moved.Warns);
        Assert.True(_recorder.Record("gate", Reading(250, resolutionMs: 125))!.Warns);
    }

    [Fact]
    public void An_answer_without_a_reading_leaves_the_stored_offset_alone()
    {
        StreamOffsetRecord kept = _recorder.Record("gate", Reading(300))!.Record;

        Assert.Null(_recorder.Record("gate", new Tier2Reply { State = "done", Reason = "no_change" }));
        Assert.Null(_recorder.Record("gate", new Tier2Reply { State = "no_footage", Reason = "gone" }));
        Assert.Equal(kept, _store.Find("gate"));
    }

    [Fact]
    public void An_unmeasured_camera_widens_the_window_by_500_ms()
    {
        DateTimeOffset from = T0.AddSeconds(10), to = T0.AddSeconds(12);

        // The moments too: each is scanned 500 ms either side until the camera is measured.
        Assert.Equal(
            new Tier2Window(from.AddMilliseconds(-500), to.AddMilliseconds(500), TimeSpan.Zero, TimeSpan.FromMilliseconds(500)),
            _recorder.Window("gate", from, to));

        _recorder.Record("gate", Reading(-120));
        Assert.Equal(new Tier2Window(from, to, TimeSpan.FromMilliseconds(-120), TimeSpan.Zero), _recorder.Window("gate", from, to));
    }

    [Fact]
    public void A_camera_is_measured_after_adoption_then_every_24_hours()
    {
        Assert.True(_recorder.Due("gate"));
        _recorder.Record("gate", Reading(300));
        Assert.False(_recorder.Due("gate"));

        _time.Advance(TimeSpan.FromHours(23));
        Assert.False(_recorder.Due("gate"));
        _time.Advance(TimeSpan.FromHours(1));
        Assert.True(_recorder.Due("gate"));
    }

    [Fact]
    public void Attempts_that_measure_nothing_back_off_1_2_4_hours_up_to_24()
    {
        Assert.Equal(
            [1, 2, 4, 8, 16, 24, 24],
            Enumerable.Range(1, 7).Select(n => StreamOffsets.RetryAfter(n).TotalHours));

        var nothing = new Tier2Reply { State = "done", Reason = "no_change" };
        foreach (int hours in new[] { 1, 2, 4 })
        {
            _recorder.Record("gate", nothing);
            _time.Advance(TimeSpan.FromHours(hours) - TimeSpan.FromMinutes(1));
            Assert.False(_recorder.Due("gate"));
            _time.Advance(TimeSpan.FromMinutes(1));
            Assert.True(_recorder.Due("gate"));
        }

        // A reading ends the back-off: the next is due a day later.
        _recorder.Record("gate", Reading(300));
        _time.Advance(TimeSpan.FromHours(24));
        Assert.True(_recorder.Due("gate"));
    }

    [Fact]
    public void Removing_a_camera_removes_its_offset_and_a_late_reading_for_it_is_refused()
    {
        _recorder.Record("gate", Reading(300));
        var cameras = new CameraStore(_control, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), _time);

        Assert.NotNull(cameras.Delete("gate"));
        Assert.Null(_store.Find("gate"));

        Assert.Null(_recorder.Record("gate", Reading(320)));
        Assert.Null(_store.Find("gate"));
        Assert.False(_store.Put(new StreamOffsetRecord("never", TimeSpan.Zero, T0, null)));
    }

    [Fact]
    public void A_grant_for_an_offset_job_covers_exactly_what_the_ai_host_reads()
    {
        DateTimeOffset from = T0, to = T0.AddSeconds(20);

        Assert.Equal(
            [new RecordedExtent("sub", from, to), new RecordedExtent("main", from.AddSeconds(-3), to.AddSeconds(3))],
            StreamOffsets.Reads(from, to));
        Assert.Equal(
            StreamOffsets.Reads(from, to).Select(read => (read.Stream, read.From, read.To)),
            Bullseye.Ai.Host.Tier2.StreamOffsetJob.Reads(from, to).Select(read => (read.Role.ToString().ToLowerInvariant(), read.From, read.To)));
        Assert.Equal(StreamOffsets.MaxLag, Bullseye.Ai.Domain.Tier2.StreamOffset.MaxLag);
    }

    [Fact]
    public void The_core_jobs_module_is_the_one_no_module_can_be()
    {
        Assert.Equal(Bullseye.Control.Domain.Modules.ModuleTableRules.Core, Bullseye.Ai.Host.Tier2.StreamOffsetJob.Module);
    }

    private void AddCamera(string id)
    {
        using SqliteConnection connection = _control.Connect();
        using SqliteCommand insert = connection.CreateCommand();
        insert.CommandText = "INSERT INTO cameras (id, name, manufacturer, model, host, secret, created_ms) VALUES ($id, 'Gate', 'Sim', 'H264', '192.0.2.80', x'00', 0);";
        insert.Parameters.AddWithValue("$id", id);
        insert.ExecuteNonQuery();
    }

    private static Tier2Reply Reading(int offsetMs, int resolutionMs = 50) =>
        new()
        {
            State = "done",
            StreamOffset = new StreamOffsetReading { OffsetMs = offsetMs, Score = 0.9, Prominence = 0.4, ResolutionMs = resolutionMs, SubFrames = 100, MainFrames = 250 },
        };
}
