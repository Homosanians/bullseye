using System.Buffers.Text;
using System.Security.Cryptography;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Sharing;

/// <summary>A device a share link let in, by the SHA-256 of its viewer cookie in lower-case hex.</summary>
public sealed record ShareViewer(string Hash);

/// <summary>
/// The devices of a share link: a link opens on at most its number of devices. A device is a browser's viewer cookie, 16
/// random bytes kept by the browser; the box keeps only their SHA-256. One browser keeps one cookie across links and is let in per link.
/// </summary>
public sealed class ShareViewers(ShareLinkStore store)
{
    public const string CookieName = "bullseye_share_viewer";

    /// <summary>The path the cookie is sent to: the shared routes only.</summary>
    public const string CookiePath = "/api/v1/shared";

    /// <summary>The fewest and the most devices a link may open on.</summary>
    public const int MinViewers = 1;

    public const int MaxViewers = 6;

    private const int ViewerBytes = 16;

    /// <summary>How long a link may last: the owner's choices.</summary>
    public static IReadOnlyDictionary<string, TimeSpan> Durations { get; } = new Dictionary<string, TimeSpan>(StringComparer.Ordinal)
    {
        ["1h"] = TimeSpan.FromHours(1),
        ["1d"] = TimeSpan.FromDays(1),
        ["7d"] = TimeSpan.FromDays(7),
        ["30d"] = TimeSpan.FromDays(30),
    };

    /// <summary>The viewer for this link: the cookie's viewer if it is known for the link, else a new one if there is room, else null.</summary>
    public ShareViewer? Admit(HttpContext context, ShareLinkRecord link, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(link);
        byte[] viewer = Read(PlainHttpCookies.Read(context, CookieName)) ?? RandomNumberGenerator.GetBytes(ViewerBytes);
        byte[] hash = SHA256.HashData(viewer);
        ViewerAdmission admitted = store.Admit(Convert.FromHexString(link.Id), hash, link.MaxViewers, now);
        if (admitted == ViewerAdmission.Full)
        {
            return null;
        }

        if (admitted == ViewerAdmission.Added)
        {
            // The cookie lasts as long as the longest link it opens, so a new short link never cuts an older long one short.
            DateTimeOffset until = store.LatestExpiry(hash) is { } latest && latest > link.ExpiresUtc ? latest : link.ExpiresUtc;
            PlainHttpCookies.Append(context, CookieName, Base64Url.EncodeToString(viewer), new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = context.Request.IsHttps,
                Path = context.Request.PathBase.Add(CookiePath).Value,
                MaxAge = until - now,
                IsEssential = true,
            });
        }

        return new ShareViewer(Convert.ToHexStringLower(hash));
    }

    private static byte[]? Read(string? cookie)
    {
        if (string.IsNullOrEmpty(cookie) || cookie.Length > 32)
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[32];
        return Base64Url.DecodeFromChars(cookie, bytes, out _, out int written) == System.Buffers.OperationStatus.Done && written == ViewerBytes
            ? bytes[..ViewerBytes].ToArray()
            : null;
    }
}
