using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Recording;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>The index's audio of each segment (schema version 2): what the recorder reports, what recovery rebuilds, and the migration.</summary>
public sealed class AudioIndexTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    private string IndexPath => Path.Combine(_directory.Path, SegmentIndex.FileName);

    public void Dispose() => _directory.Dispose();

    private SegmentIndex Open(ISegmentStore store, out IndexRecovery recovery) =>
        SegmentIndex.OpenOrRebuild(IndexPath, store, TimeProvider.System, out recovery);

    private static object? Scalar(string path, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    /// <summary>A recorded muxed segment, the growths its recorder reported, and its store.</summary>
    private static (AudioRun Run, StoredSegment Segment) Recorded(bool hole = false)
    {
        var run = new AudioRun();
        run.Feed(0, (10 * RecorderHarness.S) - RecorderHarness.F, silentAt: hole ? ticks => ticks >= 3 * RecorderHarness.S && ticks < 5 * RecorderHarness.S : null);
        run.Recorder.Complete();
        return (run, Assert.Single(run.Harness.Store.Inner.Segments));
    }

    [Fact]
    public void Each_audio_fragment_and_filled_span_the_recorder_reports_is_kept_with_the_segment()
    {
        (AudioRun run, StoredSegment segment) = Recorded(hole: true);
        IReadOnlyList<(SegmentId Id, SegmentGrowth Growth)> growths = run.Growths;
        using SegmentIndex index = Open(new InMemorySegmentStore(), out _);

        index.Opened(segment.Id, 100);
        foreach ((SegmentId id, SegmentGrowth growth) in growths)
        {
            index.Grown(id, growth.SizeBytes, growth.DurationTicks, growth.AudioOnly ? null : growth.Keyframe, growth.Audio);
        }

        SegmentAudioInfo reported = growths[^1].Growth.Audio!;
        Assert.Equal(reported, index.AudioOf(segment.Id));
        index.Closed(segment.Id);

        SegmentAudioInfo stored = index.AudioOf(segment.Id)!;
        Assert.Equal(AudioRun.Aac.Codec, stored.Format.Codec);
        Assert.Equal(AudioRun.Aac.Configuration.ToArray(), stored.Format.Configuration.ToArray());
        Assert.Equal(reported.Fragments, stored.Fragments);
        Assert.Equal(reported.Filled, stored.Filled);
        Assert.NotEmpty(stored.Filled);
        Assert.Null(stored.ExpiredAt);
        Assert.Equal(segment.Bytes.Length, index.Find(segment.Id)!.SizeBytes);

        // Only video fragments are keyframes.
        Assert.Equal(growths.Count(growth => !growth.Growth.AudioOnly), index.Keyframes(segment.Id)!.Count);
        Assert.Equal(stored.Fragments, index.AudioOf("gate", StreamRole.Main, segment.Id.StartUtc.ToUnixTimeMilliseconds())!.Fragments);
    }

    [Fact]
    public void A_segment_without_audio_has_none_and_a_removed_segment_takes_its_audio_with_it()
    {
        (AudioRun run, StoredSegment segment) = Recorded();
        using SegmentIndex index = Open(new InMemorySegmentStore(), out _);
        var plain = new SegmentId("gate", StreamRole.Sub, segment.Id.StartUtc);
        index.Opened(plain, 100);
        index.Grown(plain, 200, 90_000, new KeyframeEntry(0, 100));
        index.Closed(plain);
        index.Opened(segment.Id, 100);
        SegmentGrowth last = run.Growths[^1].Growth;
        index.Grown(segment.Id, last.SizeBytes, last.DurationTicks, null, last.Audio);
        index.Closed(segment.Id);

        Assert.Null(index.AudioOf(plain));
        Assert.NotNull(index.AudioOf(segment.Id));

        index.Removed([segment.Id]);

        Assert.Null(index.AudioOf(segment.Id));
        Assert.Equal(0L, Scalar(IndexPath, "SELECT COUNT(*) FROM audio;"));
    }

    [Fact]
    public void Recovery_rebuilds_the_audio_fragments_of_a_muxed_segment_from_its_file()
    {
        (AudioRun run, StoredSegment segment) = Recorded(hole: true);
        SegmentAudioInfo reported = run.Growths[^1].Growth.Audio!;

        using SegmentIndex index = Open(run.Harness.Store.Inner, out IndexRecovery recovery);

        Assert.Equal(1, recovery.Added);
        SegmentAudioInfo rebuilt = index.AudioOf(segment.Id)!;
        Assert.Equal(reported.Fragments.Select(place => (place.Offset, place.Size)), rebuilt.Fragments.Select(place => (place.Offset, place.Size)));
        Assert.All(reported.Fragments.Zip(rebuilt.Fragments), pair => Assert.InRange(pair.Second.StartMs - pair.First.StartMs, -1, 1));
        Assert.Equal(("AAC", 16000, 1), (rebuilt.Format.Codec, rebuilt.Format.SampleRate, rebuilt.Format.Channels));

        // Which frames were silence only the recorder knew.
        Assert.Empty(rebuilt.Filled);
        Assert.Equal(10 * RecorderHarness.S, index.Find(segment.Id)!.DurationTicks);
    }

    [Fact]
    public void An_index_of_version_1_is_brought_up_to_version_2_and_keeps_every_row()
    {
        var store = new InMemorySegmentStore();
        var id = new SegmentId("gate", StreamRole.Main, RecorderHarness.StartUtc);
        using (SegmentIndex index = Open(store, out _))
        {
            index.Opened(id, 100);
            index.Grown(id, 500, 90_000, new KeyframeEntry(0, 100));
            index.Closed(id);
        }

        // Version 1 is version 2 without the audio table.
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexPath, Pooling = false }.ToString()))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE audio; UPDATE meta SET value = '1' WHERE key = 'schema_version';";
            command.ExecuteNonQuery();
        }

        using (SegmentIndex index = Open(store, out IndexRecovery recovery))
        {
            Assert.False(recovery.Rebuilt);
            Assert.Equal(500, index.Find(id)!.SizeBytes);
            Assert.Equal([new KeyframeEntry(0, 100)], index.Keyframes(id));
            Assert.Null(index.AudioOf(id));
        }

        Assert.Equal("2", Scalar(IndexPath, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal(0L, Scalar(IndexPath, "SELECT COUNT(*) FROM audio;"));
        Assert.Equal(2, SegmentIndexSchema.Version);
    }
}
