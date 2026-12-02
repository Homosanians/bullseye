using System.Globalization;
using System.Text;
using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Domain.Cameras;

/// <summary>
/// A camera's id from its name (a naming decision). The id is a directory on the recordings volume,
/// shows in addresses and logs, and is fixed for life: lower-case ASCII letters, digits and
/// '-', starting with a letter or digit, at most 64 characters, and never a name Windows keeps
/// for a device (<c>nul</c>, <c>com1</c>, …), which becomes <c>nul-camera</c>. Everything else
/// in a name becomes a single '-'; a name with nothing usable in it becomes <c>camera</c>.
/// </summary>
/// <remarks>
/// "Größe/Ünïcode №5" gives <c>gr-e-n-code-5</c> because every non-ASCII letter is a separator.
/// That is crude for names in other scripts, where every camera becomes <c>camera</c>,
/// <c>camera-2</c> and so on, with the name kept for display. Transliteration is not attempted.
/// </remarks>
public static class CameraNaming
{
    private const int MaxLength = 64;
    private const string Fallback = "camera";

    /// <summary>What is added to a slug that Windows keeps for a device.</summary>
    private const string DeviceNameSuffix = "-camera";

    public static string Slug(string? name)
    {
        var slug = new StringBuilder();
        foreach (char letter in (name ?? string.Empty).Trim())
        {
            char lower = char.ToLowerInvariant(letter);
            if (lower is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                slug.Append(lower);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }

            if (slug.Length > MaxLength)
            {
                break;
            }
        }

        string cut = slug.ToString(0, Math.Min(slug.Length, MaxLength)).Trim('-');
        if (cut.Length == 0)
        {
            return Fallback;
        }

        // The only valid-looking slugs that are not ids are the device names: "nul" is refused, "nul-camera" is not.
        return CameraIds.IsCanonical(cut) ? cut : cut + DeviceNameSuffix;
    }

    /// <summary>
    /// The slug of the name, or the slug with the lowest number from 2 that makes it differ from
    /// every id taken. Give it every id that is taken, the retired ones included
    /// (<c>CameraStore.TakenIds()</c>): a retired id still files footage.
    /// </summary>
    public static string Unique(string? name, IReadOnlyCollection<string> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        var used = taken as ISet<string> ?? new HashSet<string>(taken, StringComparer.Ordinal);
        string slug = Slug(name);
        if (!used.Contains(slug))
        {
            return slug;
        }

        for (int number = 2; ; number++)
        {
            string suffix = "-" + number.ToString(CultureInfo.InvariantCulture);
            string candidate = slug[..Math.Min(slug.Length, MaxLength - suffix.Length)].TrimEnd('-') + suffix;
            if (!used.Contains(candidate) && CameraIds.IsCanonical(candidate))
            {
                return candidate;
            }
        }
    }
}
