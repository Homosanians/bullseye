using Bullseye.Media.Domain;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Media.Host;

/// <summary>
/// The exact set a deletion of one deleted camera's footage works on, worked out before anything is removed: the closed
/// segments of that camera that go, and those a kept range (a clip of an open case) keeps.
/// </summary>
/// <param name="Delete">The segments that go, file and row.</param>
/// <param name="Kept">The segments that share an instant with a kept range, and stay.</param>
public sealed record CameraFootagePlan(IReadOnlyList<IndexedSegment> Delete, IReadOnlyList<IndexedSegment> Kept)
{
    public long DeleteBytes => Delete.Sum(segment => segment.SizeBytes);

    public long KeptBytes => Kept.Sum(segment => segment.SizeBytes);
}

/// <summary>What a deletion of one deleted camera's footage did (or, as a dry run, would do), and what of the camera is left.</summary>
/// <param name="Segments">The segments deleted, file and row (a dry run: that would be).</param>
/// <param name="DeletedBytes">Their bytes, as the index counted them.</param>
/// <param name="KeptSegments">The segments a kept range keeps.</param>
/// <param name="KeptBytes">Their bytes.</param>
/// <param name="Failures">The segments that were to go and did not; a repeat tries them again.</param>
/// <param name="LeftSegments">The camera's closed segments still in the index afterwards.</param>
/// <param name="LeftBytes">Their bytes.</param>
public sealed record CameraFootageDeletion(int Segments, long DeletedBytes, int KeptSegments, long KeptBytes, int Failures, int LeftSegments, long LeftBytes)
{
    /// <summary>True when the caller stopped it midway (it went away, or its deadline passed): what went is counted, the rest is left for a repeat.</summary>
    public bool Stopped { get; init; }
}

public sealed partial class RetentionExecutor
{
    /// <summary>
    /// The exact set: of <paramref name="rows"/>, the closed segments of <paramref name="cameraId"/> (by ordinal equality,
    /// never a prefix), split into those that go and those a range of <paramref name="keep"/> of that camera keeps. A
    /// segment keeps when its [start, end) shares an instant with a kept range, as retention judges a lock. Rows of any
    /// other camera, and open ones, are in neither list.
    /// </summary>
    public static CameraFootagePlan PlanCameraFootage(string cameraId, IEnumerable<IndexedSegment> rows, IReadOnlyList<LockedRange> keep)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(keep);
        var marks = new MarkIndex(new RetentionMarks([], [.. keep.Where(range => string.Equals(range.CameraId, cameraId, StringComparison.Ordinal))]));
        var delete = new List<IndexedSegment>();
        var kept = new List<IndexedSegment>();
        foreach (IndexedSegment row in rows)
        {
            if (row.Open || !string.Equals(row.Id.CameraId, cameraId, StringComparison.Ordinal))
            {
                continue;
            }

            // A lock keeps it, and so does a hold of the whole camera (a range that ends before it starts, as retention reads one).
            (marks.Classify(row) is Mark.Locked or Mark.Held ? kept : delete).Add(row);
        }

