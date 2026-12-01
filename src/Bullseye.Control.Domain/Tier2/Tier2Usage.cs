namespace Bullseye.Control.Domain.Tier2;

/// <summary>One finished job's cost: whole-job wall time, decoding included (D6, owner on Task 1), less a second look's wait for its pace.</summary>
public readonly record struct Tier2Spend(DateTimeOffset At, string CameraId, string Module, TimeSpan Wall);

/// <summary>
/// What tier-2 work used over the rolling hour, by camera and module. Not a quota: the hourly cap and the overnight budget it once paid were removed
///, and background work is paced by the live load on the AI host instead. It orders the modules within one class (D6b: the one
/// that used least goes first, so none starves another) and is what the backlog shows per row. Pure: the caller says what time it is. May be used
/// from several threads at once.
/// </summary>
public sealed class Tier2Usage
{
    /// <summary>The rolling window it remembers.</summary>
    public static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private readonly List<Tier2Spend> _spends = [];
    private readonly Lock _gate = new();

    /// <summary>Adds a finished job's cost.</summary>
    public void Record(Tier2Spend spend)
    {
        lock (_gate)
        {
            _spends.Add(spend);
        }
    }

    /// <summary>Wall time one camera's work of one module spent in the hour before <paramref name="now"/>: what the backlog shows per row.</summary>
    public TimeSpan UsedInHour(DateTimeOffset now, string cameraId, string module) =>
        Sum(spend => spend.At > now - Hour
            && string.Equals(spend.CameraId, cameraId, StringComparison.Ordinal)
            && string.Equals(spend.Module, module, StringComparison.Ordinal));

    /// <summary>Wall time a module spent in the hour before <paramref name="now"/>: the scheduler's turn order within a class (D6b).</summary>
    public TimeSpan ModuleUsedInHour(DateTimeOffset now, string module) =>
        Sum(spend => spend.At > now - Hour && string.Equals(spend.Module, module, StringComparison.Ordinal));

    /// <summary>Forgets spends older than the hour.</summary>
    public void Prune(DateTimeOffset now)
    {
        lock (_gate)
        {
            _spends.RemoveAll(spend => spend.At <= now - Hour);
        }
    }

    private TimeSpan Sum(Func<Tier2Spend, bool> where)
    {
        TimeSpan total = TimeSpan.Zero;
        lock (_gate)
        {
            foreach (Tier2Spend spend in _spends)
            {
                if (where(spend))
                {
                    total += spend.Wall;
                }
            }
        }

        return total;
    }
}
