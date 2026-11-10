using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Bullseye.Contracts.Media;

/// <summary>Why a moment of a keyframe answer has no keyframe (<see cref="KeyframeWire.None"/>).</summary>
public enum KeyframeMiss : byte
{
    /// <summary>No recording holds the moment, or its file is gone.</summary>
    NoRecording = 1,

    /// <summary>The segment holding the moment is still being written.</summary>
    NotYet = 2,

    /// <summary>The keyframe is larger than <see cref="KeyframeWire.MaxKeyframeBytes"/>.</summary>
    TooLarge = 3,

    /// <summary>The recording could not be read just now, or is not a fragment this reader knows.</summary>
    Unreadable = 4,
}

/// <summary>
/// The keyframe answer (trick play: the scrub preview and 32× to 128×), from the media core through the control plane to the
/// browser, which decodes it itself (WebCodecs). Its bytes are the recording's own: the keyframe that starts a fragment, its NAL
/// units with four-byte lengths, and the decoder configuration of its segment; nothing is decoded or encoded on the box.
/// <para>
/// The answer is <c>BKF1</c>, then records, each a type byte, a four-byte length and that many bytes of payload; every number
/// is big-endian and every time is Unix milliseconds:
/// <list type="bullet">
/// <item><see cref="Config"/>: the codec string's length (one byte), the codec string (ASCII, as WebCodecs takes it), the coded
/// width and height (two bytes each), then the avcC or hvcC record (WebCodecs' <c>description</c>). It applies to every
/// keyframe after it, until the next.</item>
/// <item><see cref="Keyframe"/>: the moment asked, the keyframe's time, the next keyframe's time (where this one stops being
/// the picture), then the sample.</item>
/// <item><see cref="Same"/>: the three times only, for a moment whose keyframe this answer has sent already.</item>
/// <item><see cref="None"/>: the moment asked and a <see cref="KeyframeMiss"/>.</item>
/// <item><see cref="End"/>: one byte, 1 when the answer stopped at <see cref="MaxAnswerBytes"/> before its last moment.</item>
/// </list>
/// The records of the moments come in the order they were asked.
/// </para>
/// </summary>
public static class KeyframeWire
{
    /// <summary>The answer's media type.</summary>
    public const string ContentType = "application/vnd.bullseye.keyframes";

    /// <summary>The four bytes an answer starts with.</summary>
    public static ReadOnlySpan<byte> Magic => "BKF1"u8;

    public const byte Config = 1;
    public const byte Keyframe = 2;
    public const byte Same = 3;
    public const byte None = 4;
    public const byte End = 5;

    /// <summary>The most moments one request may ask for.</summary>
    public const int MaxMoments = 16;

    /// <summary>The largest keyframe sent: far above a sub stream's, and above a 4K main stream's.</summary>
    public const int MaxKeyframeBytes = 2 * 1024 * 1024;

    /// <summary>An answer stops (<see cref="End"/> says it was cut) once it has sent this many bytes.</summary>
    public const int MaxAnswerBytes = 8 * 1024 * 1024;

    /// <summary>The bytes of a record's type and length.</summary>
    public const int HeaderBytes = 5;

    /// <summary>The moments of an <c>at</c> list: 1 to <see cref="MaxMoments"/> whole Unix milliseconds, comma-separated; null otherwise.</summary>
    public static long[]? Moments(string? at)
    {
        if (string.IsNullOrEmpty(at))
        {
            return null;
        }

        string[] parts = at.Split(',');
        if (parts.Length > MaxMoments)
        {
            return null;
        }

        long[] moments = new long[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out moments[i])
                || moments[i] > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            {
                return null;
            }
        }

        return moments;
    }

    /// <summary>A config record.</summary>
    public static byte[] ConfigRecord(string codec, int width, int height, ReadOnlySpan<byte> description)
    {
        ArgumentNullException.ThrowIfNull(codec);
        byte[] name = Encoding.ASCII.GetBytes(codec);
        if (name.Length > byte.MaxValue)
        {
            throw new ArgumentException("The codec string is longer than a record may hold.", nameof(codec));
        }

        byte[] record = new byte[HeaderBytes + 1 + name.Length + 4 + description.Length];
        Span<byte> payload = Head(record, Config);
        payload[0] = (byte)name.Length;
        name.CopyTo(payload[1..]);
        int at = 1 + name.Length;
        BinaryPrimitives.WriteUInt16BigEndian(payload[at..], (ushort)Math.Clamp(width, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(payload[(at + 2)..], (ushort)Math.Clamp(height, 0, ushort.MaxValue));
        description.CopyTo(payload[(at + 4)..]);
        return record;
    }

    /// <summary>The header and times of a keyframe record, whose <paramref name="sampleBytes"/> follow it.</summary>
    public static byte[] KeyframeHead(long askedMs, long keyframeMs, long nextMs, int sampleBytes)
    {
        byte[] head = new byte[HeaderBytes + 24];
        head[0] = Keyframe;
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(1), (uint)(24 + sampleBytes));
        Times(head.AsSpan(HeaderBytes), askedMs, keyframeMs, nextMs);
        return head;
    }

    /// <summary>A record for a moment whose keyframe was sent already in this answer.</summary>
    public static byte[] SameRecord(long askedMs, long keyframeMs, long nextMs)
    {
        byte[] record = new byte[HeaderBytes + 24];
        Times(Head(record, Same), askedMs, keyframeMs, nextMs);
        return record;
    }

    /// <summary>A record for a moment with no keyframe.</summary>
    public static byte[] NoneRecord(long askedMs, KeyframeMiss why)
    {
        byte[] record = new byte[HeaderBytes + 9];
        Span<byte> payload = Head(record, None);
        BinaryPrimitives.WriteInt64BigEndian(payload, askedMs);
        payload[8] = (byte)why;
        return record;
    }

    /// <summary>The last record.</summary>
    public static byte[] EndRecord(bool cut)
    {
        byte[] record = new byte[HeaderBytes + 1];
        Head(record, End)[0] = cut ? (byte)1 : (byte)0;
        return record;
    }

    private static Span<byte> Head(byte[] record, byte type)
    {
        record[0] = type;
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(1), (uint)(record.Length - HeaderBytes));
        return record.AsSpan(HeaderBytes);
    }

    private static void Times(Span<byte> payload, long askedMs, long keyframeMs, long nextMs)
    {
        BinaryPrimitives.WriteInt64BigEndian(payload, askedMs);
        BinaryPrimitives.WriteInt64BigEndian(payload[8..], keyframeMs);
        BinaryPrimitives.WriteInt64BigEndian(payload[16..], nextMs);
    }
}
