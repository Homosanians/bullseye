namespace Bullseye.Control.Host.Integration;

/// <summary>
/// How many event streams each program, a token or an added module, has open, at most <see cref="ProgramLimits.StreamsPerToken"/>: each one reads the journal at every
/// change, and a program that forgets to close its own would otherwise open as many as it likes. In memory; a token with none is forgotten.
/// Threads: any.
/// </summary>
public sealed class ProgramStreams(Func<ProgramLimits> limits)
{
    private readonly Dictionary<string, int> _open = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>The streams open now, of every token.</summary>
    public int Open
    {
        get
        {
            lock (_gate)
            {
                return _open.Values.Sum();
            }
        }
    }

    /// <summary>A place for one more stream of the token, to be disposed when it is closed; null when it has as many as it may.</summary>
    public IDisposable? TryEnter(string tokenId)
    {
        ArgumentException.ThrowIfNullOrEmpty(tokenId);
        lock (_gate)
        {
            int count = _open.GetValueOrDefault(tokenId);
            if (count >= limits().StreamsPerToken)
            {
                return null;
            }

            _open[tokenId] = count + 1;
        }

        return new Place(this, tokenId);
    }

    private void Leave(string tokenId)
    {
        lock (_gate)
        {
            if (--_open[tokenId] == 0)
            {
                _open.Remove(tokenId);
            }
        }
    }

    private sealed class Place(ProgramStreams streams, string tokenId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                streams.Leave(tokenId);
            }
        }
    }
}
