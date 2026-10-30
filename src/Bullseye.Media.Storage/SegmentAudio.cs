using System.Buffers.Binary;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Media.Storage;

/// <summary>
/// One audio fragment of a segment: where its moof starts in the file, how many bytes it and its mdat take, and the span it
/// covers, in milliseconds from the segment's start.
/// </summary>
public readonly record struct AudioFragmentPlace(long Offset, int Size, int StartMs, int DurationMs);

/// <summary>What a segment listing says of a segment's audio (D3): its format, and when it was expired (D18), if it was.</summary>
public sealed record SegmentAudioSummary(AudioFormat Format, DateTimeOffset? ExpiredAt);

/// <summary>
/// The audio track a segment holds (D3): its format, each of its fragments, the spans filled with silence because the camera
/// sent nothing there (D9), and when the audio was expired (Task 6b), if it was. A segment without audio has none.
/// </summary>
public sealed record SegmentAudioInfo(
    AudioFormat Format,
    IReadOnlyList<AudioFragmentPlace> Fragments,
    IReadOnlyList<(int StartMs, int DurationMs)> Filled,
    DateTimeOffset? ExpiredAt)
{
    /// <summary>
    /// The audio of a segment read back from its file, for a row that recovery makes (<see cref="SegmentIndex.AddMissing"/>):
    /// the format from the init's second track and each track-2 fragment from a walk of the top-level boxes. Which spans were
    /// filled with silence is known only to the recorder, so a recovered row has none. Null for a file without an audio track.
    /// </summary>
    public static SegmentAudioInfo? Read(Stream file) => Read(file, recoveredAt: null);

    /// <summary>
    /// As <see cref="Read(Stream)"/>, for recovery (D18): each <c>free</c> box after the init is a fragment whose audio was
    /// expired in place, or was being expired when the process stopped. It is listed among the fragments (at its place,
    /// with no span), so the next expiry finishes zeroing it. A file whose audio fragments are all free boxes was
    /// expired: its audio is marked so, at <paramref name="recoveredAt"/>. A file with no free box reads as before.
    /// </summary>
    public static SegmentAudioInfo? Read(Stream file, DateTimeOffset? recoveredAt)
    {
        ArgumentNullException.ThrowIfNull(file);
        FragmentScan scan = FragmentReader.Read(file);
        if (!scan.Timescales.TryGetValue(MuxedInitSegment.AudioTrackId, out uint timescale) || timescale == 0)
        {
            return null;
        }

        file.Position = 0;
        AudioFormat format;
        try
        {
            (format, _) = AudioFragmentReader.Read(file, default);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        List<Fragment> audio = [.. scan.Fragments.Where(fragment => fragment.TrackId == MuxedInitSegment.AudioTrackId)];
        long videoStart = scan.Fragments.FirstOrDefault(fragment => fragment.TrackId != MuxedInitSegment.AudioTrackId)?.BaseDecodeTime ?? 0;
        uint videoScale = scan.Timescales.Where(pair => pair.Key != MuxedInitSegment.AudioTrackId).Select(pair => pair.Value).FirstOrDefault(90_000u);
        file.Position = 0;
        List<TopLevelBox> boxes = [.. TopLevelBoxes.Walk(file).Where(box => box.Type == TopLevelBoxes.Moof && box.TrackId == MuxedInitSegment.AudioTrackId)];
        var places = new List<AudioFragmentPlace>(Math.Min(boxes.Count, audio.Count));
        long originMs = videoStart * 1000 / videoScale;
        for (int i = 0; i < boxes.Count && i < audio.Count; i++)
        {
            long startMs = (audio[i].BaseDecodeTime * 1000 / timescale) - originMs;
            long durationMs = audio[i].Duration * 1000 / timescale;
            places.Add(new AudioFragmentPlace(boxes[i].Offset, (int)Math.Min(boxes[i].Size, int.MaxValue), Clamp(startMs), Clamp(durationMs)));
        }

        if (recoveredAt is not { } at)
        {
            return new SegmentAudioInfo(format, places, [], null);
        }

        // The recorder writes no free box of its own: past the init, each one is where an audio fragment was (D18).
        file.Position = 0;
        bool pastInit = false;
        int live = places.Count;
        foreach (TopLevelBox box in TopLevelBoxes.WalkWithFree(file).ToList())
        {
            pastInit |= box.Type == TopLevelBoxes.Moov;
            if (pastInit && (box.Type == TopLevelBoxes.Free || box.Type == TopLevelBoxes.Skip) && box.Size <= int.MaxValue)
            {
                places.Add(new AudioFragmentPlace(box.Offset, (int)box.Size, 0, 0));
            }
        }

        if (places.Count == live)
        {
            return new SegmentAudioInfo(format, places, [], null);
        }

        // A crash between the header sync and the body sync leaves the old audio inside a free box: such a segment is left
        // for the job, which zeros the body again. Only bodies that read as zeros (a punched hole does) count as expired.
        bool zeroed = live == 0 && places.All(place => BodyIsZero(file, place));
        places.Sort((one, other) => one.Offset.CompareTo(other.Offset));
        return new SegmentAudioInfo(format, places, [], zeroed ? at : null);
    }

    /// <summary>Whether the body of the free box at the place (all after its 8-byte header) reads as zeros, read in chunks.</summary>
    private static bool BodyIsZero(Stream file, AudioFragmentPlace place)
    {
        byte[] chunk = new byte[16 * 1024];
        file.Position = place.Offset + 8;
        long left = place.Size - 8L;
        while (left > 0)
        {
            int read = file.Read(chunk, 0, (int)Math.Min(chunk.Length, left));
            if (read <= 0)
            {
                return false;
            }

            if (chunk.AsSpan(0, read).IndexOfAnyExcept((byte)0) >= 0)
            {
                return false;
            }

            left -= read;
        }

        return true;
    }

    internal static int Clamp(long value) => (int)Math.Clamp(value, 0, int.MaxValue);

    /// <summary>Per fragment: int64 offset, int32 size, int32 start_ms, int32 duration_ms, big-endian.</summary>
    internal static byte[] PackFragments(IReadOnlyList<AudioFragmentPlace> places)
    {
        byte[] packed = new byte[places.Count * 20];
        for (int i = 0; i < places.Count; i++)
        {
            Span<byte> at = packed.AsSpan(i * 20, 20);
            BinaryPrimitives.WriteInt64BigEndian(at, places[i].Offset);
            BinaryPrimitives.WriteInt32BigEndian(at[8..], places[i].Size);
            BinaryPrimitives.WriteInt32BigEndian(at[12..], places[i].StartMs);
            BinaryPrimitives.WriteInt32BigEndian(at[16..], places[i].DurationMs);
        }

        return packed;
    }

    internal static AudioFragmentPlace[] UnpackFragments(byte[] packed)
    {
        var places = new AudioFragmentPlace[packed.Length / 20];
        for (int i = 0; i < places.Length; i++)
        {
            ReadOnlySpan<byte> at = packed.AsSpan(i * 20, 20);
            places[i] = new AudioFragmentPlace(
                BinaryPrimitives.ReadInt64BigEndian(at),
                BinaryPrimitives.ReadInt32BigEndian(at[8..]),
                BinaryPrimitives.ReadInt32BigEndian(at[12..]),
                BinaryPrimitives.ReadInt32BigEndian(at[16..]));
        }

        return places;
    }

    /// <summary>Per span: int32 start_ms, int32 duration_ms, big-endian.</summary>
    internal static byte[] PackFilled(IReadOnlyList<(int StartMs, int DurationMs)> filled)
    {
        byte[] packed = new byte[filled.Count * 8];
        for (int i = 0; i < filled.Count; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(packed.AsSpan(i * 8), filled[i].StartMs);
            BinaryPrimitives.WriteInt32BigEndian(packed.AsSpan((i * 8) + 4), filled[i].DurationMs);
        }

        return packed;
    }

    internal static (int StartMs, int DurationMs)[] UnpackFilled(byte[] packed)
    {
        var filled = new (int, int)[packed.Length / 8];
        for (int i = 0; i < filled.Length; i++)
        {
            filled[i] = (BinaryPrimitives.ReadInt32BigEndian(packed.AsSpan(i * 8)), BinaryPrimitives.ReadInt32BigEndian(packed.AsSpan((i * 8) + 4)));
        }

        return filled;
    }
}
