using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// A stand-in <see cref="IDecoder"/> that keeps the contract's rules without decoding: frames from the first keyframe on, one per
/// unit, with the unit's time, at the analysis width and the stream's aspect. Each frame's pixels are the unit's sequence number.
/// It records every call, so a test can see a flush and a reopen.
/// </summary>
internal sealed class FakeDecoder : IDecoder
{
    private byte[] _bgr = [];
    private byte[] _grey = [];
    private int _width;
    private int _height;
    private int _greyHeight;
    private bool _open;
    private bool _waitingForKeyframe = true;

    public string Path => "fake";

    /// <summary>Empty units, which the fake refuses as a damaged unit is refused.</summary>
    public long Failures { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>What was called, in order: "open h264", "flush", "decode 12" and so on.</summary>
    public List<string> Calls { get; } = [];

    public int Frames { get; private set; }

    /// <summary>Called on every decode, on the decoding thread, before the frame is made; a test can block a camera here.</summary>
    public Action<EncodedUnit>? OnDecode { get; set; }

    public void Open(StreamFormat format, int analysisWidth)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (format.Codec is not (StreamFormat.H264 or StreamFormat.H265))
        {
            throw new NotSupportedException($"The codec {format.Codec} is not one the decoder knows.");
        }

        lock (Calls)
        {
            Calls.Add("open " + format.Codec);
        }

        _width = analysisWidth & ~1;
        _height = Math.Max(2, (int)Math.Round((double)_width * format.Height / format.Width) & ~1);
        _greyHeight = Math.Max(2, (int)Math.Round(160.0 * format.Height / format.Width) & ~1);
        _bgr = new byte[_width * _height * 3];
        _grey = new byte[160 * _greyHeight];
        _open = true;
        _waitingForKeyframe = true;
    }

    public DecodedFrame? Decode(in EncodedUnit unit) => Run(unit, "decode ");

    /// <summary>Recorded as "reference 12": the unit's state is kept as a decode keeps it, and no frame is made.</summary>
    public void DecodeReference(in EncodedUnit unit) => Run(unit, "reference ");

    private DecodedFrame? Run(in EncodedUnit unit, string call)
    {
        if (!_open)
        {
            throw new InvalidOperationException("The decoder is not open.");
        }

        lock (Calls)
        {
            Calls.Add(call + unit.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        OnDecode?.Invoke(unit);
        if (unit.TimelineBroke)
        {
            _waitingForKeyframe = true;
        }

        if (_waitingForKeyframe && !unit.Keyframe)
        {
            return null;
        }

        _waitingForKeyframe = false;
        if (unit.AnnexB.IsEmpty)
        {
            Failures++;
            LastError = "Invalid data found when processing input (unit " + unit.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
            _waitingForKeyframe = true;
            return null;
        }

        if (call != "decode ")
        {
            return null;
        }

        Frames++;
        _bgr.AsSpan().Fill((byte)unit.Sequence);
        _grey.AsSpan().Fill((byte)unit.Sequence);
        return new DecodedFrame(unit.At, _width, _height, _bgr, new GreyPlane(160, _greyHeight, _grey));
    }

    public void Flush()
    {
        lock (Calls)
        {
            Calls.Add("flush");
        }

        _waitingForKeyframe = true;
    }

    public int Disposals { get; private set; }

    public void Dispose()
    {
        _open = false;
        Disposals++;
    }
}
