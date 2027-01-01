using System.Globalization;

namespace Bullseye.Control.Domain.Modules.Added;

/// <summary>
/// The source an added module's events carry: <c>module:</c> and the number of its record. No built-in source or module id has a colon, so
/// it can never be taken for one of them.
/// </summary>
public static class ModuleSource
{
    public const string Prefix = "module:";

    public static string Of(long number)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        return string.Create(CultureInfo.InvariantCulture, $"{Prefix}{number}");
    }

    public static bool Is(string source) => NumberOf(source) is not null;

    /// <summary>The module's number, or null for any other source. One number has one spelling: <c>module:01</c> is no module's.</summary>
    public static long? NumberOf(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.StartsWith(Prefix, StringComparison.Ordinal)
            && long.TryParse(source.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long number)
            && number > 0
            && string.Equals(source, Of(number), StringComparison.Ordinal)
                ? number
                : null;
    }
}
