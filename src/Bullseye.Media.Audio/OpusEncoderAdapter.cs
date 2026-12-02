using System.Buffers.Binary;
using Concentus;
using Concentus.Enums;

namespace Bullseye.Media.Audio;

/// <summary>
/// Opus through Concentus 2.2.2, managed (the audio comparison's pick): 20 ms frames at 24 kbit/s, the application
/// <c>audio</c>, the default complexity. The PCM goes in at its own rate, one of those Opus takes (8, 12, 16, 24 or
/// 48 kHz), so G.711 and G.726 are encoded from 8 kHz as the audio comparison measured; the frames are timed at 48 kHz.
/// </summary>
public sealed class OpusEncoderAdapter : IAudioEncoder
{
    /// <summary>The bit rate the audio comparison measured, in bits a second.</summary>
    public const int DefaultBitrate = 24_000;

    /// <summary>The rate Opus is timed at, whatever it was encoded from.</summary>
    public const int OpusRate = 48_000;

    /// <summary>A frame lasts 20 ms: 50 a second.</summary>
    private const int FramesPerSecond = 50;

    /// <summary>The largest Opus packet (RFC 6716, section 3.2.1).</summary>
    private const int MaxPacket = 1275;

    /// <summary>The rates Opus encodes from directly.</summary>
    private static readonly int[] InputRates = [8_000, 12_000, 16_000, 24_000, 48_000];

    private readonly IOpusEncoder _encoder;
    private readonly short[] _pending;
    private readonly byte[] _packet = new byte[MaxPacket];
    private readonly int _frameIn;
    private int _filled;

    /// <param name="inputRate">The PCM's rate: 8, 12, 16, 24 or 48 kHz.</param>
    /// <param name="channels">1 or 2.</param>
    /// <param name="bitrate">Bits a second.</param>
    public OpusEncoderAdapter(int inputRate, int channels, int bitrate = DefaultBitrate)
    {
        if (!IsInputRate(inputRate))
        {
            throw new ArgumentOutOfRangeException(nameof(inputRate), inputRate, "Opus encodes from 8, 12, 16, 24 or 48 kHz.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 2);

        // The managed encoder, never a native libopus Concentus might find: the same code on every machine, and the measured figure.
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
        _encoder = OpusCodecFactory.CreateEncoder(inputRate, channels, OpusApplication.OPUS_APPLICATION_AUDIO);
        _encoder.Bitrate = bitrate;
        InputRate = inputRate;
        Channels = channels;
        _frameIn = inputRate / FramesPerSecond;
        _pending = new short[_frameIn * channels];
        int preSkip = (int)((long)_encoder.Lookahead * OpusRate / inputRate);
        SampleEntryConfiguration = OpusHead(channels, (ushort)preSkip, inputRate);
    }

    public string Codec => "opus";

    public int SampleRate => OpusRate;

    public int Channels { get; }

    /// <summary>The PCM's rate.</summary>
    public int InputRate { get; }

    public int FrameSamples => OpusRate / FramesPerSecond;

    public ReadOnlyMemory<byte> SampleEntryConfiguration { get; }

    /// <summary>Whether Opus encodes from <paramref name="rate"/> directly.</summary>
    public static bool IsInputRate(int rate) => Array.IndexOf(InputRates, rate) >= 0;

    public IReadOnlyList<EncodedAudio> Encode(ReadOnlySpan<short> pcm)
    {
        if (pcm.Length % Channels != 0)
        {
            throw new ArgumentException("The PCM must hold whole frames of every channel.", nameof(pcm));
        }

        List<EncodedAudio>? frames = null;
        while (!pcm.IsEmpty)
        {
            int take = Math.Min(_pending.Length - _filled, pcm.Length);
            pcm[..take].CopyTo(_pending.AsSpan(_filled));
            _filled += take;
            pcm = pcm[take..];
            if (_filled == _pending.Length)
            {
                (frames ??= []).Add(EncodeFrame());
            }
        }

        return frames ?? (IReadOnlyList<EncodedAudio>)[];
    }

    public IReadOnlyList<EncodedAudio> Flush()
    {
        if (_filled == 0)
        {
            return [];
        }

        _pending.AsSpan(_filled).Clear();
        _filled = _pending.Length;
        return [EncodeFrame()];
    }

    public void Dispose()
    {
        if (_encoder is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private EncodedAudio EncodeFrame()
    {
        int length = _encoder.Encode(_pending, _frameIn, _packet, _packet.Length);
        _filled = 0;
        return new EncodedAudio(_packet.AsSpan(0, length).ToArray(), FrameSamples);
    }

    /// <summary>An OpusHead (RFC 7845, section 5.1): version 1, the channels, the pre-skip at 48 kHz, the input rate, gain 0, mapping family 0.</summary>
    private static byte[] OpusHead(int channels, ushort preSkip, int inputRate)
    {
        var head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = (byte)channels;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), preSkip);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), (uint)inputRate);
        return head;
    }
}
