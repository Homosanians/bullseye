using Bullseye.Diagnostics;

namespace Bullseye.Control.Host.Api;

/// <summary>The stream links and login a form sent, read: the links without their logins, and the one login of the camera.</summary>
/// <param name="Main">The main stream's link; null when it was refused (the errors say why).</param>
/// <param name="Sub">The sub stream's link; null when none was given or it was refused.</param>
/// <param name="UserName">The login's user name: typed, or taken out of a link.</param>
/// <param name="Password">The login's password: typed, or taken out of a link.</param>
/// <param name="LoginFromLinks">True when a link held a login (before the host or in the query), taken out.</param>
public sealed record StreamLinksRead(Uri? Main, Uri? Sub, string UserName, string Password, bool LoginFromLinks)
{
    /// <summary>Prints none of its members: they hold a login and addresses.</summary>
    public override string ToString() => nameof(StreamLinksRead);
}

/// <summary>
/// The one reading of stream links typed by hand, for the wizard's "Camera without ONVIF" and for a
/// device's "Replace login". A login before the host or in the query of a link is
/// taken out (<see cref="StreamLogin.Take"/>) and used as if it had been typed into the login fields;
/// a link login that differs from the fields, or from the other link's, is refused; a link that keeps
/// a place for the login (placeholders) needs a login. No message repeats a link or a login.
/// </summary>
public static class StreamLinks
{
    /// <summary>The longest stream address taken by hand.</summary>
    public const int MaxAddressLength = 2048;

    public const string AddressRule = "Must be an rtsp:// address with a host.";

    /// <summary>Said for an rtsps:// address, by hand or from a camera, until RTSPS ingest exists.</summary>
    public const string RtspsRefusal = "RTSPS streams are not supported yet; use rtsp://.";

    public const string LoginRule = "This address holds a login where it cannot be taken out (after a #, in a path parameter that is no user or password name, or as a {username} or {password} outside the login's own place). Put the user name and password in the login fields, or in the link before the host (rtsp://user:password@host/...).";

    public const string OtherLoginRule = "This link holds another login than the login fields. Give the login once: in the link or in the fields.";

    public const string PlaceholderRule = "This link has a place for the login; give the user name and password in the login fields.";

    /// <summary>Reads both links and the login. <paramref name="sub"/> empty or null is no sub stream.</summary>
    public static StreamLinksRead Read(string? main, string? sub, string? userName, string? password, List<FieldError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        Uri? mainAddress = Address(main, "mainAddress", errors, out StreamLogin.Taken? mainLogin);
        StreamLogin.Taken? subLogin = null;
        Uri? subAddress = string.IsNullOrEmpty(sub) ? null : Address(sub, "subAddress", errors, out subLogin);

        string user = userName ?? string.Empty;
        string secret = password ?? string.Empty;
        foreach ((StreamLogin.Taken? taken, string field) in new[] { (mainLogin, "mainAddress"), (subLogin, "subAddress") })
        {
            if (taken is not { HasLogin: true })
            {
                continue;
            }

            string linkUser = taken.UserName ?? string.Empty;
            string linkPassword = taken.Password ?? string.Empty;
            if (user.Length == 0 && secret.Length == 0)
            {
                user = linkUser;
                secret = linkPassword;
            }
            else if (user != linkUser || secret != linkPassword)
            {
                errors.Add(new FieldError(field, OtherLoginRule));
            }
        }

        foreach ((Uri? address, string field) in new[] { (mainAddress, "mainAddress"), (subAddress, "subAddress") })
        {
            if (address is not null && StreamLogin.HasPlaceholders(address) && user.Length == 0)
            {
                errors.Add(new FieldError(field, PlaceholderRule));
            }
        }

        return new StreamLinksRead(mainAddress, subAddress, user, secret, mainLogin is not null || subLogin is not null);
    }

    /// <summary>
    /// An rtsp:// or rtsps:// address with a host. A login before the host or in the query is taken
    /// out and handed back in <paramref name="login"/>; a login anywhere else is refused.
    /// </summary>
    private static Uri? Address(string? typed, string field, List<FieldError> errors, out StreamLogin.Taken? login)
    {
        login = null;
        string text = (typed ?? string.Empty).Trim();
        if (text.Length is 0 or > MaxAddressLength || text.Any(letter => char.IsControl(letter) || char.IsWhiteSpace(letter)))
        {
            errors.Add(new FieldError(field, AddressRule));
            return null;
        }

        StreamLogin.Taken taken = StreamLogin.Take(text);
        switch (taken.Problem)
        {
            case StreamLogin.TakeProblem.Conflict:
                errors.Add(new FieldError(field, "This link names its login twice, differently (before the host and in the query, or twice in the query). Give it once."));
                return null;
            case StreamLogin.TakeProblem.RawAt:
                errors.Add(new FieldError(field, StreamLogin.EncodingHint));
                return null;
            case StreamLogin.TakeProblem.None:
            default:
                break;
        }

        login = taken.HasLogin ? taken : null;
        if (Uri.TryCreate(taken.Address, UriKind.Absolute, out Uri? address)
            && address.Scheme is "rtsp" or "rtsps"
            && address.Host.Length > 0
            && address.UserInfo.Length == 0
            && Uri.CheckHostName(address.Host) != UriHostNameType.Unknown)
        {
            if (address.Scheme == "rtsps")
            {
                errors.Add(new FieldError(field, RtspsRefusal));
                login = null;
                return null;
            }

            // The media core refuses an address that holds a login (CoreConfiguration), by this same rule.
            if (SecretRedactor.HoldsLogin(address))
            {
                errors.Add(new FieldError(field, LoginRule));
                login = null;
                return null;
            }

            return address;
        }

        // A password with a raw '?' cuts the host short: say how to write it.
        errors.Add(new FieldError(field, text.Contains('@', StringComparison.Ordinal) ? $"{AddressRule} {StreamLogin.EncodingHint}" : AddressRule));
        login = null;
        return null;
    }
}
