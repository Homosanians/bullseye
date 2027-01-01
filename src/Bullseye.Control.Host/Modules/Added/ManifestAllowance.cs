namespace Bullseye.Control.Host.Modules.Added;

/// <summary>
/// How often a module may change what it says of itself. Each change is written to the disk, takes the one place to write from everybody else
/// and wakes whoever shows the module, and its key alone is enough to send one: a program that says something else each time would keep the
/// server at that all day. In memory: a restart gives all of it back. Threads: any.
/// </summary>
internal sealed class ManifestAllowance(TimeProvider time)
{
    /// <summary>How many changes are taken one after another, as an author makes them who tries things out.</summary>
    public const int AtOnce = 10;

    /// <summary>After that, one is taken each time this has passed.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly long _start = time.GetTimestamp();

    /// <summary>When each module has all of it again, from the start on. One that has it all is not kept.</summary>
    private readonly Dictionary<long, TimeSpan> _full = [];

    /// <summary>Counts one change of the module.</summary>
    /// <returns>Null when it may be made; else how long the module is to wait, and nothing is counted.</returns>
    public TimeSpan? Take(long number)
    {
        lock (_gate)
        {
            TimeSpan now = time.GetElapsedTime(_start);
            foreach (long rested in _full.Where(each => each.Value <= now).Select(each => each.Key).ToList())
            {
                _full.Remove(rested);
            }

            TimeSpan full = _full.GetValueOrDefault(number, now) + Every;
            TimeSpan wait = full - now - (AtOnce * Every);
            if (wait > TimeSpan.Zero)
            {
                return wait;
            }

            _full[number] = full;
            return null;
        }
    }
}
