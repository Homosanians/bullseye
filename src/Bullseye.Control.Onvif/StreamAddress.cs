using Bullseye.Diagnostics;

namespace Bullseye.Control.Onvif;

/// <summary>
/// Makes the stream address a camera hands out safe to keep and usable from this box.
/// A camera may put its login into the address; a login belongs with the credential, never in
/// an address that is stored, logged and shown. A camera behind NAT, or a badly configured one,
/// names a host this box cannot reach; the host the device service answered on is the one that works.
/// </summary>
public static class StreamAddress
{
    /// <summary>
    /// The address without user info, without a fragment, without any query parameter named like a
    /// password, and on the host of <paramref name="deviceService"/>. The port, the path and the other
    /// query parameters are the camera's and stay.
    /// <para>
    /// Replacing the host breaks a device that serves its streams from another host (a recorder
    /// fronting several cameras) and a camera reached through a forwarded port. Such a camera is
    /// added by entering the stream address by hand.
    /// </para>
    /// </summary>
    /// <exception cref="OnvifException">
    /// The address is not an rtsp or rtsps address with a host, or it holds a password-like parameter
    /// outside the query, where it cannot be cut out. The message never quotes the address.
    /// </exception>
    /// <param name="fromCamera">The address; with <paramref name="placeholdersFromTake"/>, the output of <see cref="StreamLogin.Take"/> on the camera's address.</param>
    /// <param name="deviceService">The device service the camera answered on.</param>
    /// <param name="placeholdersFromTake">True when the login's places in the query were put there by <see cref="StreamLogin.Take"/>: they are kept. Otherwise a placeholder in the camera's own text is refused as a login.</param>
    public static Uri Clean(Uri fromCamera, Uri deviceService, bool placeholdersFromTake = false)
    {
        ArgumentNullException.ThrowIfNull(fromCamera);
        ArgumentNullException.ThrowIfNull(deviceService);
        if (!fromCamera.IsAbsoluteUri || fromCamera.Scheme is not ("rtsp" or "rtsps") || string.IsNullOrEmpty(fromCamera.Host))
        {
            throw new OnvifException("The camera handed out a stream address that is not an RTSP address.")
            {
                Check = fromCamera.IsAbsoluteUri
                    ? $"the stream address is not an rtsp:// or rtsps:// address (scheme {StreamAddressShape.Name(fromCamera.Scheme, 12)}, host {(string.IsNullOrEmpty(fromCamera.Host) ? "missing" : "present")})"
                    : "the stream address is not an absolute address",
            };
        }

        // A placeholder the camera wrote itself would make the box put the login where the camera
        // chose; only those Take put in the query are the box's own.
        bool strayPlaceholder = placeholdersFromTake
            ? StreamLogin.HasStrayPlaceholder(fromCamera.OriginalString)
            : StreamLogin.MentionsPlaceholder(fromCamera.OriginalString);
        string pathJudged = placeholdersFromTake ? StreamLogin.WithoutPlaceholders(fromCamera.AbsolutePath) : fromCamera.AbsolutePath;
        if (strayPlaceholder || SecretRedactor.HoldsPasswordParameter(pathJudged))
        {
            throw new OnvifException("The camera puts its login in the stream address. Enter the stream address by hand.")
            {
                Failure = OnvifFailure.StreamAddressHoldsLogin,
                Check = strayPlaceholder
                    ? "the stream address contains the text {username} or {password}, which this server keeps for its own placeholders"
                    : $"the path of the stream address has a password parameter `{StreamAddressShape.FirstSecretName(pathJudged) ?? "?"}` whose value cannot be taken out",
            };
        }

        var builder = new UriBuilder(fromCamera)
        {
            UserName = string.Empty,
            Password = string.Empty,
            Fragment = string.Empty,
            Query = WithoutPasswordParameters(fromCamera.Query, placeholdersFromTake),
        };
        if (!string.Equals(fromCamera.Host, deviceService.Host, StringComparison.OrdinalIgnoreCase))
        {
            builder.Host = deviceService.Host;
        }

        return builder.Uri;
    }

    private static string WithoutPasswordParameters(string query, bool keepPlaceholders) =>
        string.Join('&', query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Where(pair => (keepPlaceholders && IsPlaceholderPair(pair)) || !SecretRedactor.HoldsPasswordParameter(pair)));

    /// <summary>A login's place kept by <see cref="StreamLogin.Take"/>: the box fills it in when it dials, so it stays.</summary>
    private static bool IsPlaceholderPair(string pair) => StreamLogin.WithoutPlaceholders("?" + pair) == "?";
}
