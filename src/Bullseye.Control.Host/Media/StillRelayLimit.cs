using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Control.Host.Media;

/// <summary>
/// How many stills one session may have in the making at once. A still costs a read in the media core and a short ffmpeg run on
/// the box, which only two can make at a time; a search page shows a grid of them, asks for a few and for the rest when those are
/// done, and a page that asks for a hundred is held to this.
/// <para>
/// Sessions are told apart by a hash of the session token, kept in memory only and forgotten
/// when the session's last still is done; the token itself is not kept.
/// </para>
/// </summary>
public sealed class StillRelayLimit
{
    /// <summary>The most stills one session has in the making at once.</summary>
    public const int PerSession = 3;

    private readonly Dictionary<string, int> _open = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>The sessions with a still in the making now: for a test that checks they are forgotten.</summary>
    public int Sessions
    {
        get
        {
            lock (_gate)
            {
                return _open.Count;
            }
        }
    }

    /// <summary>A place for one more still of this session, to be disposed when it is done; null when the session has <see cref="PerSession"/> already.</summary>
    public IDisposable? TryEnter(string sessionToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionToken);
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sessionToken)));
        lock (_gate)
        {
            int count = _open.GetValueOrDefault(key);
            if (count >= PerSession)
            {
                return null;
            }

            _open[key] = count + 1;
        }

        return new Place(this, key);
    }

    private void Leave(string key)
    {
        lock (_gate)
        {
            int count = _open.GetValueOrDefault(key) - 1;
            if (count <= 0)
            {
                _open.Remove(key);
            }
            else
            {
                _open[key] = count;
            }
        }
    }

    private sealed class Place(StillRelayLimit limit, string key) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                limit.Leave(key);
            }
        }
    }
}
