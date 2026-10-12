using System.Text;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Collects every <c>WWW-Authenticate</c> header from the bytes a camera sends. The RTSP
/// library keeps one value per header name, so of a camera's "Digest" and "Basic" offers
/// it shows only the last; answering that one could send the password in the clear to a
/// camera that also took Digest. The sniffer reads the same bytes before the library
/// does (see <see cref="SniffingTransport"/>) and keeps every offer.
/// It looks only at the start of each line, so the video that shares the connection
/// costs one search for the next line end; a match inside video would need those 17
/// bytes at a line start and could only add a challenge that then fails.
/// </summary>
public sealed class ChallengeSniffer
{
    private const int MaxChallenges = 16;
    private const int MaxChallengeLength = 4096;
    private static readonly byte[] Header = "WWW-AUTHENTICATE:"u8.ToArray();

    private readonly Lock _gate = new();
    private readonly List<string> _challenges = [];
    private readonly byte[] _value = new byte[MaxChallengeLength];

    /// <summary>How much of the header name the current line has matched; -1 once the line is known to be something else.</summary>
    private int _matched;
    private int _valueLength;
    private bool _valueTooLong;

    /// <summary>Looks at the next bytes received, in the order they arrived and in pieces of any size.</summary>
    public void Feed(ReadOnlySpan<byte> received)
    {
        lock (_gate)
        {
            while (!received.IsEmpty)
            {
                if (_matched < 0)
                {
                    // Not a challenge line: nothing matters until the next line starts.
                    int lineEnd = received.IndexOf((byte)'\n');
                    if (lineEnd < 0)
                    {
                        return;
                    }

                    received = received[(lineEnd + 1)..];
                    _matched = 0;
                    continue;
                }

                byte value = received[0];
                received = received[1..];
                if (value == (byte)'\n')
                {
                    EndLine();
                }
                else if (_matched < Header.Length)
                {
                    _matched = (value & 0xDF) == Header[_matched] || value == Header[_matched] ? _matched + 1 : -1;
                }
                else if (_valueLength < MaxChallengeLength)
                {
                    _value[_valueLength++] = value;
                }
                else
                {
                    _valueTooLong = true;
                }
            }
        }
    }

    /// <summary>Returns the challenges seen since the last call, in the order received, and forgets them.</summary>
    public IReadOnlyList<string> Take()
    {
        lock (_gate)
        {
            string[] taken = [.. _challenges];
            _challenges.Clear();
            return taken;
        }
    }

    private void EndLine()
    {
        if (_matched == Header.Length && !_valueTooLong && _challenges.Count < MaxChallenges)
        {
            string challenge = Encoding.ASCII.GetString(_value, 0, _valueLength).Trim();
            if (challenge.Length > 0)
            {
                _challenges.Add(challenge);
            }
        }

        _matched = 0;
        _valueLength = 0;
        _valueTooLong = false;
    }
}
