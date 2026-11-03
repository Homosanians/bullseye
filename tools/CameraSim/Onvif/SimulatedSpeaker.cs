using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>What a simulated speaker has been sent: how many packets and samples, and the 1 kHz power of the last second of them.</summary>
public sealed record SpeakerReading(long Packets, long Samples, double Power1k);

/// <summary>
/// The speaker of a talk camera (Phase 1e, talk): it takes G.711 A-law or µ-law, or 16-bit linear PCM, decodes it, and keeps the Goertzel power at 1 kHz of the last
/// second it was sent (8000 samples), so that a test can tell a 1 kHz tone that arrived from silence or noise. Thread-safe.
/// </summary>
public sealed class SimulatedSpeaker
{
    /// <summary>The sample rate of G.711.</summary>
    public const int SampleRate = 8000;

    private readonly Lock _gate = new();
    private readonly short[] _window = new short[SampleRate];
    private int _filled;
    private int _next;
    private long _packets;
    private long _samples;

    /// <summary>Takes one packet of A-law code words.</summary>
    public void PlayALaw(ReadOnlySpan<byte> codes)
    {
        lock (_gate)
        {
            _packets++;
            foreach (byte code in codes)
            {
                Add(ALawToLinear(code));
            }
        }
    }

    /// <summary>Takes one packet of µ-law code words.</summary>
    public void PlayMuLaw(ReadOnlySpan<byte> codes)
    {
        lock (_gate)
        {
            _packets++;
            foreach (byte code in codes)
            {
                Add(MuLawToLinear(code));
            }
        }
    }

    /// <summary>Takes one packet of 16-bit linear PCM in network order (RFC 3551 L16); an odd last byte is dropped.</summary>
    public void PlayL16(ReadOnlySpan<byte> pcm)
    {
        lock (_gate)
        {
            _packets++;
            for (int i = 0; i + 1 < pcm.Length; i += 2)
            {
                Add((short)((pcm[i] << 8) | pcm[i + 1]));
            }
        }
    }

    /// <summary>ITU-T G.711 µ-law to a 16-bit linear sample.</summary>
    public static short MuLawToLinear(byte code)
    {
        int value = ~code & 0xFF;
        int magnitude = (((value & 0x0F) << 3) + 0x84) << ((value & 0x70) >> 4);
        return (short)((value & 0x80) != 0 ? 0x84 - magnitude : magnitude - 0x84);
    }

    private void Add(short sample)
    {
        _window[_next] = sample;
        _next = (_next + 1) % _window.Length;
        _filled = Math.Min(_filled + 1, _window.Length);
        _samples++;
    }

    /// <summary>What was sent so far.</summary>
    public SpeakerReading Read()
    {
        lock (_gate)
        {
            short[] ordered = new short[_filled];
            int start = (_next - _filled + _window.Length) % _window.Length;
            for (int i = 0; i < _filled; i++)
            {
                ordered[i] = _window[(start + i) % _window.Length];
            }

            return new SpeakerReading(_packets, _samples, Goertzel(ordered, SampleRate, 1000));
        }
    }

