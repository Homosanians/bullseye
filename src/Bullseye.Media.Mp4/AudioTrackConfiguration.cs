using System.Buffers.Binary;
using System.Globalization;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>
/// One audio track as an init segment describes it: the sample entry, the timescale (the sample rate) and the
/// codec string. Codecs and their <see cref="AudioFormat.Configuration"/>:
/// <list type="bullet">
/// <item><c>AAC</c>: the AudioSpecificConfig, under an <c>mp4a</c> entry with an <c>esds</c>.</item>
/// <item><c>OPUS</c>: the 19-byte OpusHead (RFC 7845), or empty for the default head of the channel count; written
/// as <c>Opus</c> with a <c>dOps</c> whose InputSampleRate is always 48,000, since Chromium refuses another value.</item>
/// <item><c>FLAC</c>: the metadata blocks a <c>dfLa</c> holds, STREAMINFO first, each with its 4-byte block header.</item>
/// <item><c>PCMA</c>, <c>PCMU</c>: nothing; <c>alaw</c> and <c>ulaw</c>.</item>
/// <item><c>G726-16</c> to <c>G726-40</c>: nothing; QuickTime's <c>ms\0E</c> (WAVE tag 0x0045) with the sample size
/// set to the bits per code word, the one entry ffmpeg reads as G.726. The code words are stored in big-endian bit
/// order; see <see cref="AudioFragmentWriter"/>.</item>
/// </list>
/// </summary>
public sealed record AudioTrackConfiguration(AudioFormat Format)
{
    /// <summary>The sample entry type of G.726: QuickTime's "ms" and the WAVE format tag 0x0045.</summary>
    public const string G726SampleEntry = "ms\0E";

    /// <summary>The format, checked: a codec this writer knows, with a configuration it can write.</summary>
    public AudioFormat Format { get; } = Check(Format);

    /// <summary>
    /// <c>mp4a.40.N</c> (N the AAC audio object type), <c>opus</c>, <c>flac</c>, <c>alaw</c>, <c>ulaw</c>, or
    /// <see cref="G726SampleEntry"/> for G.726: the MSE codec string where there is one. No browser plays G.726,
    /// so its string, the sample entry's four characters with a NUL in them, is never handed to one; it is
    /// converted on delivery.
    /// </summary>
    public string CodecString { get; } = CodecStringOf(Format);

    /// <summary>The bits per G.726 code word (2 to 5), or 0 for any other codec.</summary>
    internal int G726Bits => G726BitsOf(Format.Codec);

    internal uint Timescale => (uint)Format.SampleRate;

    /// <summary>The codec name of the G.726 rate whose code words have <paramref name="bits"/> bits.</summary>
    internal static string G726Codec(int bits) => "G726-" + (bits * 8).ToString(CultureInfo.InvariantCulture);

    /// <summary>The audio sample entry, with its codec box.</summary>
    internal void WriteSampleEntry(BoxWriter w)
    {
        int bits = G726Bits;
        w.Begin(Format.Codec switch
        {
            "AAC" => "mp4a",
            "OPUS" => "Opus",
            "FLAC" => "fLaC", // The parked FLAC fallback of live audio; kept so a FLAC track can be written and read again.
            "PCMA" => "alaw",
            "PCMU" => "ulaw",
            _ => G726SampleEntry,
        });
        w.Zeros(6);
        w.U16(1); // data reference index
        w.Zeros(8);
        w.U16((ushort)Format.Channels);
        w.U16((ushort)(bits > 0 ? bits : 16)); // sample size: ffmpeg takes G.726's code word size from here
        w.U16(0);
        w.U16(0);
        w.U32((uint)Format.SampleRate << 16);
        switch (Format.Codec)
        {
            case "AAC":
                WriteEsds(w, Format.Configuration.Span);
                break;
            case "OPUS":
                WriteDOps(w, OpusHeadOf(Format));
                break;
            case "FLAC":
                w.BeginFull("dfLa", 0, 0);
                w.Bytes(Format.Configuration.Span);
                w.End();
                break;
            default:
                break;
        }

        w.End();
    }

