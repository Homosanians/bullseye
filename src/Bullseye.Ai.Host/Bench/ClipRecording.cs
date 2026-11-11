using System.Runtime.CompilerServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Media.Mp4;

namespace Bullseye.Ai.Host.Bench;

/// <summary>
/// A clip file as the media core's recorded reads would give it (<see cref="IRecordedReader"/>), for the analysis bench: a fragmented MP4
/// with one H.264 or H.265 track, as the box records and as its clip download writes. It is read once, whole, into memory and never
/// written; its first sample is <see cref="Origin"/> and every unit's time counts from there, so any window the bench asks for is served
/// from the file's own timeline. Every window is answered whole: the clip is all written.
/// </summary>
public sealed class ClipRecording : IRecordedReader
{
    /// <summary>The time the clip's first sample is put at: a fixed instant, so a run never depends on the clock.</summary>
    public static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly List<EncodedUnit> _units;

    private ClipRecording(StreamFormat format, List<EncodedUnit> units)
    {
        Format = format;
        _units = units;
    }

    /// <summary>The track's codec, its picture's size and its parameter sets.</summary>
    public StreamFormat Format { get; }

    /// <summary>The access units, in decode order.</summary>
    public IReadOnlyList<EncodedUnit> Units => _units;

    /// <summary>The time of the clip's last unit.</summary>
    public DateTimeOffset End => _units[^1].At;

    /// <summary>Reads a fragmented MP4. Throws <see cref="InvalidDataException"/> naming why a file cannot be used.</summary>
    public static ClipRecording Read(string path) => Read(path, MaxBytes);

    /// <summary>The largest clip read: it is held whole in one array, and the bench's figures want a short clip anyway.</summary>
    public const long MaxBytes = 1L << 30;

    /// <summary><see cref="Read(string)"/> with its own size limit, for tests.</summary>
    internal static ClipRecording Read(string path, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(path);
        long length = new FileInfo(path).Length;
        if (length > maxBytes)
        {
            throw new InvalidDataException($"The clip is {length / 1048576} MiB; the bench reads clips of up to {maxBytes / 1048576} MiB: cut a shorter one (ffmpeg -t).");
        }

        byte[] bytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(bytes, writable: false);
        TopLevelBox[] boxes = [.. TopLevelBoxes.Walk(stream)];
        TopLevelBox? moov = boxes.FirstOrDefault(box => box.Type == TopLevelBoxes.Moov);
        if (moov is not { } init)
        {
            throw new InvalidDataException("The clip has no moov box: it is not an MP4.");
        }

        RecordedVideoTrack track = RecordedSamples.VideoTrack(bytes.AsSpan(0, checked((int)(init.Offset + init.Size))))
            ?? throw new InvalidDataException("The clip has no H.264 or H.265 track this reader knows.");
        stream.Position = 0;
        FragmentScan scan = FragmentReader.Read(stream);
        if (!scan.Timescales.TryGetValue(track.TrackId, out uint timescale) || timescale == 0)
        {
            throw new InvalidDataException("The clip's video track states no timescale.");
        }

        // The codec from the parameter sets themselves (an H.265 track's start with its VPS), so the AI host names no media type (the AI
        // boundary allows Media.Mp4 alone).
        StreamFormat format = ParameterSets.Format(IsHevc(track.ParameterSets) ? StreamFormat.H265 : StreamFormat.H264, track.ParameterSets);
        var units = new List<EncodedUnit>();
        long? first = null;
        foreach (TopLevelBox box in boxes.Where(box => box.Type == TopLevelBoxes.Moof && box.TrackId == track.TrackId))
        {
            RecordedFragment? fragment = RecordedSamples.Read(bytes.AsSpan(checked((int)box.Offset), checked((int)box.Size)), box.Offset, track);
            if (fragment is null)
            {
                continue;
            }

            foreach (RecordedSample sample in fragment.Samples)
            {
                first ??= sample.DecodeTime;
                DateTimeOffset time = Origin.AddTicks((sample.DecodeTime - first.Value) * TimeSpan.TicksPerSecond / timescale);
                units.Add(new EncodedUnit((ulong)units.Count, time, sample.Keyframe, false, sample.AnnexB));
            }
        }

        if (units.Count == 0)
        {
            throw new InvalidDataException("The clip has no fragments: remux it as a fragmented MP4 (ffmpeg -c copy -movflags frag_keyframe+empty_moov).");
        }

        if (!units[0].Keyframe)
        {
            throw new InvalidDataException("The clip does not start with a keyframe.");
        }

        return new ClipRecording(format, units);
    }

    /// <summary>Whether Annex-B parameter sets are H.265's: their first NAL unit is a VPS (type 32), where H.264's is an SPS (type 7).</summary>
    private static bool IsHevc(byte[] annexB)
    {
        int at = Array.IndexOf(annexB, (byte)1);
        return at >= 2 && at + 1 < annexB.Length && annexB[at - 1] == 0 && annexB[at - 2] == 0 && ((annexB[at + 1] >> 1) & 0x3F) == 32;
    }

    /// <summary>
    /// The window's units from the keyframe at or before its start, as the media core reads a window: the decoder needs the GOP's
    /// keyframe. One part, ending the read.
    /// </summary>
    public async IAsyncEnumerable<RecordedPart> ReadAsync(RecordedWindow window, [EnumeratorCancellation] CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(window);
        await Task.Yield();
        cancellation.ThrowIfCancellationRequested();
        int start = _units.FindLastIndex(unit => unit.Keyframe && unit.At <= window.From);
        start = Math.Max(0, start);
        var units = new List<EncodedUnit>();
        for (int i = start; i < _units.Count && _units[i].At < window.To; i++)
        {
            units.Add(_units[i]);
        }

        yield return units.Count == 0
            ? new RecordedPart(null, [], End: true, Reason: "gone", FragmentsSkipped: 0)
            : new RecordedPart(Format, units, End: true, Reason: string.Empty, FragmentsSkipped: 0);
    }
}
