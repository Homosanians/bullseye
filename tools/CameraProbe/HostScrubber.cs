using System.Text;
using System.Text.RegularExpressions;
using Bullseye.Diagnostics;

namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// Takes hosts and addresses out of text that is about to be printed. Error messages and
/// log lines of libraries and cameras name the host they talked to, and nobody can list
/// every such message, so the tool does not try: every line it prints, its own included,
/// goes through here.
/// <list type="bullet">
/// <item>A login inside an address is removed and secret parameters are masked, by <see cref="SecretRedactor"/>.</item>
/// <item>A host that belongs to a camera of this run becomes that camera's name, <c>camera 3</c>.</item>
/// <item>The host and port of any other address, and any other IP address, become <c>(address)</c>.</item>
/// <item>A secret given to <see cref="AddSecret"/> becomes <c>***</c>.</item>
/// </list>
/// What it cannot see: a host name nobody registered that stands alone, outside an address.
/// </summary>
public sealed partial class HostScrubber
{
    public const string Unknown = "(address)";
    private const string Mask = "***";

    /// <summary>Shorter secrets are not searched for: masking every "1" would leave nothing readable.</summary>
    private const int ShortestSecret = 4;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _labels = new(StringComparer.OrdinalIgnoreCase);
    private volatile KnownHost[] _hosts = [];
    private volatile string[] _secrets = [];

    /// <summary>From now on <paramref name="host"/> is printed as <paramref name="label"/>. The first label of a host stays.</summary>
    public void AddHost(string host, string label)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(label);
        string bare = host.Trim().TrimStart('[').TrimEnd(']');
        if (bare.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            // An IPv6 host is written with brackets in an address and without them elsewhere.
            string[] spellings = bare.Contains(':', StringComparison.Ordinal) ? [$"[{bare}]", bare] : [bare];
            foreach (string spelling in spellings)
            {
                _labels.TryAdd(spelling, label);
            }

            // Longest first, so that one host is never replaced inside a longer one.
            _hosts =
            [
                .. _labels
                    .OrderByDescending(pair => pair.Key.Length)
                    .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => new KnownHost(Standalone(pair.Key), pair.Value)),
            ];
        }
    }

    /// <summary>From now on <paramref name="secret"/> is printed as <c>***</c>, as typed and as it is escaped in an address.</summary>
    public void AddSecret(string? secret)
    {
        if (secret is null || secret.Length < ShortestSecret)
        {
            return;
        }

        lock (_gate)
        {
            _secrets =
            [
                .. _secrets
                    .Concat([secret, Uri.EscapeDataString(secret)])
                    .Distinct(StringComparer.Ordinal)
                    .OrderByDescending(value => value.Length),
            ];
        }
    }

    public string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        try
        {
            string result = text;
            foreach (string secret in _secrets)
            {
                result = result.Replace(secret, Mask, StringComparison.Ordinal);
            }

            result = SecretRedactor.RedactAddress(result);
            result = AddressAuthority().Replace(result, match => match.Groups["scheme"].Value + LabelOf(match.Groups["authority"].Value));
            foreach (KnownHost host in _hosts)
            {
                result = host.Pattern.Replace(result, host.Label);
            }

            result = BracketedIPv6().Replace(result, Unknown);
            return IPv4().Replace(result, Unknown);
        }
        catch (RegexMatchTimeoutException)
        {
            // Better to show nothing than something that may hold a host.
            return Mask;
        }
    }

    private static Regex Standalone(string host)
    {
        // A host stands alone when no letter, digit, dot or hyphen continues it on either side;
        // a dot that ends a sentence does not continue it.
        string pattern = host.StartsWith('[')
            ? Regex.Escape(host)
            : $@"(?<![A-Za-z0-9.\-]){Regex.Escape(host)}(?![A-Za-z0-9\-]|\.[A-Za-z0-9])";
        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    /// <summary>The name for the host of an address's authority part: user, host and port together.</summary>
    private string LabelOf(string authority)
    {
        string host = authority[(authority.LastIndexOf('@') + 1)..];
        if (host.StartsWith('['))
        {
            int close = host.IndexOf(']', StringComparison.Ordinal);
            host = close < 0 ? host : host[..(close + 1)];
        }
        else
        {
            int port = host.IndexOf(':', StringComparison.Ordinal);
            host = port < 0 ? host : host[..port];
        }

        lock (_gate)
        {
            return _labels.TryGetValue(host, out string? label) ? label : Unknown;
        }
    }

    [GeneratedRegex(@"(?<scheme>[A-Za-z][A-Za-z0-9+.\-]*://)(?<authority>[^/\s?#""'<>\\]+)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex AddressAuthority();

    [GeneratedRegex(@"\[(?=[^\]]*:[^\]]*:)[0-9A-Za-z:.%]+\]", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex BracketedIPv6();

    [GeneratedRegex(@"(?<![\w.])(?:\d{1,3}\.){3}\d{1,3}(?!\w|\.\d)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex IPv4();

    private sealed record KnownHost(Regex Pattern, string Label);
}

/// <summary>
/// A writer that passes every line through a <see cref="HostScrubber"/> before the line
/// reaches the writer behind it. It collects text until a line ends, because a host can
/// arrive in pieces. The writer behind it belongs to the caller and is not closed.
/// </summary>
public sealed class ScrubbingWriter : TextWriter
{
    private readonly TextWriter _inner;
    private readonly HostScrubber _scrubber;
    private readonly Lock _gate = new();
    private readonly StringBuilder _line = new();

    public ScrubbingWriter(TextWriter inner, HostScrubber scrubber)
        : base(System.Globalization.CultureInfo.InvariantCulture)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(scrubber);
        _inner = inner;
        _scrubber = scrubber;
    }

    public override Encoding Encoding => _inner.Encoding;

    public override void Write(char value)
    {
        lock (_gate)
        {
            Take(value);
        }
    }

    public override void Write(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        lock (_gate)
        {
            foreach (char value in buffer.AsSpan(index, count))
            {
                Take(value);
            }
        }
    }

    public override void Write(string? value)
    {
        // One lock for the whole text: lines of two threads must not mix.
        lock (_gate)
        {
            foreach (char letter in value ?? string.Empty)
            {
                Take(letter);
            }
        }
    }

    public override void WriteLine(string? value)
    {
        lock (_gate)
        {
            Write(value);
            EndLine();
        }
    }

    public override void WriteLine()
    {
        lock (_gate)
        {
            EndLine();
        }
    }

    public override void Flush()
    {
        lock (_gate)
        {
            _inner.Flush();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_gate)
            {
                if (_line.Length > 0)
                {
                    EndLine();
                }

                _inner.Flush();
            }
        }

        base.Dispose(disposing);
    }

    private void Take(char value)
    {
        if (value == '\n')
        {
            EndLine();
        }
        else if (value != '\r')
        {
            _line.Append(value);
        }
    }

    private void EndLine()
    {
        string line = _line.ToString();
        _line.Clear();
        _inner.WriteLine(_scrubber.Scrub(line));
    }
}