    /// <summary>
    /// The AudioSpecificConfig of AAC-LC (object type 2) at a sample rate and channel count (1 to 7): two bytes for a rate
    /// of the standard table, five with the rate written out (frequency index 15) for any other.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A rate below 1 or above 2^24 - 1 Hz, or channels other than 1 to 7.</exception>
    public static byte[] AacLowComplexity(int sampleRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sampleRate, 0xFFFFFF);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 7);
        int index = Array.IndexOf(AacRates, sampleRate);
        if (index >= 0)
        {
            // 5 bits object type, 4 bits frequency index, 4 bits channel configuration, 3 bits of GASpecificConfig (0).
            int bits = (2 << 11) | (index << 7) | (channels << 3);
            return [(byte)(bits >> 8), (byte)bits];
        }

        // 5 + 4 + 24 + 4 + 3 = 40 bits.
        long wide = (2L << 35) | (0xFL << 31) | ((long)sampleRate << 7) | ((long)channels << 3);
        return [(byte)(wide >> 32), (byte)(wide >> 24), (byte)(wide >> 16), (byte)(wide >> 8), (byte)wide];
    }

    private static readonly int[] AacRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

    /// <summary>An OpusHead (RFC 7845 section 5.1) with the given fields, as Task 2's ingest builds it.</summary>
    internal static byte[] OpusHead(int channels, ushort preSkip, short gain)
    {
        var head = new byte[OpusHeadLength];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = (byte)channels;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), preSkip);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), OpusRate);
        BinaryPrimitives.WriteInt16LittleEndian(head.AsSpan(16), gain);
        head[18] = 0;
        return head;
    }

    private const int OpusHeadLength = 19;
    private const int OpusRate = 48_000;

    private static void WriteEsds(BoxWriter w, ReadOnlySpan<byte> audioSpecificConfig)
    {
        // Every descriptor length fits one byte: the AudioSpecificConfig is checked to be short.
        int decoderSpecific = 2 + audioSpecificConfig.Length;
        int decoderConfig = 2 + 13 + decoderSpecific;
        int elementaryStream = 3 + decoderConfig + 3;
        w.BeginFull("esds", 0, 0);
        w.U8(0x03); // ES_Descriptor
        w.U8((byte)elementaryStream);
        w.U16(0); // ES_ID
        w.U8(0); // no dependency, URL or OCR stream
        w.U8(0x04); // DecoderConfigDescriptor
        w.U8((byte)(decoderConfig - 2));
        w.U8(0x40); // object type: MPEG-4 audio
        w.U8(0x15); // stream type 5 (audio), upstream 0, reserved 1
        w.U8(0); // buffer size, 24 bits
        w.U16(0);
        w.U32(0); // max bitrate
        w.U32(0); // average bitrate
        w.U8(0x05); // DecoderSpecificInfo
        w.U8((byte)audioSpecificConfig.Length);
        w.Bytes(audioSpecificConfig);
        w.U8(0x06); // SLConfigDescriptor
        w.U8(1);
        w.U8(2); // predefined: MP4
        w.End();
    }

    /// <summary>The OpusSpecificBox from an OpusHead: big-endian, version 0, and an input rate of 48,000.</summary>
    private static void WriteDOps(BoxWriter w, ReadOnlySpan<byte> head)
    {
        w.Begin("dOps");
        w.U8(0); // version
        w.U8(head[9]); // output channel count
        w.U16(BinaryPrimitives.ReadUInt16LittleEndian(head[10..])); // pre-skip
        w.U32(OpusRate); // input sample rate: Chromium refuses any other value
        w.U16((ushort)BinaryPrimitives.ReadInt16LittleEndian(head[16..])); // output gain
        w.U8(0); // channel mapping family
        w.End();
    }

    private static ReadOnlySpan<byte> OpusHeadOf(AudioFormat format) =>
        format.Configuration.IsEmpty ? OpusHead(format.Channels, 0, 0) : format.Configuration.Span;

    private static AudioFormat Check(AudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (format.SampleRate is < 1 or > ushort.MaxValue)
        {
            throw new ArgumentException($"A sample rate of {format.SampleRate} Hz does not fit an audio sample entry.", nameof(format));
        }

        if (format.Channels is < 1 or > 8)
        {
            throw new ArgumentException($"{format.Channels} channels are not supported.", nameof(format));
        }

        ReadOnlySpan<byte> configuration = format.Configuration.Span;
        switch (format.Codec)
        {
            case "AAC" when configuration.Length is < 2 or > 64:
                throw new ArgumentException("AAC needs its AudioSpecificConfig (2 to 64 bytes).", nameof(format));
            case "OPUS" when format.SampleRate != OpusRate:
                throw new ArgumentException("Opus is timed at 48,000 Hz whatever it was encoded from.", nameof(format));
            case "OPUS" when format.Channels > 2:
                throw new ArgumentException("Opus with more than two channels needs a channel mapping table; not supported.", nameof(format));
            case "OPUS" when !configuration.IsEmpty
                && (configuration.Length != OpusHeadLength || !configuration.StartsWith("OpusHead"u8) || configuration[18] != 0 || configuration[9] != format.Channels):
                throw new ArgumentException("The Opus configuration must be a 19-byte OpusHead of mapping family 0 for the format's channel count.", nameof(format));
            case "FLAC" when configuration.Length < 38 || (configuration[0] & 0x7F) != 0:
                throw new ArgumentException("FLAC needs its metadata blocks, STREAMINFO first, with their block headers.", nameof(format));
            case "AAC" or "OPUS" or "FLAC" or "PCMA" or "PCMU":
                return format;
            default:
                break;
        }

        int bits = G726BitsOf(format.Codec);
        if (bits == 0)
        {
            throw new ArgumentException($"No sample entry is known for the audio codec '{format.Codec}'.", nameof(format));
        }

        return format.SampleRate == 8000 && format.Channels == 1
            ? format
            : throw new ArgumentException("G.726 is 8,000 Hz mono.", nameof(format));
    }

    internal static int G726BitsOf(string codec) => codec switch
    {
        "G726-16" => 2,
        "G726-24" => 3,
        "G726-32" => 4,
        "G726-40" => 5,
        _ => 0,
    };

    private static string CodecStringOf(AudioFormat format) => format.Codec switch
    {
        "AAC" => "mp4a.40." + AudioObjectType(format.Configuration.Span).ToString(CultureInfo.InvariantCulture),
        "OPUS" => "opus",
        "FLAC" => "flac",
        "PCMA" => "alaw",
        "PCMU" => "ulaw",
        _ => G726SampleEntry,
    };

    /// <summary>The first field of an AudioSpecificConfig: 5 bits, or 31 and 6 more bits for types from 32 on.</summary>
    private static int AudioObjectType(ReadOnlySpan<byte> config)
    {
        int type = config[0] >> 3;
        return type == 31 ? 32 + (((config[0] & 0x07) << 3) | (config[1] >> 5)) : type;
    }
}
