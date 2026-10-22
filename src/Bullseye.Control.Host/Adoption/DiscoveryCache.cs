using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Control.Host.Adoption;

/// <summary>
/// A camera that was found and is not adopted. The id is derived from the device service address,
/// so finding it again gives the same id. <paramref name="Name"/> and <paramref name="Model"/> are
/// the camera's own words, cleaned for display (<see cref="CameraText.Clean"/>).
/// </summary>
public sealed record FoundCamera(string Id, Uri DeviceService, string Name, string Model)
{
    /// <summary>True while the camera is known by its address only: it has not said who it is.</summary>
    public bool NamedByAddress => Name == DeviceService.Host;
}

/// <summary>
/// The cameras discovery or a probe found in the last half hour, by the id the API handed out.
/// <c>POST adoptions</c> names a camera by that id, never by an address of the client's choosing
/// beyond the one probe that put it here. Bounded: a network that answers discovery with a flood
/// of replies pushes out the oldest entries, never grows the box's memory.
/// </summary>
public sealed class DiscoveryCache(TimeProvider time)
{
    /// <summary>How long a found camera can be adopted by its id.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromMinutes(30);

    /// <summary>The most cameras remembered at once.</summary>
    public const int MaxEntries = 512;

    /// <summary>The fallback model of a camera that did not say what it is.</summary>
    public const string UnknownModel = "ONVIF camera";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (FoundCamera Camera, DateTimeOffset At)> _found = new(StringComparer.Ordinal);
    private readonly HashSet<string> _scanned = new(StringComparer.Ordinal);

    /// <summary>The cameras a scan found that are still kept, newest first, one per device service address (host and port).</summary>
    public IReadOnlyList<FoundCamera> FoundByScans()
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            return [.. _found
                .Where(pair => _scanned.Contains(pair.Key) && now - pair.Value.At <= Kept)
                .OrderByDescending(pair => pair.Value.At)
                .Select(pair => pair.Value.Camera)];
        }
    }

    /// <summary>Every camera still kept, found by discovery, a probe or a scan.</summary>
    public IReadOnlyList<FoundCamera> Cameras()
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            return [.. _found.Values.Where(found => now - found.At <= Kept).Select(found => found.Camera)];
        }
    }

    /// <param name="deviceService">An address <see cref="DeviceServices.IsUsable"/> accepts.</param>
    /// <param name="name">The camera's own name, or null.</param>
    /// <param name="model">What the camera says it is, or null.</param>
    /// <param name="byScan">True for a camera a scan found: it is listed with the discovered ones (<see cref="FoundByScans"/>).</param>
    public FoundCamera Remember(Uri deviceService, string? name, string? model, bool byScan = false)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        string id = "found-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(deviceService.AbsoluteUri)))[..16];
        string? cleanName = CameraText.Clean(name);
        string? cleanModel = CameraText.Clean(model);
        var camera = new FoundCamera(id, deviceService, cleanName ?? deviceService.Host, cleanModel ?? UnknownModel);
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            foreach (string old in _found.Where(pair => now - pair.Value.At > Kept).Select(pair => pair.Key).ToList())
            {
                _found.Remove(old);
                _scanned.Remove(old);
            }

            if (!_found.ContainsKey(id) && _found.Count >= MaxEntries)
            {
                string oldest = _found.MinBy(pair => pair.Value.At).Key;
                _found.Remove(oldest);
                _scanned.Remove(oldest);
            }

            _found[id] = (camera, now);
            if (byScan)
            {
                _scanned.Add(id);
            }
        }

        return camera;
    }

    public FoundCamera? Find(string? id)
    {
        lock (_gate)
        {
            return id is not null && _found.TryGetValue(id, out (FoundCamera Camera, DateTimeOffset At) found) && time.GetUtcNow() - found.At <= Kept ? found.Camera : null;
        }
    }
}

/// <summary>Text a camera wrote about itself, made fit to show and store: no control characters, one line, a bounded length.</summary>
public static class CameraText
{
    /// <summary>The longest name or model kept; also the longest name a camera added by hand may have.</summary>
    public const int MaxLength = 64;

    /// <summary>The text with control and format characters dropped, white space collapsed and trimmed, cut to <see cref="MaxLength"/>; null when nothing is left.</summary>
    public static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var clean = new StringBuilder();
        foreach (char letter in text)
        {
            if (char.IsWhiteSpace(letter))
            {
                if (clean.Length > 0 && clean[^1] != ' ')
                {
                    clean.Append(' ');
                }
            }
            else if (!char.IsControl(letter) && char.GetUnicodeCategory(letter) is not (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Surrogate or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.OtherNotAssigned))
            {
                clean.Append(letter);
            }

            if (clean.Length > MaxLength)
            {
                break;
            }
        }

        string result = clean.ToString().Trim();
        result = result.Length > MaxLength ? result[..MaxLength].TrimEnd() : result;
        return result.Length == 0 ? null : result;
    }
}

/// <summary>The device service addresses the wizard may send requests to.</summary>
public static class DeviceServices
{
    /// <summary>The path a camera's device service has when only its address is known.</summary>
    public const string DefaultPath = "/onvif/device_service";

    /// <summary>
    /// The device service address for what a person typed: a host, optionally with a port. Nothing
    /// else is accepted (no scheme, path, login, query or spaces), so the box is not made to send
    /// requests to addresses of a caller's design. Null when it is not such an address.
    /// </summary>
    public static Uri? FromTyped(string? typed)
    {
        string address = (typed ?? string.Empty).Trim();
        if (address.Length is 0 or > 253 || address.Any(letter => char.IsWhiteSpace(letter) || char.IsControl(letter) || letter is '/' or '@' or '?' or '#' or '\\' or '%'))
        {
            return null;
        }

        return Uri.TryCreate($"http://{address}{DefaultPath}", UriKind.Absolute, out Uri? service) && IsUsable(service) ? service : null;
    }

    /// <summary>True when what was typed names a port (<c>host:port</c> or <c>[v6]:port</c>), even port 80, which the address alone does not show.</summary>
    public static bool NamesPort(string? typed)
    {
        string address = (typed ?? string.Empty).Trim();
        if (address.StartsWith('['))
        {
            int end = address.IndexOf(']', StringComparison.Ordinal);
            return end >= 0 && address.AsSpan(end + 1).StartsWith(":");
        }

        return address.Contains(':', StringComparison.Ordinal);
    }

    /// <summary>
    /// An http or https address with a host and nothing secret: no login, no query, no fragment.
    /// Whether the host is on the local network is a separate question (<see cref="CameraNetwork"/>).
    /// </summary>
    public static bool IsUsable(Uri? service) =>
        service is { IsAbsoluteUri: true }
        && service.Scheme is "http" or "https"
        && service.Host.Length > 0
        && Uri.CheckHostName(service.Host) != UriHostNameType.Unknown
        && service.UserInfo.Length == 0
        && service.Query.Length == 0
        && service.Fragment.Length == 0;

    /// <summary>Two device service addresses name one camera when their host and port are the same; the path does not matter.</summary>
    public static bool SameCamera(Uri? one, Uri? other) =>
        one is not null && other is not null
        && string.Equals(one.Host, other.Host, StringComparison.OrdinalIgnoreCase)
        && one.Port == other.Port;
}
