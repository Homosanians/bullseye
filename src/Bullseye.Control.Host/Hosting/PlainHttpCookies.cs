using System.Buffers.Text;
using System.Text;
using Bullseye.Security;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The cookies that let a browser in, read and written here alone. Over HTTPS, and behind a proxy, a cookie is as given.
/// <para>
/// Over plain HTTP beside HTTPS (<see cref="ControlOptions.PlainHttp"/>) it differs twice. Its name is its own, because a browser never lets
/// it replace a <c>Secure</c> cookie of the same name, so a sign-in would not hold. And its value is sealed under a key only the server has:
/// whoever reads it off the network can use it over plain HTTP, but cannot learn the token in it, so it opens nothing over HTTPS.
/// </para>
/// </summary>
public sealed class PlainHttpCookies(SecretBox box)
{
    public const string KeyFileName = "plain-http.key";

    public const string NameSuffix = "_http";

    /// <summary>Longer than any sealed token: what is longer is not one.</summary>
    private const int MaxLength = 512;

    /// <summary>The cookie's value as the server gave it, or null: none, empty, or one that does not open.</summary>
    public static string? Read(HttpContext context, string name)
    {
        ArgumentNullException.ThrowIfNull(context);
        bool plain = ListenSetup.IsPlain(context);
        if (!context.Request.Cookies.TryGetValue(plain ? name + NameSuffix : name, out string? value) || value.Length == 0)
        {
            return null;
        }

        return plain ? context.RequestServices.GetRequiredService<PlainHttpCookies>().Open(name, value) : value;
    }

    public static void Append(HttpContext context, string name, string value, CookieOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (ListenSetup.IsPlain(context))
        {
            value = context.RequestServices.GetRequiredService<PlainHttpCookies>().Seal(name, value);
            name += NameSuffix;
        }

        context.Response.Cookies.Append(name, value, options);
    }

    public static void Delete(HttpContext context, string name, CookieOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.Cookies.Delete(ListenSetup.IsPlain(context) ? name + NameSuffix : name, options);
    }

    private string Seal(string name, string value) =>
        Base64Url.EncodeToString(box.Seal(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes(name)));

    private string? Open(string name, string value)
    {
        if (value.Length > MaxLength)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(box.Open(Base64Url.DecodeFromChars(value), Encoding.UTF8.GetBytes(name)));
        }
        catch (Exception error) when (error is SecretBoxException or FormatException)
        {
            return null;
        }
    }
}
