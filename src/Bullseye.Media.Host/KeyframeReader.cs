using System.Buffers.Binary;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using KeyframeWire = Bullseye.Contracts.Media.KeyframeWire;

namespace Bullseye.Media.Host;

/// <summary>What reading the keyframe of a place came to.</summary>
public abstract record KeyframeRead
{
    /// <summary>The keyframe: its sample (NAL units with four-byte lengths), and where the next keyframe starts.</summary>
    public sealed record Found(byte[] Sample, DateTimeOffset KeyframeUtc, DateTimeOffset NextUtc) : KeyframeRead;

    /// <summary>The keyframe is larger than <see cref="KeyframeWire.MaxKeyframeBytes"/>.</summary>
    public sealed record TooLarge : KeyframeRead;

    /// <summary>The bytes are not a fragment this reader knows.</summary>
    public sealed record Unreadable : KeyframeRead;
}

/// <summary>
/// Reads the keyframe that starts a fragment of a segment's file, and the decoder configuration of its init segment, copying
/// only what is needed: the init segment, the <c>moof</c> box, and the keyframe's own bytes in the <c>mdat</c> (not the rest of
/// the fragment). Nothing is decoded. The file is read through the store's stream, as a still's slice is, on the same limit.
/// </summary>
public static class KeyframeReader
{
    /// <summary>The most bytes of an init segment read.</summary>
    public const int MaxInitBytes = 256 * 1024;

    /// <summary>The most bytes of one <c>moof</c> box read.</summary>
    public const int MaxMoofBytes = 1024 * 1024;

    private const uint Moof = 0x6D6F6F66;

    /// <summary>The timescale the recorder writes its files with.</summary>
    private const long Timescale = MediaTime.ClockRate;

    /// <summary>
    /// The decoder configuration of a segment's init segment (the bytes before its first fragment): the codec string, the size
    /// and the avcC or hvcC record WebCodecs takes, with the track's number and its NAL length size. Null when it holds no video
    /// track this reader knows.
    /// </summary>
    public static async Task<SegmentVideo?> VideoAsync(Stream file, StillPlace place, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(place);
        if (place.InitLength <= 0 || place.InitLength > MaxInitBytes)
        {
            return null;
        }

        byte[] init = new byte[place.InitLength];
        file.Position = 0;
        if (await file.ReadAtLeastAsync(init, init.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false) < init.Length
            || RecordedSamples.VideoTrack(init) is not { } track)
        {
            return null;
        }

        try
        {
            return new SegmentVideo(track, CodecConfiguration.FromAnnexB(track.Codec, track.ParameterSets));
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The keyframe that starts the place's fragment, of the video of <paramref name="video"/>.</summary>
    public static async Task<KeyframeRead> ReadAsync(Stream file, StillPlace place, SegmentVideo video, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(video);
        if (place.FragmentEnd <= place.FragmentStart || place.FragmentEnd > file.Length)
        {
            return new KeyframeRead.Unreadable();
        }

        byte[] header = new byte[8];
        file.Position = place.FragmentStart;
        if (await file.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false) < header.Length
            || BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4)) != Moof)
        {
            return new KeyframeRead.Unreadable();
        }

        long moofSize = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (moofSize < 8 || moofSize > MaxMoofBytes || place.FragmentStart + moofSize > place.FragmentEnd)
        {
            return new KeyframeRead.Unreadable();
        }

        byte[] moof = new byte[moofSize];
        header.CopyTo(moof, 0);
        if (await file.ReadAtLeastAsync(moof.AsMemory(8), moof.Length - 8, throwOnEndOfStream: false, cancellation).ConfigureAwait(false) < moof.Length - 8
            || RecordedSamples.FirstSample(moof, place.FragmentStart, video.Track.TrackId) is not { Keyframe: true } first)
        {
            return new KeyframeRead.Unreadable();
        }

        if (first.Size > KeyframeWire.MaxKeyframeBytes)
        {
            return new KeyframeRead.TooLarge();
        }

        if (place.FragmentStart + first.Offset + first.Size > place.FragmentEnd)
        {
            return new KeyframeRead.Unreadable();
        }

        byte[] sample = new byte[first.Size];
        file.Position = place.FragmentStart + first.Offset;
        if (await file.ReadAtLeastAsync(sample, sample.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false) < sample.Length)
        {
            return new KeyframeRead.Unreadable();
        }

        long durationTicks = first.FragmentDuration <= 0 ? 0 : (long)((Int128)first.FragmentDuration * TimeSpan.TicksPerSecond / Timescale);
        DateTimeOffset next = place.KeyframeUtc.AddTicks(Math.Clamp(durationTicks, 0, TimeSpan.TicksPerDay));
        return new KeyframeRead.Found(RecordedSamples.ToLengthPrefixed(sample, video.Track.NalLengthSize), place.KeyframeUtc, next);
    }
}

/// <summary>The video track of a segment and the decoder configuration made of its parameter sets.</summary>
public sealed record SegmentVideo(RecordedVideoTrack Track, CodecConfiguration Configuration);
