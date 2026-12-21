using System.Runtime.CompilerServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Feed;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Host.Tier2;

namespace Bullseye.Ai.Host.Replay;

/// <summary>
/// A recorded span read as a camera's live feed is, so that an analysis replay decodes through the same
/// <see cref="CameraDecoding"/> as live: each unit goes into the replay's own <see cref="PacketBuffer"/> before it is handed on,
/// as the feed client does, so a camera event's seek back finds its keyframe, and its bytes are released when the reader asks
/// for the next item. A span with no footage longer than <see cref="MotionDetector.MaxGap"/> (a reboot, footage removed) is said
/// as a gap, and the unit after it is marked as breaking the timeline, as live marks a loss: the decoder waits for a keyframe, and
/// the motion background and the tracks go by time, as they do live. The end of the footage is <see cref="FeedItem.Ended"/>;
/// a cancelled or failed read ends without it.
/// </summary>
internal sealed class RecordedFeed(
    IRecordedReader reader, RecordedWindow window, PacketBuffer buffer, ReplayTraceRecorder recorder, DateTimeOffset to, CancellationToken replay,
    PictureShape? picture = null) : IAnalysisFeed
{
    /// <summary>The reason the footage ended, on <see cref="FeedItem.Ended"/>: the replay ran out of footage.</summary>
    public const string Done = "replay_done";

    private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DateTimeOffset? _newestKeyframe;
    private DateTimeOffset? _secondNewestKeyframe;
    private int _units;

    public string CameraId => window.CameraId;

    /// <summary>The media core's reason on the last part (gone, start_gone, not_written, busy, not_allowed); empty when whole.</summary>
    public string Reason { get; private set; } = string.Empty;

    public int FragmentsSkipped { get; private set; }

    /// <summary>Units handed on so far.</summary>
    public int Units => Volatile.Read(ref _units);

    /// <summary>Formats handed on so far.</summary>
    public int Formats { get; private set; }

    /// <summary>What broke the read (the media core could not be reached); null when it ended in order or was cancelled.</summary>
    public Exception? Failure { get; private set; }

    /// <summary>
    /// The second-newest keyframe handed on: no seek back can reach before it, since a wake is applied at the first unit at or
    /// after its time and the seek starts at the newest keyframe at or before that. Null before two.
    /// </summary>
    public DateTimeOffset? Settled => _secondNewestKeyframe;

    /// <summary>Completes when the reader is done with the feed: it read the end, failed, or was stopped.</summary>
    public Task Completed => _completed.Task;

    public async IAsyncEnumerable<FeedItem> ReadAsync([EnumeratorCancellation] CancellationToken cancellation)
    {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, replay);
        IAsyncEnumerator<RecordedPart> parts = reader.ReadAsync(window, stop.Token).GetAsyncEnumerator(stop.Token);
        DateTimeOffset last = window.From;
        bool any = false;
        bool ended = false;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                bool more;
                try
                {
                    more = await parts.MoveNextAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    Failure = error;
                    break;
                }

                if (!more)
                {
                    ended = true;
                    break;
                }

                RecordedPart part = parts.Current;
                if (part.Format is { } format)
                {
                    Formats++;
                    // A recorded sub stream is decoded in the camera's picture shape, as live decodes it.
                    yield return new FeedItem.Format(picture is null ? format : format with { Picture = picture });
                }

                foreach (EncodedUnit read in part.Units)
                {
                    if (stop.IsCancellationRequested)
                    {
                        break;
                    }

                    EncodedUnit unit = read;
                    if (read.At - last > MotionDetector.MaxGap)
                    {
                        recorder.Gap(last, read.At);
                        unit = any ? read with { TimelineBroke = true } : read;
                    }

                    if (unit.Keyframe)
                    {
                        _secondNewestKeyframe = _newestKeyframe;
                        _newestKeyframe = unit.At;
                    }

                    PacketBuffer.Held held = buffer.Hold(unit, handOn: true);
                    Interlocked.Increment(ref _units);
                    yield return new FeedItem.Unit(held.Unit);

                    // The reader asked for the next item: it is done with this unit's bytes.
                    buffer.Release(held);
                    last = read.At > last ? read.At : last;
                    any = true;
                }

                if (part.End)
                {
                    Reason = part.Reason;
                    FragmentsSkipped = part.FragmentsSkipped;
                    ended = true;
                    break;
                }
            }

            if (ended && !stop.IsCancellationRequested)
            {
                if (to - last > MotionDetector.MaxGap)
                {
                    recorder.Gap(last, to);
                }

                yield return new FeedItem.Ended(Done);
            }
        }
        finally
        {
            await parts.DisposeAsync().ConfigureAwait(false);
            _completed.TrySetResult();
        }
    }
}
