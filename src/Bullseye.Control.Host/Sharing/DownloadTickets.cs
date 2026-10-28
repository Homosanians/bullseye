using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Bullseye.Control.Host.Sharing;

/// <summary>
/// Tickets for a shared case's download. A browser follows a download link with no header of ours, so the share's token cannot go
/// with it, and must not go in the address: the shared page asks for a ticket with the token, and the address carries the ticket. A
/// ticket is 32 random bytes, kept in memory only, good for <see cref="Lifetime"/> and for one use.
/// </summary>
public sealed class DownloadTickets(TimeProvider time)
{
    /// <summary>How long a ticket may be redeemed after it was issued.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, (byte[] LinkId, DateTimeOffset Until)> _open = new(StringComparer.Ordinal);

    /// <summary>The tickets waiting to be used or to run out: for a test.</summary>
    public int Count => _open.Count;

    public string Issue(byte[] linkId)
    {
        ArgumentNullException.ThrowIfNull(linkId);
        DateTimeOffset now = time.GetUtcNow();
        foreach (KeyValuePair<string, (byte[] LinkId, DateTimeOffset Until)> stale in _open)
        {
            if (stale.Value.Until <= now)
            {
                _open.TryRemove(stale);
            }
        }

        string ticket = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _open[ticket] = ([.. linkId], now + Lifetime);
        return ticket;
    }

    /// <summary>The link of a ticket that is known and not run out, which it uses up; null otherwise.</summary>
    public byte[]? Redeem(string? ticket)
    {
        if (string.IsNullOrEmpty(ticket) || !_open.TryRemove(ticket, out (byte[] LinkId, DateTimeOffset Until) found))
        {
            return null;
        }

        return time.GetUtcNow() < found.Until ? found.LinkId : null;
    }
}