        return new CameraFootagePlan(delete, kept);
    }

    /// <summary>
    /// Deletes the footage of a camera the configuration that runs does not have (a deleted camera): every closed segment
    /// of both its streams, file and row, except those a range of <paramref name="keep"/> (a clip of an open case) or a
    /// lock of the configuration keeps. The set is worked out first (<see cref="PlanCameraFootage"/>) from the index rows
    /// of exactly this id; then files go a batch at a time on the writing thread, each one's row after it, as a retention
    /// pass deletes. Runs between retention passes, never during one.
    /// <para>
    /// A file the store refuses keeps its row; a batch whose rows the index does not take stops the deletion, its files
    /// gone and its rows left, which the next call removes (deleting a file that is not there is no error). So a repeat
    /// finishes what one left, and deletes nothing more once it is done. One line is logged: the counts and the bytes,
    /// with no path and no camera.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The id is not a camera id, the configuration that runs has the camera, or a kept range is of another camera or
    /// ends before it starts. Nothing is deleted.
    /// </exception>
    /// <exception cref="MediaCoreNotReadyException">
    /// No configuration is known yet (none saved, none sent), or the index does not yet account for every file on the volume. Nothing is deleted.
    /// </exception>
    public async Task<CameraFootageDeletion> DeleteCameraFootageAsync(string cameraId, IReadOnlyList<LockedRange> keep, bool dryRun, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(keep);
        if (!SegmentPath.IsValidCameraId(cameraId))
        {
            throw new ArgumentException("The camera id is missing or is not a camera id.", nameof(cameraId));
        }

        foreach (LockedRange range in keep)
        {
            if (!string.Equals(range.CameraId, cameraId, StringComparison.Ordinal))
            {
                throw new ArgumentException("A kept range names another camera.", nameof(keep));
            }

            if (range.EndUtc < range.StartUtc)
            {
                throw new ArgumentException("A kept range must end after it starts.", nameof(keep));
            }
        }

        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            CoreConfiguration current = _configuration();
            if (current.Version < 1)
            {
                // With no configuration known, every camera would look deleted.
                throw new MediaCoreNotReadyException("No configuration is known yet.");
            }

            if (current.Cameras.Any(camera => string.Equals(camera.Id, cameraId, StringComparison.Ordinal)))
            {
                throw new ArgumentException("The camera is configured: only the footage of a deleted camera can be deleted.", nameof(cameraId));
            }

            if (!_index.IsComplete)
            {
                throw new MediaCoreNotReadyException("The recordings are still being indexed.");
            }

            List<LockedRange> kept = [.. keep, .. current.Locked.Where(range => string.Equals(range.CameraId, cameraId, StringComparison.Ordinal))];
            List<IndexedSegment> rows = ClosedOf(cameraId);
            CameraFootagePlan plan = PlanCameraFootage(cameraId, rows, kept);
            if (dryRun)
            {
                return new CameraFootageDeletion(plan.Delete.Count, plan.DeleteBytes, plan.Kept.Count, plan.KeptBytes, 0, rows.Count, rows.Sum(row => row.SizeBytes));
            }

            (int gone, long goneBytes, int failures, bool stopped) = await DeleteSetAsync(plan.Delete, cancellation).ConfigureAwait(false);
            int leftSegments;
            long leftBytes;
            try
            {
                List<IndexedSegment> left = ClosedOf(cameraId);
                (leftSegments, leftBytes) = (left.Count, left.Sum(row => row.SizeBytes));
            }
            catch (Exception error) when (error is SqliteException or ObjectDisposedException or SegmentIndexException)
            {
                // The index went away: what the plan says is left, the rows of the failed segments among it.
                (leftSegments, leftBytes) = (rows.Count - gone, rows.Sum(row => row.SizeBytes) - goneBytes);
            }

            if (stopped)
            {
                // Stopped midway: what went is said all the same, so a partial deletion never goes unrecorded.
                HostLog.CameraFootageDeletionStopped(_logger, gone, goneBytes, leftSegments);
            }
            else
            {
                HostLog.CameraFootageDeleted(_logger, gone, goneBytes, plan.Kept.Count, failures);
            }

            if (leftSegments == 0)
            {
                Forget(cameraId);
            }

            return new CameraFootageDeletion(gone, goneBytes, plan.Kept.Count, plan.KeptBytes, failures, leftSegments, leftBytes) { Stopped = stopped };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The closed segments of exactly this camera id, both streams, as the index has them.</summary>
    private List<IndexedSegment> ClosedOf(string cameraId) =>
        [.. _index.ClosedBefore(cameraId, StreamRole.Main, DateTimeOffset.MaxValue), .. _index.ClosedBefore(cameraId, StreamRole.Sub, DateTimeOffset.MaxValue)];

    /// <summary>
    /// Deletes the set, a batch at a time on the writing thread: a file, then, off that thread, the rows of the files that
    /// went. A file the store refuses, or one being written, stays with its row. Rows the index does not take stop it.
    /// A cancellation stops it between batches: the batch on the writing thread is waited for and its rows removed, so
    /// what went is counted and every file left keeps its row; Stopped says so.
    /// </summary>
    private async Task<(int Gone, long GoneBytes, int Failures, bool Stopped)> DeleteSetAsync(IReadOnlyList<IndexedSegment> set, CancellationToken cancellation)
    {
        int gone = 0;
        long goneBytes = 0;
        int failures = 0;
        foreach (IndexedSegment[] batch in set.Chunk(_options.DeleteBatch))
        {
            if (cancellation.IsCancellationRequested)
            {
                return (gone, goneBytes, failures, true);
            }

            var went = new List<IndexedSegment>(batch.Length);
            int refused = 0;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ISegmentStore store = _store;
            SegmentIndex index = _index;
            bool queued = _post(() =>
            {
                try
                {
                    foreach (IndexedSegment segment in batch)
                    {
                        if (store.IsWriting(segment.Id))
                        {
                            refused++;
                            continue;
                        }

                        index.Removing(segment.Id);
                        try
                        {
                            store.Delete(segment.Id);
                            went.Add(segment);
                        }
#pragma warning disable CA1031 // A store that refuses, or breaks its contract, costs a segment, not the writing thread.
                        catch (Exception)
#pragma warning restore CA1031
                        {
                            index.NotRemoving(segment.Id);
                            refused++;
                        }
                    }
                }
                finally
                {
                    done.TrySetResult();
                }
            });

            if (!queued)
            {
                // The writing thread takes no more: the process is ending. What is left stays, file and row.
                return (gone, goneBytes, set.Count - gone, false);
            }

            // Never cut short: the batch's files may be going, and their rows must follow them.
            await done.Task.ConfigureAwait(false);
            failures += refused;
            if (went.Count == 0)
            {
                continue;
            }

            try
            {
                _index.Removed([.. went.Select(segment => segment.Id)]);
            }
            catch (Exception error) when (error is SqliteException or ObjectDisposedException)
            {
                // The files are gone and their rows stay: the next call finds no file and removes the rows. Nothing more goes now.
                HostLog.RetentionRowsNotRemoved(_logger, error, went.Count);
                return (gone, goneBytes, set.Count - gone, false);
            }

            gone += went.Count;
            goneBytes += went.Sum(segment => segment.SizeBytes);
        }

        return (gone, goneBytes, failures, cancellation.IsCancellationRequested && gone + failures < set.Count);
    }

    /// <summary>Takes a camera that has no footage left out of the last report, so the storage figures stop naming it before the next pass.</summary>
    private void Forget(string cameraId)
    {
        if (Volatile.Read(ref _last) is not { } last)
        {
            return;
        }

        Volatile.Write(ref _last, last with
        {
            CamerasWithFootage = last.CamerasWithFootage is { } cameras ? [.. cameras.Where(camera => !string.Equals(camera, cameraId, StringComparison.Ordinal))] : null,
            Streams = [.. last.Streams.Where(stream => !string.Equals(stream.CameraId, cameraId, StringComparison.Ordinal))],
        });
    }
}
