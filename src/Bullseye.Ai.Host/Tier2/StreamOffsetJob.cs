using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Contracts.Ai;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>
/// The core's offset job (1f Task 8): reads one window of the camera's recorded sub stream, then the same window of its main stream
/// widened by <see cref="StreamOffset.MaxLag"/> either way (<see cref="Reads"/>; one after the other: the media core allows one read per camera), decodes
/// both small, and measures the lag between their change (<see cref="StreamOffset"/>). No models and no module slot. The job's
/// <c>read_grant</c> goes with both reads, so a grant for the job covers it like any other.
/// </summary>
public static class StreamOffsetJob
{
    /// <summary>The module value of the core's own jobs, which no module id can be (Control's <c>ModuleTableRules.Core</c>; the AI host cannot reference Control).</summary>
    public const string Module = "_core";

    /// <summary>The job class of the offset measurement.</summary>
    public const string Klass = "offset";

    /// <summary>The reason of a done offset job that found nothing moving to align on.</summary>
    public const string NoChange = "no_change";

    /// <summary>The width both streams are decoded at: the grey plane's, which is all the measurement looks at.</summary>
    private const int DecodeWidth = 160;

    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Exactly what an offset job over [from, to) reads, in order: the sub stream over the window, then the main stream widened by
    /// <see cref="StreamOffset.MaxLag"/> either way. A grant for the job must cover both (Control's <c>StreamOffsets.Reads</c> is the same).
    /// </summary>
    public static IReadOnlyList<(RecordedRole Role, DateTimeOffset From, DateTimeOffset To)> Reads(DateTimeOffset from, DateTimeOffset to) =>
        [(RecordedRole.Sub, from, to), (RecordedRole.Main, from - StreamOffset.MaxLag, to + StreamOffset.MaxLag)];

    /// <summary>The job's state, reason and reading; throws what the reads and the decoder throw, for the executor to name.</summary>
    public static async Task<(string State, string Reason, StreamOffsetReading? Reading)> MeasureAsync(
        Tier2Job job, IRecordedReader reader, Func<string, IDecoder> decoders, string hwDecode, TimeProvider time, CancellationToken cancellation, ComputingJobs? computing = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(decoders);
        ArgumentNullException.ThrowIfNull(time);
        DateTimeOffset from = DateTimeOffset.FromUnixTimeMilliseconds(job.FromUnixMs);
        DateTimeOffset to = DateTimeOffset.FromUnixTimeMilliseconds(job.ToUnixMs);
        string? grant = job.ReadGrant.Length > 0 ? job.ReadGrant : null;

        IReadOnlyList<(RecordedRole Role, DateTimeOffset From, DateTimeOffset To)> reads = Reads(from, to);
        Changes sub = await ChangesAsync(Window(job.CameraId, reads[0].From, reads[0].To, grant, reads[0].Role, time), reader, decoders, hwDecode, computing, cancellation).ConfigureAwait(false);
        if (sub.Refusal() is { } refused)
        {
            return (Tier2States.Refused, refused, null);
        }

        if (sub.Samples.Count == 0)
        {
            return (Tier2States.NoFootage, sub.Reason.Length > 0 ? sub.Reason : Tier2Reasons.Empty, null);
        }

        Changes main = await ChangesAsync(
            Window(job.CameraId, reads[1].From, reads[1].To, grant, reads[1].Role, time), reader, decoders, hwDecode, computing, cancellation)
            .ConfigureAwait(false);
        if (main.Refusal() is { } mainRefused)
        {
            return (Tier2States.Refused, mainRefused, null);
        }

        if (main.Samples.Count == 0)
        {
            return (Tier2States.NoFootage, main.Reason.Length > 0 ? main.Reason : Tier2Reasons.Empty, null);
        }

        OffsetMeasurement? measured = StreamOffset.Measure(sub.Samples, main.Samples);
        if (measured is null)
        {
            return (Tier2States.Done, NoChange, null);
        }

        return (Tier2States.Done, string.Empty, new StreamOffsetReading
        {
            OffsetMs = (int)Math.Round(measured.Offset.TotalMilliseconds),
            Score = measured.Score,
            Prominence = measured.Prominence,
            ResolutionMs = (int)Math.Ceiling(measured.Resolution.TotalMilliseconds),
            SubFrames = sub.Frames,
            MainFrames = main.Frames,
        });
    }

    private static RecordedWindow Window(string camera, DateTimeOffset from, DateTimeOffset to, string? grant, RecordedRole stream, TimeProvider time)
    {
        TimeSpan ahead = to - time.GetUtcNow();
        TimeSpan wait = ahead <= TimeSpan.Zero ? TimeSpan.Zero : ahead > MaxWait ? MaxWait : ahead;
        return new RecordedWindow(camera, from, to, wait, grant, stream);
    }

    private static async Task<Changes> ChangesAsync(
        RecordedWindow window, IRecordedReader reader, Func<string, IDecoder> decoders, string hwDecode, ComputingJobs? computing, CancellationToken cancellation)
    {
        var samples = new List<ChangeSample>();
        int frames = 0;
        string reason = string.Empty;
        IDecoder? decoder = null;
        byte[] previous = [], current = [];
        GreyPlane? previousPlane = null;
        DateTimeOffset previousAt = default;
        bool previousKeyframe = false;
        var keyframes = new HashSet<DateTimeOffset>();
        try
        {
            await foreach (RecordedPart part in reader.ReadAsync(window, cancellation).ConfigureAwait(false))
            {
                // Each part is worked through here, between the reads, which are waits.
                computing?.Enter();
                try
                {
                    if (part.Format is { } format)
                    {
                        decoder ??= decoders(hwDecode);
                        decoder.Open(format, DecodeWidth);
                        previousPlane = null;
                    }

                    foreach (EncodedUnit unit in part.Units)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (unit.Keyframe)
                        {
                            keyframes.Add(unit.At);
                        }

                        if (decoder?.Decode(unit) is not { } frame)
                        {
                            continue;
                        }

                        frames++;

                        // The frame is valid until the next decode: its grey plane is copied, two buffers taking turns.
                        int size = frame.Grey.Width * frame.Grey.Height;
                        if (current.Length < size)
                        {
                            current = new byte[size];
                        }

                        frame.Grey.Pixels.Span[..size].CopyTo(current);
                        var plane = new GreyPlane(frame.Grey.Width, frame.Grey.Height, current.AsMemory(0, size));
                        bool keyframe = keyframes.Remove(frame.At);
                        if (previousPlane is { } before && StreamOffset.Change(previousAt, before, frame.At, plane, previousKeyframe || keyframe) is { } change)
                        {
                            samples.Add(change);
                        }

                        previousPlane = plane;
                        previousAt = frame.At;
                        previousKeyframe = keyframe;
                        (previous, current) = (current, previous);
                    }
                }
                finally
                {
                    computing?.Exit();
                }

                if (part.End)
                {
                    reason = part.Reason;
                    break;
                }
            }
        }
        finally
        {
            decoder?.Dispose();
        }

        return new Changes(samples, frames, reason);
    }

    private sealed record Changes(List<ChangeSample> Samples, int Frames, string Reason)
    {
        /// <summary>A read the media core turned away, worth asking again (busy) or not allowed; none when anything was read.</summary>
        public string? Refusal() => Frames > 0 ? null : Reason switch
        {
            "busy" => Tier2Reasons.ReadBusy,
            "not_allowed" => Tier2Reasons.ReadNotAllowed,
            _ => null,
        };
    }
}
