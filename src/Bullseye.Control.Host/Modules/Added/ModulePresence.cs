namespace Bullseye.Control.Host.Modules.Added;

/// <summary>One opening of a module's channel: the next one has another, also of the same module.</summary>
public readonly record struct ChannelId(long Value);

/// <summary>
/// Which modules have their channel open now, and when each was last heard over it since the server started. A module has one: the newest
/// replaces the one before. In memory. Threads: any.
/// </summary>
public sealed class ModulePresence(TimeProvider time)
{
    private readonly Dictionary<long, Place> _open = [];
    private readonly Dictionary<long, DateTimeOffset> _heard = [];
    private readonly Lock _gate = new();
    private long _last;

    /// <summary>Whether the module's channel is open.</summary>
    public bool IsConnected(long number)
    {
        lock (_gate)
        {
            return _open.ContainsKey(number);
        }
    }

    /// <summary>When the module was last heard over its channel, to half a minute; null when it opened none since the server started.</summary>
    public DateTimeOffset? LastSeen(long number)
    {
        lock (_gate)
        {
            return _heard.TryGetValue(number, out DateTimeOffset at) ? at : null;
        }
    }

    /// <summary>Notes that the module's channel is open until the answer is disposed, and replaces the one it has.</summary>
    /// <param name="replaced">Cancelled when a newer channel of the module takes its place. The end of this one is nothing to the newer.</param>
    public IDisposable Enter(long number, out ChannelId channel, out CancellationToken replaced)
    {
        Place? before;
        Place place;
        lock (_gate)
        {
            channel = new ChannelId(++_last);
            place = new Place(this, number);
            before = _open.GetValueOrDefault(number);
            _open[number] = place;
            _heard[number] = time.GetUtcNow();
        }

        replaced = place.Replaced;
        before?.Replace();
        return place;
    }

    /// <summary>Notes that the module was heard just now.</summary>
    public void Heard(long number)
    {
        lock (_gate)
        {
            _heard[number] = time.GetUtcNow();
        }
    }

    private void Leave(long number, Place place)
    {
        lock (_gate)
        {
            if (_open.GetValueOrDefault(number) == place)
            {
                _open.Remove(number);
            }
        }
    }

    private sealed class Place(ModulePresence presence, long number) : IDisposable
    {
#pragma warning disable CA2213 // It has no timer and no handle to free, and a newer channel may cancel it just as this one ends.
        private readonly CancellationTokenSource _replaced = new();
#pragma warning restore CA2213

        public CancellationToken Replaced => _replaced.Token;

        /// <summary>Off the thread of the newer channel, which does not wait for the older one to close.</summary>
        public void Replace() => _ = _replaced.CancelAsync();

        public void Dispose() => presence.Leave(number, this);
    }
}
