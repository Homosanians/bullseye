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
    public static Uri Clean(Uri fromCamera, Uri deviceService)
    {
        ArgumentNullException.ThrowIfNull(fromCamera);
        ArgumentNullException.ThrowIfNull(deviceService);
        if (!fromCamera.IsAbsoluteUri || fromCamera.Scheme is not ("rtsp" or "rtsps") || string.IsNullOrEmpty(fromCamera.Host))
        {
            throw new OnvifException("The camera handed out a stream address that is not an RTSP address.");
        }

        if (SecretRedactor.HoldsPasswordParameter(fromCamera.AbsolutePath))
        {
            throw new OnvifException("The camera puts its login in the stream address. Enter the stream address by hand.")
            {
                Failure = OnvifFailure.StreamAddressHoldsLogin,
            };
        }

        var builder = new UriBuilder(fromCamera)
        {
            UserName = string.Empty,
            Password = string.Empty,
            Fragment = string.Empty,
            Query = WithoutPasswordParameters(fromCamera.Query),
        };
        if (!string.Equals(fromCamera.Host, deviceService.Host, StringComparison.OrdinalIgnoreCase))
        {
            builder.Host = deviceService.Host;
        }

        return builder.Uri;
    }

    private static string WithoutPasswordParameters(string query) =>
        string.Join('&', query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Where(pair => !SecretRedactor.HoldsPasswordParameter(pair)));
}
