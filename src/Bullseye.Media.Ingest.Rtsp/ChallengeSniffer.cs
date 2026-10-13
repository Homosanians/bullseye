using System.Text;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Collects every <c>WWW-Authenticate</c> header from the bytes a camera sends. The RTSP
/// library keeps one value per header name, so of a camera's "Digest" and "Basic" offers
/// it shows only the last; answering that one could send the password in the clear to a
/// camera that also took Digest. The sniffer reads the same bytes before the library
/// does (see <see cref="SniffingTransport"/>) and keeps every offer.
/// It looks only at the start of each line, so the video that shares the connection
/// costs one search for the next line end; a match inside video would need the header
/// name at a line start and could only add a challenge that then fails.
/// What it could not keep it does not hide: <see cref="Take(out bool)"/> says whether
/// the offer is complete, and an incomplete offer is never answered with Basic.
/// </summary>
public sealed class ChallengeSniffer
{
    private const int MaxChallenges = 16;
    private const int MaxChallengeLength = 4096;
    private static readonly byte[] Name = "WWW-AUTHENTICATE"u8.ToArray();

    private readonly Lock _gate = new();
    private readonly List<string> _challenges = [];
    private readonly byte[] _value = new byte[MaxChallengeLength];
    private Phase _phase = Phase.LineStart;
    private int _matched;
    private int _valueLength;
    private bool _valueTooLong;
    private bool _incomplete;

    private enum Phase
    {
        /// <summary>At the start of a line, before anything but blanks.</summary>
        LineStart,

        /// <summary>Inside the header name, which has matched so far.</summary>
        Name,

        /// <summary>After the whole name: blanks, then the colon.</summary>
        Colon,

        /// <summary>After the colon: the challenge, to the end of the line.</summary>
        Value,

        /// <summary>Some other line: nothing matters until it ends.</summary>
        OtherLine,
    }

    /// <summary>Looks at the next bytes received, in the order they arrived and in pieces of any size.</summary>
    public void Feed(ReadOnlySpan<byte> received)
    {
        lock (_gate)
        {
            while (!received.IsEmpty)
            {
                if (_phase == Phase.OtherLine)
                {
                    int lineEnd = received.IndexOf((byte)'\n');
                    if (lineEnd < 0)
                    {
                        return;
                    }

                    received = received[(lineEnd + 1)..];
                    _phase = Phase.LineStart;
                    _matched = 0;
                    continue;
                }

                byte value = received[0];
                received = received[1..];
                if (value == (byte)'\n')
                {
                    EndLine();
                }
                else
                {
                    Step(value);
                }
            }
        }
    }

    /// <summary>
    /// Returns the challenges seen since the last call, in the order received, and forgets
    /// them. <paramref name="complete"/> is false when a challenge was seen and could not be
    /// kept (too long, too many, or empty): the list is then not the camera's whole offer.
    /// </summary>
    public IReadOnlyList<string> Take(out bool complete)
    {
        lock (_gate)
        {
            string[] taken = [.. _challenges];
            complete = !_incomplete;
            _challenges.Clear();
            _incomplete = false;
            return taken;
        }
    }

    /// <summary>Returns the challenges seen since the last call, in the order received, and forgets them.</summary>
    public IReadOnlyList<string> Take() => Take(out _);

    private static bool IsBlank(byte value) => value is (byte)' ' or (byte)'\t';

    private void Step(byte value)
    {
        switch (_phase)
        {
            case Phase.LineStart when IsBlank(value):
                break;
            case Phase.LineStart:
            case Phase.Name:
                // Letters match in either case; the hyphen only as itself.
                bool matches = value == Name[_matched] || (Name[_matched] != (byte)'-' && (value & 0xDF) == Name[_matched]);
                _matched = matches ? _matched + 1 : 0;
                _phase = !matches ? Phase.OtherLine : _matched == Name.Length ? Phase.Colon : Phase.Name;
                break;
            case Phase.Colon when IsBlank(value):
                break;
            case Phase.Colon:
                // Whatever follows the whole name without a colon is some other header: the name
                // must be matched from its first letter again on the next line.
                _phase = value == (byte)':' ? Phase.Value : Phase.OtherLine;
                _matched = 0;
                break;
            case Phase.Value when _valueLength < MaxChallengeLength:
                _value[_valueLength++] = value;
                break;
            case Phase.Value:
                _valueTooLong = true;
                break;
            default:
                break;
        }
    }

    private void EndLine()
    {
        if (_phase == Phase.Value)
        {
            string challenge = Encoding.ASCII.GetString(_value, 0, _valueLength).Trim();
            if (_valueTooLong || challenge.Length == 0 || _challenges.Count >= MaxChallenges)
            {
                // A challenge was offered that is not in the list. It may have been the Digest one.
                _incomplete = true;
            }
            else
            {
                _challenges.Add(challenge);
            }
        }

        _phase = Phase.LineStart;
        _matched = 0;
        _valueLength = 0;
        _valueTooLong = false;
    }
}
