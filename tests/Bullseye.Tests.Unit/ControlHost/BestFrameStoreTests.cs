using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class BestFrameStoreTests : IDisposable
{
    private const string Site = "0123456789abcdef";
    private const string S1 = AnalysisResultsIngestTests.S1;
    private static readonly DateTimeOffset B = LogsHarness.Start.AddMinutes(-30);

    private readonly LogsHarness _harness = new();
    private readonly ObjectStore _objects;
    private readonly BestFrameStore _frames;
    private readonly AnalysisResultsIngest _ingest;

    public BestFrameStoreTests()
    {
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        _frames = new BestFrameStore(_harness.Directory.Path, _harness.Loggers);
        _ingest = new AnalysisResultsIngest(_objects, _harness.Open, _frames, new FakeAiHost(), Site, _harness.Time, _harness.Loggers);
    }

    public void Dispose()
    {
        _ingest.Dispose();
        _harness.Dispose();
    }

    private string Folder => Path.Combine(_harness.Directory.Path, BestFrameStore.FolderName);

    private ObjectRow Track(string phase, string trackId, DateTimeOffset start, byte[] jpeg, DateTimeOffset? end = null)
    {
        _ingest.Apply(new AnalysisResult { Track = AnalysisResultsIngestTests.Track(phase, trackId: trackId, start: start, end: end, jpeg: jpeg) });
        return _objects.ByTrack("gate", trackId, start)!;
    }

    [Fact]
    public void A_best_frame_is_deleted_with_its_object()
    {
        ObjectRow row = Track("ended", $"{Site}:{S1}:1", B, [0xff, 0xd8, 1], end: B.AddSeconds(5));
        string file = _frames.PathOf(row.BestFrameRef!)!;
        Assert.True(File.Exists(file));
        RunSql($"INSERT INTO alert_matches (id, rule_id, rule_name, urgency, camera_id, event_id, start_ms, trigger, updated_ms) VALUES ('m1', 'r', 'Gate', 'normal', 'gate', '{row.EventId}', 1, 'enters', 1);");
        RunSql("INSERT INTO alert_marks (alert_id, user_id, reviewed_ms) VALUES ('m1', 'u', 1);");
        RunSql($"INSERT INTO object_links (object_id_a, object_id_b, reason, score, created_ms) VALUES ('{row.Id}', 'zz', 'same_moment', 1, 1);");
        var events = new EventStore(_harness.Database, _harness.Time, _frames);

        Assert.Equal(1, events.Purge(LogsHarness.Start.AddDays(1), keepAtMost: 1000));

        Assert.False(File.Exists(file));
        Assert.Empty(_harness.Rows("objects"));
        Assert.Empty(_harness.Rows("review_items"));
        Assert.Empty(_harness.Rows("alert_marks"));
        Assert.Empty(_harness.Rows("object_links"));
    }

    [Fact]
    public async Task The_sweep_deletes_best_frames_older_than_the_oldest_footage()
    {
        ObjectRow old = Track("ended", $"{Site}:{S1}:1", B, [0xff, 0xd8, 1], end: B.AddSeconds(5));
        ObjectRow kept = Track("ended", $"{Site}:{S1}:2", B.AddMinutes(20), [0xff, 0xd8, 2], end: B.AddMinutes(20).AddSeconds(5));
        string oldFile = _frames.PathOf(old.BestFrameRef!)!;
        var media = new FakeMediaCore
        {
            // The sub stream's footage starts ten minutes in; the main stream's reaches further back and does not count.
            Extent = _ => new Wire.ExtentReply
            {
                Streams =
                {
                    new Wire.StreamExtent { Role = Wire.StreamRole.Main, Range = new Wire.TimeRange { StartUnixMs = B.AddDays(-1).ToUnixTimeMilliseconds(), EndUnixMs = LogsHarness.Start.ToUnixTimeMilliseconds() } },
                    new Wire.StreamExtent { Role = Wire.StreamRole.Sub, Range = new Wire.TimeRange { StartUnixMs = B.AddMinutes(10).ToUnixTimeMilliseconds(), EndUnixMs = LogsHarness.Start.ToUnixTimeMilliseconds() } },
                },
            },
        };
        using var sweep = new BestFrameSweep(_objects, _frames, media, _harness.Time, _harness.Loggers);

        await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.False(File.Exists(oldFile));
        Assert.Null(_objects.Find(old.Id)!.BestFrameRef);
        Assert.Equal(kept.BestFrameRef, _objects.Find(kept.Id)!.BestFrameRef);
        Assert.True(File.Exists(_frames.PathOf(kept.BestFrameRef!)));
    }

    private static Wire.StreamExtent Extent(Wire.StreamRole role, DateTimeOffset start) =>
        new() { Role = role, Range = new Wire.TimeRange { StartUnixMs = start.ToUnixTimeMilliseconds(), EndUnixMs = LogsHarness.Start.ToUnixTimeMilliseconds() } };

    [Fact]
    public async Task An_orphan_best_frame_older_than_the_footage_is_swept()
    {
        // A file no row refers to (its write to the log failed), two days before the footage starts; and one of today.
        string orphan = _frames.Write("gate", new string('1', 32), B.AddDays(-2), [0xff, 0xd8, 1]);
        string today = _frames.Write("gate", new string('2', 32), B, [0xff, 0xd8, 2]);
        var media = new FakeMediaCore { Extent = _ => new Wire.ExtentReply { Streams = { Extent(Wire.StreamRole.Sub, B.AddMinutes(-5)) } } };
        using var sweep = new BestFrameSweep(_objects, _frames, media, _harness.Time, _harness.Loggers);

        await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.Null(_frames.PathOf(orphan));
        Assert.NotNull(_frames.PathOf(today));
    }

    [Fact]
    public async Task A_camera_without_a_sub_range_falls_back_to_the_main_stream()
    {
        ObjectRow old = Track("ended", $"{Site}:{S1}:1", B, [0xff, 0xd8, 1], end: B.AddSeconds(5));
        ObjectRow kept = Track("ended", $"{Site}:{S1}:2", B.AddMinutes(20), [0xff, 0xd8, 2], end: B.AddMinutes(20).AddSeconds(5));
        var media = new FakeMediaCore { Extent = _ => new Wire.ExtentReply { Streams = { Extent(Wire.StreamRole.Main, B.AddMinutes(10)) } } };
        using var sweep = new BestFrameSweep(_objects, _frames, media, _harness.Time, _harness.Loggers);

        await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.Null(_objects.Find(old.Id)!.BestFrameRef);
        Assert.NotNull(_frames.PathOf(kept.BestFrameRef!));
    }

    [Fact]
    public async Task A_camera_with_no_footage_on_either_stream_keeps_its_best_frames_and_refs()
    {
        // Recording set to Never with detection on, or a camera just adopted: its best frames are the only evidence there is.
        ObjectRow today = Track("ended", $"{Site}:{S1}:1", B, [0xff, 0xd8, 1], end: B.AddSeconds(5));
        string older = _frames.Write("gate", new string('1', 32), B.AddDays(-3), [0xff, 0xd8, 2]);
        using var sweep = new BestFrameSweep(_objects, _frames, new FakeMediaCore(), _harness.Time, _harness.Loggers);

        await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.Equal(today.BestFrameRef, _objects.Find(today.Id)!.BestFrameRef);
        Assert.NotNull(_frames.PathOf(today.BestFrameRef!));
        Assert.NotNull(_frames.PathOf(older));
    }

    [Fact]
    public async Task An_object_that_starts_before_midnight_loses_its_ref_with_its_day_folder()
    {
        DateTimeOffset midnight = new(B.UtcDateTime.Date, TimeSpan.Zero);
        TrackChange late = AnalysisResultsIngestTests.Track("ended", trackId: $"{Site}:{S1}:1", start: midnight.AddSeconds(-10), end: midnight.AddSeconds(20), jpeg: [0xff, 0xd8, 1]);
        late.BestFrameAtUnixMs = midnight.AddSeconds(5).ToUnixTimeMilliseconds();
        _ingest.Apply(new AnalysisResult { Track = late });
        ObjectRow row = _objects.ByTrack("gate", $"{Site}:{S1}:1", midnight.AddSeconds(-10))!;
        string file = _frames.PathOf(row.BestFrameRef!)!;

        // The footage starts after midnight and before the best frame: the object's day folder (the day before) goes.
        var media = new FakeMediaCore { Extent = _ => new Wire.ExtentReply { Streams = { Extent(Wire.StreamRole.Sub, midnight.AddSeconds(1)) } } };
        using var sweep = new BestFrameSweep(_objects, _frames, media, _harness.Time, _harness.Loggers);
        await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.False(File.Exists(file));
        Assert.Null(_objects.Find(row.Id)!.BestFrameRef);
    }

    [Fact]
    public async Task A_camera_whose_files_cannot_be_deleted_does_not_stop_the_sweep_of_the_others()
    {
        string gate = Path.Combine(_frames.Folder, "gate");
        var frames = new BestFrameStore(_harness.Directory.Path, _harness.Loggers, BestFrameStore.DefaultCap, folder =>
        {
            if (folder.StartsWith(gate + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new IOException("the disk refused");
            }

            Directory.Delete(folder, recursive: true);
        });
        string stuck = frames.Write("gate", new string('1', 32), B.AddDays(-3), [0xff, 0xd8, 1]);
        string swept = frames.Write("yard", new string('2', 32), B.AddDays(-3), [0xff, 0xd8, 2]);
        var media = new FakeMediaCore { Extent = _ => new Wire.ExtentReply { Streams = { Extent(Wire.StreamRole.Sub, B) } } };
        using var sweep = new BestFrameSweep(_objects, frames, media, _harness.Time, _harness.Loggers);

        await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.NotNull(frames.PathOf(stuck));
        Assert.Null(frames.PathOf(swept));
        Assert.Contains(_harness.Logs.Lines, line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public async Task A_camera_the_media_core_does_not_answer_for_keeps_its_files()
    {
        ObjectRow old = Track("ended", $"{Site}:{S1}:1", B, [0xff, 0xd8, 1], end: B.AddSeconds(5));
        string orphan = _frames.Write("gate", new string('1', 32), B.AddDays(-2), [0xff, 0xd8, 1]);
        var media = new FakeMediaCore { Down = true };
        using var sweep = new BestFrameSweep(_objects, _frames, media, _harness.Time, _harness.Loggers);

        await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.NotNull(_frames.PathOf(orphan));
        Assert.Equal(old.BestFrameRef, _objects.Find(old.Id)!.BestFrameRef);
        Assert.NotNull(_frames.PathOf(old.BestFrameRef!));
    }

    [Fact]
    public void The_newest_day_alone_over_the_cap_loses_its_oldest_files_first()
    {
        var frames = new BestFrameStore(_harness.Directory.Path, _harness.Loggers, cap: 100);
        byte[] jpeg = [.. Enumerable.Repeat((byte)0xab, 40)];
        string first = frames.Write("gate", new string('1', 32), B, jpeg);
        string second = frames.Write("gate", new string('2', 32), B, jpeg);
        string third = frames.Write("gate", new string('3', 32), B, jpeg);

        Assert.Null(frames.PathOf(first));
        Assert.NotNull(frames.PathOf(second));
        Assert.NotNull(frames.PathOf(third));
    }

    [Fact]
    public void The_best_frame_folder_stays_under_its_cap()
    {
        var frames = new BestFrameStore(_harness.Directory.Path, _harness.Loggers, cap: 100);
        byte[] jpeg = [.. Enumerable.Repeat((byte)0xab, 40)];
        string first = frames.Write("gate", new string('1', 32), B.AddDays(-2), jpeg);
        string second = frames.Write("yard", new string('2', 32), B.AddDays(-1), jpeg);
        string third = frames.Write("gate", new string('3', 32), B, jpeg);

        // The oldest day went; what is left is under the cap.
        Assert.Null(frames.PathOf(first));
        Assert.NotNull(frames.PathOf(second));
        Assert.NotNull(frames.PathOf(third));
        Assert.True(Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length) <= 100);
    }

    [Fact]
    public void A_ref_outside_the_folder_is_refused()
    {
        string outside = Path.Combine(_harness.Directory.Path, "secret.jpg");
        File.WriteAllBytes(outside, [1]);
        string written = _frames.Write("gate", new string('a', 32), B, [0xff, 0xd8]);

        foreach (string reference in new[] { "../secret.jpg", "gate/../../secret.jpg", "/secret.jpg", outside, "gate\\2026-10-24\\x.jpg", "gate/2026-10-24/../../../secret.jpg", "" })
        {
            Assert.Null(_frames.PathOf(reference));
            _frames.Delete([reference]);
        }

        Assert.True(File.Exists(outside));
        Assert.NotNull(_frames.PathOf(written));
        Assert.Throws<ArgumentException>(() => _frames.Write("../gate", new string('a', 32), B, [1]));
        Assert.Throws<ArgumentException>(() => _frames.Write("gate", "../../x", B, [1]));
    }

    [Fact]
    public void The_best_frame_bytes_of_a_result_are_written_by_the_control_host_alone()
    {
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xe0, 5, 6, 7];

        ObjectRow row = Track("confirmed", $"{Site}:{S1}:1", B, jpeg);

        // The bytes come over the contract and this host writes the one file, under <data>/objects/.
        Assert.Equal(jpeg, File.ReadAllBytes(_frames.PathOf(row.BestFrameRef!)!));
        string file = Assert.Single(Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.GetFullPath(file), _frames.PathOf(row.BestFrameRef!));
        Assert.False(Path.IsPathRooted(row.BestFrameRef));
        Assert.Equal(B.AddSeconds(1), row.BestFrameAt);

        // A later best frame replaces the file in place.
        TrackChange better = AnalysisResultsIngestTests.Track("updated", trackId: $"{Site}:{S1}:1", start: B, box: [4], jpeg: [0xff, 0xd8, 9]);
        better.BestFrameAtUnixMs = B.AddSeconds(3).ToUnixTimeMilliseconds();
        _ingest.Apply(new AnalysisResult { Track = better });
        Assert.Equal([0xff, 0xd8, 9], File.ReadAllBytes(_frames.PathOf(row.BestFrameRef!)!));
        Assert.Single(Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories));
    }

    private void RunSql(string sql) =>
        _harness.Database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command.ExecuteNonQuery();
        });
}
