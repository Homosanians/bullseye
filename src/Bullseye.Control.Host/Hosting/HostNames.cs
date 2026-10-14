using System.Net;
using System.Net.Sockets;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The names a request may have reached the box by, as its <c>Host</c> header says (behind a
/// trusted proxy, as its forwarded host says). Every request is checked, before any session or
/// body work, by <see cref="ListenSetup"/>; one by another name gets 400
/// <see cref="Api.Problems.UnknownHost"/>.
/// <para>
/// Why it matters: DNS rebinding. A page on a public name the attacker controls can have that
/// name answer with the box's address. The browser then counts the box as that page's own
/// origin, so <c>Origin</c> and <c>Host</c> both say the attacker's name and the cross-site check
/// passes. Cookies are host-only, so a rebound page carries none, but it could still make the
/// first account on an unclaimed box (<c>POST setup</c>), guess passwords from the victim's
/// browser and address (<c>POST session</c>), and read whatever answers without a session. So a
/// request is taken only through a name that cannot be a public one an attacker controls: an IP
/// literal, <c>localhost</c>, a single-label name, a name under <c>.local</c> or <c>.home.arpa</c>,
/// or a name the operator listed in <see cref="Variable"/>.
/// </para>
/// </summary>
public static class HostNames
{
    /// <summary>The variable that lists the box's DNS names.</summary>
    public const string Variable = "BULLSEYE_HOSTNAMES";

    private const int MaxNameLength = 253;
    private const int MaxLabelLength = 63;

    /// <summary>
    /// True when a request with this <c>Host</c> is taken. The port is not looked at; an empty or
    /// malformed host is refused.
    /// </summary>
    public static bool IsAllowed(HostString host, IReadOnlyCollection<string> listed)
    {
        ArgumentNullException.ThrowIfNull(listed);
        if (!host.HasValue)
        {
            return false;
        }

        string name = host.Host;
        if (name.StartsWith('[') && name.EndsWith(']'))
        {
            return IPAddress.TryParse(name[1..^1], out IPAddress? v6) && v6.AddressFamily == AddressFamily.InterNetworkV6;
        }

        if (IsDottedQuad(name))
        {
            return true;
        }

        // One trailing dot is the same name, written as fully qualified.
        if (name.EndsWith('.'))
        {
            name = name[..^1];
        }

        if (!IsName(name))
        {
            return false;
        }

        string lower = name.ToLowerInvariant();
        return lower == "localhost"
            || !lower.Contains('.', StringComparison.Ordinal)
            || lower.EndsWith(".local", StringComparison.Ordinal)
            || lower.EndsWith(".home.arpa", StringComparison.Ordinal)
            || listed.Contains(lower, StringComparer.Ordinal);
    }

    /// <summary>
    /// Reads the comma-separated list of <see cref="Variable"/>; false when an entry is empty or not
    /// a DNS name. One trailing dot is dropped, as <see cref="IsAllowed"/> drops it from a <c>Host</c>.
    /// </summary>
    public static bool TryParseList(string text, out IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(text);
        var found = new List<string>();
        foreach (string written in text.Split(',', StringSplitOptions.TrimEntries))
        {
            string entry = written.EndsWith('.') ? written[..^1] : written;
            if (!IsName(entry) || IsDottedQuad(entry))
            {
                names = [];
                return false;
            }

            found.Add(entry.ToLowerInvariant());
        }

        names = [.. found.Distinct(StringComparer.Ordinal)];
        return true;
    }

    /// <summary>A DNS name: labels of ASCII letters, digits and hyphens, none empty, none starting or ending with a hyphen.</summary>
    internal static bool IsName(string text)
    {
        if (text.Length is 0 or > MaxNameLength)
        {
            return false;
        }

        foreach (string label in text.Split('.'))
        {
            if (label.Length is 0 or > MaxLabelLength || label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            foreach (char character in label)
            {
                if (!(char.IsAsciiLetterOrDigit(character) || character == '-'))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Four decimal numbers of 0 to 255 with dots between: the one way an IPv4 address is written here (not <c>127.1</c> or <c>0x7f.0.0.1</c>).</summary>
    internal static bool IsDottedQuad(string text)
    {
        string[] parts = text.Split('.');
        return parts.Length == 4
            && parts.All(part => part.Length is > 0 and <= 3 && part.All(char.IsAsciiDigit) && int.Parse(part, System.Globalization.CultureInfo.InvariantCulture) <= 255);
    }
}
