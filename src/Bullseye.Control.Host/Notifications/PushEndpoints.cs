namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// Which push services the box sends to. A subscription's address comes from a browser, so it could name anything on the
/// network; the box POSTs only to the known push services, over HTTPS. Anything else is refused when the device is added and
/// again when a push is sent.
/// </summary>
public static class PushEndpoints
{
    /// <summary>The environment variable that adds exact <c>host:port</c> entries to the list. For tests only; nothing in a real install sets it.</summary>
    public const string ExtraHostsVariable = "BULLSEYE_PUSH_EXTRA_HOSTS";

    /// <summary>Google (Chrome, Android), Mozilla (Firefox), Apple (Safari, iPhone) and Microsoft (Edge). Each starts with a dot, so <c>evilgoogleapis.com</c> does not match.</summary>
    public static IReadOnlyList<string> AllowedSuffixes { get; } = [".googleapis.com", ".mozilla.com", ".mozaws.net", ".push.apple.com", ".notify.windows.com"];

    /// <summary>True for an absolute https URI without a login whose host ends with an allowed suffix (case-insensitive), or is a <c>host:port</c> listed in BULLSEYE_PUSH_EXTRA_HOSTS (test only).</summary>
    public static bool IsAllowed(Uri endpoint, IReadOnlyCollection<string> extraHosts)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(extraHosts);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps || endpoint.UserInfo.Length > 0 || endpoint.Host.Length == 0)
        {
            return false;
        }

        if (extraHosts.Contains($"{endpoint.Host}:{endpoint.Port}", StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        return endpoint.Port == 443 && SuffixOf(endpoint) is not null;
    }

    /// <summary>The allowed suffix the endpoint's host ends with, or null. Safe to log: it names the service, never the device.</summary>
    public static string? SuffixOf(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri)
        {
            return null;
        }

        foreach (string suffix in AllowedSuffixes)
        {
            if (endpoint.Host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return suffix;
            }
        }

        return null;
    }

    /// <summary>What to write in a log in place of the address: the service's suffix, else <c>other</c>.</summary>
    public static string ForLog(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? parsed) ? SuffixOf(parsed) ?? "other" : "other";

    /// <summary>The <c>host:port</c> entries in <see cref="ExtraHostsVariable"/>, comma separated; an entry with no port means 443.</summary>
    public static IReadOnlyList<string> ExtraHostsFromEnvironment() =>
        [
            .. (Environment.GetEnvironmentVariable(ExtraHostsVariable) ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(entry => entry.Contains(':', StringComparison.Ordinal) ? entry : entry + ":443"),
        ];
}
