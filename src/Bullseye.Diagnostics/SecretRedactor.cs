namespace Bullseye.Diagnostics;

/// <summary>Removes credentials from text before it is logged or printed.</summary>
public static class SecretRedactor
{
    /// <summary>
    /// Returns the address without its user name and password. Text that is not an
    /// absolute address comes back unchanged.
    /// </summary>
    public static string RedactAddress(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            return string.Empty;
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || string.IsNullOrEmpty(uri.UserInfo))
        {
            return address;
        }

        return new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty }.Uri.ToString();
    }

    public static string RedactAddress(Uri? address) => address is null ? string.Empty : RedactAddress(address.OriginalString);
}
