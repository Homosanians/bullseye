using System.Globalization;
using System.Reflection;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// Bullseye's version, <c>X.Y.Z[-prerelease][+commit]</c> (SemVer 2). A release build gets it from its git tag: CI passes the tag
/// without its <c>v</c> as the Dockerfile's <c>BULLSEYE_VERSION</c> and the commit as <c>BULLSEYE_COMMIT</c>, the build sets
/// <c>-p:Version</c> and <c>-p:SourceRevisionId</c>, and the SDK writes both into the informational version of every host. A build
/// given no version is <c>0.0.0-dev</c> (Directory.Build.props); main's images are <c>0.0.0-edge</c>, lan.sh's <c>0.0.0-lan</c>.
/// Comparison is SemVer precedence: the commit (build metadata) is ignored.
/// </summary>
public readonly record struct ProductVersion(int Major, int Minor, int Patch, string? Prerelease, string? Commit) : IComparable<ProductVersion>
{
    /// <summary>What a build with no version reports, and what <see cref="Current"/> falls back to when the attribute cannot be read.</summary>
    public static readonly ProductVersion Dev = new(0, 0, 0, "dev", null);

    /// <summary>The version this control host was built as, from its informational version.</summary>
    public static ProductVersion Current { get; } = Read();

    /// <summary>Reads <c>X.Y.Z[-pre][+build]</c>, with an optional leading <c>v</c> (a tag). Anything else, four parts included, is refused.</summary>
    public static bool TryParse(string? text, out ProductVersion version)
    {
        version = default;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        string rest = text[0] == 'v' ? text[1..] : text;
        string? commit = null;
        int plus = rest.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            commit = rest[(plus + 1)..];
            rest = rest[..plus];
            if (!Identifiers(commit, numericNoLeadingZero: false))
            {
                return false;
            }
        }

        string? prerelease = null;
        int dash = rest.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            prerelease = rest[(dash + 1)..];
            rest = rest[..dash];
            if (!Identifiers(prerelease, numericNoLeadingZero: true))
            {
                return false;
            }
        }

        string[] parts = rest.Split('.');
        if (parts.Length != 3 || !Number(parts[0], out int major) || !Number(parts[1], out int minor) || !Number(parts[2], out int patch))
        {
            return false;
        }

        version = new ProductVersion(major, minor, patch, prerelease, commit);
        return true;
    }

    public int CompareTo(ProductVersion other)
    {
        int order = Major.CompareTo(other.Major);
        if (order == 0)
        {
            order = Minor.CompareTo(other.Minor);
        }

        if (order == 0)
        {
            order = Patch.CompareTo(other.Patch);
        }

        return order != 0 ? order : ComparePrerelease(Prerelease, other.Prerelease);
    }

    public static bool operator <(ProductVersion left, ProductVersion right) => left.CompareTo(right) < 0;

    public static bool operator <=(ProductVersion left, ProductVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >(ProductVersion left, ProductVersion right) => left.CompareTo(right) > 0;

    public static bool operator >=(ProductVersion left, ProductVersion right) => left.CompareTo(right) >= 0;

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}")
        + (Prerelease is null ? string.Empty : "-" + Prerelease)
        + (Commit is null ? string.Empty : "+" + Commit);

    private static ProductVersion Read()
    {
        string? text = typeof(ProductVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return TryParse(text, out ProductVersion version) ? version : Dev;
    }

    // SemVer 2 §11: a release ranks above its prereleases; identifiers compare in turn, numbers as numbers and below text, and the
    // shorter list ranks lower when all before its end are equal.
    private static int ComparePrerelease(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return left is null ? (right is null ? 0 : 1) : -1;
        }

        string[] a = left.Split('.');
        string[] b = right.Split('.');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            bool aNumber = long.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out long aValue);
            bool bNumber = long.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out long bValue);
            int order = (aNumber, bNumber) switch
            {
                (true, true) => aValue.CompareTo(bValue),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a[i], b[i]),
            };
            if (order != 0)
            {
                return order;
            }
        }

        return a.Length.CompareTo(b.Length);
    }

    private static bool Number(string text, out int value)
    {
        value = 0;
        return text.Length > 0 && (text.Length == 1 || text[0] != '0')
            && text.All(char.IsAsciiDigit)
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    // Dot-separated, non-empty identifiers of [0-9A-Za-z-]; prerelease numbers have no leading zero.
    private static bool Identifiers(string text, bool numericNoLeadingZero)
    {
        foreach (string part in text.Split('.'))
        {
            if (part.Length == 0 || !part.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                return false;
            }

            if (numericNoLeadingZero && part.Length > 1 && part[0] == '0' && part.All(char.IsAsciiDigit))
            {
                return false;
            }
        }

        return true;
    }
}
