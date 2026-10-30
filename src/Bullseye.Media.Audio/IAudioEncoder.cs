namespace Bullseye.Media.Audio;

/// <summary>
/// An encoder of 16-bit PCM to the codec a browser plays when it cannot play the camera's (Phase 1e, Task 8). One
/// stream's: not safe for use from more than one thread at a time.
/// </summary>
public interface IAudioEncoder : IDisposable
{
    /// <summary>The MSE codec string: <c>opus</c>.</summary>
    string Codec { get; }

    /// <summary>The rate the encoded frames are timed at, in hertz: 48,000 for Opus whatever it was encoded from.</summary>
    int SampleRate { get; }

    /// <summary>The channel count, the same as the PCM's.</summary>
    int Channels { get; }

    /// <summary>The length of one encoded frame at <see cref="SampleRate"/>.</summary>
    int FrameSamples { get; }

    /// <summary>
    /// What the sample entry is written from, as <c>AudioFormat.Configuration</c> holds it: for Opus the 19-byte OpusHead
    /// (RFC 7845), which the track writer turns into the dOps.
    /// </summary>
    ReadOnlyMemory<byte> SampleEntryConfiguration { get; }

    /// <summary>
    /// Takes PCM at the rate the encoder was made for, channels interleaved; returns zero or more encoded frames, each
    /// with its sample count at <see cref="SampleRate"/>. Samples short of a whole frame are kept for the next call.
    /// </summary>
    IReadOnlyList<EncodedAudio> Encode(ReadOnlySpan<short> pcm);

    /// <summary>The samples kept short of a whole frame, padded with silence to one frame; none when nothing is kept.</summary>
    IReadOnlyList<EncodedAudio> Flush();
}

/// <summary>One encoded frame, and its length at the encoder's <see cref="IAudioEncoder.SampleRate"/>.</summary>
public readonly record struct EncodedAudio(ReadOnlyMemory<byte> Data, int Samples);
