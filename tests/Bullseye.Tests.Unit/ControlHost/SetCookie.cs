namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>One <c>Set-Cookie</c> header taken apart: the name, the value and each attribute, so a test compares attributes, not text.</summary>
internal sealed record SetCookie(string Name, string Value, IReadOnlyDictionary<string, string> Attributes)
{
    public bool Has(string attribute) => Attributes.ContainsKey(attribute);

    public string? this[string attribute] => Attributes.TryGetValue(attribute, out string? value) ? value : null;

    /// <summary>True when the header tells the browser to drop the cookie: an expiry in the past or a Max-Age of 0.</summary>
    public bool Deletes =>
        this["max-age"] == "0"
        || (this["expires"] is { } expires && DateTimeOffset.Parse(expires, System.Globalization.CultureInfo.InvariantCulture) < new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero));

    public static IReadOnlyList<SetCookie> Of(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? headers) ? [.. headers.Select(Parse)] : [];
    }

    public static SetCookie? Named(HttpResponseMessage response, string name) => Of(response).SingleOrDefault(cookie => cookie.Name == name);

    public static SetCookie Parse(string header)
    {
        ArgumentNullException.ThrowIfNull(header);
        string[] parts = header.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        int equals = parts[0].IndexOf('=', StringComparison.Ordinal);
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in parts.Skip(1))
        {
            int at = part.IndexOf('=', StringComparison.Ordinal);
            attributes[at < 0 ? part : part[..at]] = at < 0 ? string.Empty : part[(at + 1)..];
        }

        return new SetCookie(parts[0][..equals], parts[0][(equals + 1)..], attributes);
    }
}
