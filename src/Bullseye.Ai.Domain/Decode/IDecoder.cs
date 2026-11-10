namespace Bullseye.Ai.Domain.Decode;

/// <summary>
/// D4: turns a camera's encoded units into frames at the analysis size. It has one implementation on FFmpeg's libraries
/// (software, or VA-API with the frames copied to the CPU) and a fake for tests. Run one decoder per camera, on that camera's
/// thread. It is not thread-safe.
/// </summary>
public interface IDecoder : IDisposable
{
    /// <summary>"software" or "vaapi"; "fake" for the test stand-in.</summary>
    string Path { get; }

    /// <summary>Units the decoder refused or could not turn into a frame, since it was made. The camera's loop counts them in the metrics.</summary>
    long Failures { get; }

    /// <summary>Why the last unit it could not decode failed (the library's own words), or null before any failure.</summary>
    string? LastError => null;

    /// <summary>Starts decoding <paramref name="format"/>. Frames come out <paramref name="analysisWidth"/> wide, keeping the stream's aspect. A second call reopens the decoder for the new format.</summary>
    /// <exception cref="NotSupportedException">The codec is not one the decoder knows.</exception>
    /// <exception cref="InvalidOperationException">The decoder could not be opened.</exception>
    void Open(StreamFormat format, int analysisWidth);

    /// <summary>
    /// Decodes one unit. Returns a frame when one is ready. Returns none for a unit before the first keyframe, and none after a unit
    /// marked <see cref="EncodedUnit.TimelineBroke"/> until the next keyframe, because its references are gone. A unit that does
    /// not decode also gives none. The frame is valid until the next call.
    /// </summary>
    DecodedFrame? Decode(in EncodedUnit unit);

    /// <summary>
    /// Decodes one unit only as a reference for the units after it: no frame is converted or returned. Tier 2 passes the units it
    /// will not run this way, so converting a full-resolution frame is paid only for the frames it runs. The default decodes as
    /// <see cref="Decode"/> does and drops the frame.
    /// </summary>
    void DecodeReference(in EncodedUnit unit) => Decode(unit);

    /// <summary>Forgets every reference picture. Use it after a cut, a seek or a format change; the next frame comes from a keyframe.</summary>
    void Flush();
}