    /// <summary>Forgets what was sent.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _filled = 0;
            _next = 0;
            _packets = 0;
            _samples = 0;
        }
    }

    /// <summary>ITU-T G.711 A-law to a 16-bit linear sample.</summary>
    public static short ALawToLinear(byte code)
    {
        int value = code ^ 0x55;
        int exponent = (value & 0x70) >> 4;
        int mantissa = value & 0x0F;
        int magnitude = exponent == 0 ? (mantissa << 4) + 8 : ((mantissa << 4) + 0x108) << (exponent - 1);
        return (short)((value & 0x80) != 0 ? magnitude : -magnitude);
    }

    /// <summary>ITU-T G.711 A-law of a 16-bit linear sample (for tests that send a tone).</summary>
    public static byte LinearToALaw(short sample)
    {
        int sign = sample >= 0 ? 0x80 : 0x00;
        int magnitude = Math.Min(Math.Abs((int)sample), 32635) >> 3;
        int exponent = 7;
        for (int mask = 0x800; (magnitude & mask) == 0 && exponent > 0; mask >>= 1)
        {
            exponent--;
        }

        int mantissa = exponent == 0 ? (magnitude >> 1) & 0x0F : (magnitude >> exponent) & 0x0F;
        return (byte)((sign | (exponent << 4) | mantissa) ^ 0x55);
    }

    /// <summary>The mean-square power of <paramref name="frequency"/> in <paramref name="pcm"/>: a sine of amplitude A gives A²/2.</summary>
    public static double Goertzel(ReadOnlySpan<short> pcm, int sampleRate, double frequency)
    {
        if (pcm.IsEmpty)
        {
            return 0;
        }

        double coefficient = 2 * Math.Cos(2 * Math.PI * frequency / sampleRate);
        double previous = 0;
        double beforePrevious = 0;
        foreach (short sample in pcm)
        {
            double current = sample + (coefficient * previous) - beforePrevious;
            beforePrevious = previous;
            previous = current;
        }

        double squared = (previous * previous) + (beforePrevious * beforePrevious) - (coefficient * previous * beforePrevious);
        return 2 * Math.Max(0, squared) / ((double)pcm.Length * pcm.Length);
    }
}

/// <summary>
/// HTTP and RTSP digest login as a simulated camera checks it (RFC 2617 and RFC 2069: with <c>qop=auth</c> or without). Any nonce the
/// simulator handed out is taken; the login is the simulator's own fixture and protects nothing.
/// </summary>
public static class SimulatedDigest
{
    /// <summary>The realm the simulated cameras name.</summary>
    public const string Realm = "CameraSim";

    /// <summary>A challenge: <c>Digest realm=…, nonce=…</c>, with <c>qop="auth"</c> when <paramref name="qop"/>.</summary>
    public static string Challenge(bool qop) =>
        $"Digest realm=\"{Realm}\", nonce=\"{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}\"{(qop ? ", qop=\"auth\", algorithm=MD5" : string.Empty)}";

    /// <summary>True when <paramref name="authorization"/> is a digest answer for <paramref name="method"/> with this login.</summary>
    public static bool Check(string? authorization, string method, string userName, string password)
    {
        if (authorization is null || !authorization.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Dictionary<string, string> fields = Fields(authorization["Digest ".Length..]);
        if (!fields.TryGetValue("username", out string? user) || user != userName
            || !fields.TryGetValue("realm", out string? realm)
            || !fields.TryGetValue("nonce", out string? nonce)
            || !fields.TryGetValue("uri", out string? uri)
            || !fields.TryGetValue("response", out string? response))
        {
            return false;
        }

        string first = Md5($"{user}:{realm}:{password}");
        string second = Md5($"{method}:{uri}");
        string expected = fields.TryGetValue("qop", out string? qop) && fields.TryGetValue("nc", out string? count) && fields.TryGetValue("cnonce", out string? cnonce)
            ? Md5($"{first}:{nonce}:{count}:{cnonce}:{qop}:{second}")
            : Md5($"{first}:{nonce}:{second}");
        return string.Equals(expected, response, StringComparison.OrdinalIgnoreCase);
    }

    private static string Md5(string text) =>
#pragma warning disable CA5351 // Digest login is MD5 by its standard; this is a test camera's fixture login.
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
#pragma warning restore CA5351

    private static Dictionary<string, string> Fields(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (text[i] == ' ' || text[i] == ','))
            {
                i++;
            }

            int equals = text.IndexOf('=', i);
            if (equals < 0)
            {
                break;
            }

            string key = text[i..equals].Trim();
            i = equals + 1;
            string value;
            if (i < text.Length && text[i] == '"')
            {
                int close = text.IndexOf('"', i + 1);
                close = close < 0 ? text.Length : close;
                value = text[(i + 1)..close];
                i = close + 1;
            }
            else
            {
                int comma = text.IndexOf(',', i);
                comma = comma < 0 ? text.Length : comma;
                value = text[i..comma].Trim();
                i = comma;
            }

            fields[key] = value;
        }

        return fields;
    }

    /// <summary>Formats a number for a header.</summary>
    internal static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
