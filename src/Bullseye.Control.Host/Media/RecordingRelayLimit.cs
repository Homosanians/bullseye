using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Control.Host.Media;

/// <summary>
/// How many segment files one session may have relayed at once. The relay reads the media core's
/// answer only as fast as the browser takes it, and the media core keeps a file and a buffer
/// open for every answer it gives; a page that opens files and never reads them would otherwise
/// hold as many as it likes. A player needs one or two at a time.
/// <para>
/// Sessions are told apart by a hash of the session token, kept in memory only and forgotten
/// when the session's last file is done; the token itself is not kept.
/// </para>
/// </summary>
public sealed class RecordingRelayLimit
{
    /// <summary>The most segment files one session has relayed at once.</summary>
    public const int PerSession = 8;

    private readonly Dictionary<string, int> _open = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>The sessions with a file being relayed now: for a test that checks they are forgotten.</summary>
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

    /// <summary>A place for one more file of this session, to be disposed when the file is done; null when the session has <see cref="PerSession"/> already.</summary>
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

    private sealed class Place(RecordingRelayLimit limit, string key) : IDisposable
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
