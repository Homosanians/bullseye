using Bullseye.Media.Domain;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>
/// The index as the media core uses it: every recorder of the volume reports from a pool thread of its own,
/// all at once, while a reconcile, a drop and the readers run beside them. No lock in front of the index.
/// </summary>
public sealed class SegmentIndexConcurrencyTests : IDisposable
{
    private const long Second = MediaTime.ClockRate;
    private const int Segments = 150;
    private const int Fragments = 6;
    private const int OnDisk = 400;
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(60);

    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    private static readonly string[] Cameras = ["gate", "yard", "barn", "door"];

    private static (string Camera, StreamRole Stream)[] Recorders() =>
        [.. Cameras.SelectMany(camera => (IEnumerable<(string, StreamRole)>)[(camera, StreamRole.Main), (camera, StreamRole.Sub)])];

    private static SegmentId Id(string camera, StreamRole stream, int segment) => new(camera, stream, T0.AddSeconds(segment * 10));

    /// <summary>The size a fragment brings a segment to; different for every recorder and segment, so a row in the wrong place shows.</summary>
    private static long Size(int recorder, int segment, int fragment) => 100 + (recorder * 1_000_000L) + (segment * 1_000L) + ((fragment + 1) * 10L);

    [Fact]
    public async Task Recorders_writing_their_files_beside_repeated_reconciles_and_retention_on_other_threads_leave_rows_as_files_and_reports_say()
    {
        // The scans now see the recorders' own files, being written and just closed; retention deletes old files and
        // their rows, forgets one, and prunes drops, all from threads of their own.
        var store = new Bullseye.Tests.Unit.Host.SharedStore();
        var old = Enumerable.Range(0, OnDisk).Select(i => new SegmentId("old", StreamRole.Main, T0.AddDays(-1).AddSeconds(i * 10))).ToArray();
        foreach (SegmentId id in old)
        {
            store.Write(id);
        }

        using var index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), store, TimeProvider.System, out _, fill: false, verify: false);
        (string Camera, StreamRole Stream)[] recorders = Recorders();
        using var go = new Barrier(recorders.Length + 2);
        using var stop = new CancellationTokenSource();
        var removed = new System.Collections.Concurrent.ConcurrentBag<SegmentId>();
        int scans = 0;

        Task[] recording = [.. recorders.Select((recorder, number) => Task.Factory.StartNew(
            () =>
            {
                byte[] header = new byte[100 + number];
                byte[] fragment = new byte[10];
                go.SignalAndWait(Soon);
                for (int segment = 0; segment < Segments; segment++)
                {
                    SegmentId id = Id(recorder.Camera, recorder.Stream, segment);
                    using (ISegmentWriter writer = store.Begin(id, header))
                    {
                        index.Opened(id, header.Length);
                        for (int f = 0; f < Fragments; f++)
                        {
                            writer.Append(fragment);
                            index.Grown(id, header.Length + ((f + 1) * 10L), (f + 1) * Second, new KeyframeEntry((uint)(f * Second), (uint)(header.Length + (f * 10))));
                        }

                        writer.Complete();
                    }

                    index.Closed(id);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default))];

        Task scanning = Task.Factory.StartNew(
            () =>
            {
                go.SignalAndWait(Soon);
                while (!stop.IsCancellationRequested)
                {
                    index.AddMissing(store);
                    Interlocked.Increment(ref scans);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        Task retention = Task.Factory.StartNew(
            () =>
            {
                go.SignalAndWait(Soon);
                while (!stop.IsCancellationRequested)
                {
                    SegmentId[] expired = [.. index.ClosedBefore("old", StreamRole.Main, T0).Take(20).Select(segment => segment.Id)];
                    foreach (SegmentId id in expired)
                    {
                        store.Delete(id);
                        removed.Add(id);
                    }

                    if (expired.Length > 1)
                    {
                        index.Removed(expired[..^1]);
                        index.Forget(expired[^1]);
                    }
                    else if (expired.Length == 1)
                    {
                        index.Forget(expired[0]);
                    }

                    index.ForgetDropsBefore(T0.AddDays(-30));
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        await Task.WhenAll(recording).WaitAsync(Soon);
        await stop.CancelAsync();
        await Task.WhenAll(scanning, retention).WaitAsync(Soon);
        IndexRecovery last = index.AddMissing(store);

        // Every recorded segment has the row its reports gave it, never a short one a scan made from a file being written.
        for (int number = 0; number < recorders.Length; number++)
        {
            for (int segment = 0; segment < Segments; segment++)
            {
                SegmentId id = Id(recorders[number].Camera, recorders[number].Stream, segment);
                Assert.Equal(new IndexedSegment(id, Fragments * Second, 100 + number + (Fragments * 10L), Open: false), index.Find(id));
                Assert.Equal(Fragments, index.Keyframes(id)!.Count);
            }
        }

        // What retention deleted stays gone; every other file has its row; nothing was left to add.
        Assert.All(removed, id => Assert.Null(index.Find(id)));
        Assert.Equal((recorders.Length * Segments) + OnDisk - removed.Distinct().Count(), index.AllClosed().Count);
        Assert.Equal(0, last.Added);
        Assert.True(Volatile.Read(ref scans) > 0);
        Assert.Equal(0, index.Totals().OpenBytes);
    }

    [Fact]
    public async Task Recorders_reporting_all_at_once_beside_a_reconcile_and_the_readers_leave_every_row_as_it_was_reported()
    {
        // Files the index has no row for, of a camera nobody records now, for the reconcile to find while the recorders report.
        var store = new InMemorySegmentStore();
        for (int i = 0; i < OnDisk; i++)
        {
            using ISegmentWriter writer = store.Begin(new SegmentId("old", StreamRole.Main, T0.AddDays(-1).AddSeconds(i * 10)), new byte[] { 1, 2, 3 });
            writer.Complete();
        }

        using var index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), store, TimeProvider.System, out _, fill: false, verify: false);
        (string Camera, StreamRole Stream)[] recorders = Recorders();
        using var go = new Barrier(recorders.Length + 3);
        using var stop = new CancellationTokenSource();

        Task[] reporting = [.. recorders.Select((recorder, number) => Task.Factory.StartNew(
            () =>
            {
                go.SignalAndWait(Soon);
                for (int segment = 0; segment < Segments; segment++)
                {
                    SegmentId id = Id(recorder.Camera, recorder.Stream, segment);
                    index.Opened(id, 100);
                    for (int fragment = 0; fragment < Fragments; fragment++)
                    {
                        index.Grown(id, Size(number, segment, fragment), (fragment + 1) * Second, new KeyframeEntry((uint)(fragment * Second), (uint)Size(number, segment, fragment - 1)));
                    }

                    index.Closed(id);
                    if (segment % 50 == 0)
                    {
                        index.Dropped(new DropRange(recorder.Camera, recorder.Stream, id.StartUtc.AddSeconds(7), id.StartUtc.AddSeconds(8), DropCause.WriterBehind));
                    }
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default))];

        Task<IndexRecovery> reconcile = Task.Factory.StartNew(
            () =>
            {
                go.SignalAndWait(Soon);
                return index.AddMissing(store);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        int reads = 0;
        Task[] readers = [.. Enumerable.Range(0, 2).Select(reader => Task.Factory.StartNew(
            () =>
            {
                go.SignalAndWait(Soon);
                while (!stop.IsCancellationRequested)
                {
                    // Whatever moment a reader catches: no segment twice, none longer than reported, nothing negative.
                    IReadOnlyList<IndexedSegment> seen = index.Segments("gate", StreamRole.Main, T0, T0.AddHours(1));
                    Assert.Equal(seen.Count, seen.Select(segment => segment.Id).Distinct().Count());
                    Assert.All(seen, segment => Assert.InRange(segment.DurationTicks, 0, Fragments * Second));
                    IndexTotals totals = index.Totals();
                    Assert.True(totals.Segments >= 0 && totals.ClosedBytes >= 0 && totals.OpenBytes >= 0);
                    Interlocked.Increment(ref reads);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default))];

        await Task.WhenAll(reporting).WaitAsync(Soon);
        IndexRecovery found = await reconcile.WaitAsync(Soon);
        await stop.CancelAsync();
        await Task.WhenAll(readers).WaitAsync(Soon);

        // Every reported segment is a row with the figures of its last growth and all its keyframes; every file is a row.
        Assert.Equal(OnDisk, found.Added);
        Assert.True(index.IsComplete);
        Assert.Equal(0, index.PendingWrites);
        IReadOnlyList<IndexedSegment> rows = index.AllClosed();
        Assert.Equal((recorders.Length * Segments) + OnDisk, rows.Count);
        var byId = rows.ToDictionary(row => row.Id);
        for (int number = 0; number < recorders.Length; number++)
        {
            for (int segment = 0; segment < Segments; segment++)
            {
                SegmentId id = Id(recorders[number].Camera, recorders[number].Stream, segment);
                IndexedSegment row = byId[id];
                Assert.Equal((Fragments * Second, Size(number, segment, Fragments - 1)), (row.DurationTicks, row.SizeBytes));
                Assert.Equal(Fragments, index.Keyframes(id)!.Count);
            }

            Assert.Equal(Segments / 50, index.Drops(recorders[number].Camera, T0, T0.AddHours(1)).Count(drop => drop.Stream == recorders[number].Stream));
        }

        IndexTotals end = index.Totals();
        Assert.Equal((long)rows.Count, end.Segments);
        Assert.Equal(rows.Sum(row => row.SizeBytes), end.ClosedBytes);
        Assert.Equal(0, end.OpenBytes);
        Assert.True(Volatile.Read(ref reads) > 0);
    }
}
