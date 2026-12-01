using System.Globalization;

namespace Bullseye.Control.Domain.Tier2;

/// <summary>The budget's settings (1f D6): the box's hourly cap, each camera's, the night's window in the box's zone and its extra seconds.</summary>
/// <param name="BoxHourly"><c>analysis.tier2_hourly_seconds</c> on the global level: the box's total per rolling hour.</param>
/// <param name="CameraHourly">The value a camera resolves to; a camera without its own resolves to the box's.</param>
/// <param name="NightFrom"><c>analysis.overnight_from</c>, box-local.</param>
/// <param name="NightTo"><c>analysis.overnight_to</c>, box-local; at or before the start means the next morning. Equal to the start: no night.</param>
/// <param name="NightBudget"><c>analysis.overnight_seconds</c>.</param>
/// <param name="Zone">The box's time zone (<c>time.zone</c>).</param>
public sealed record Tier2BudgetSettings(
    TimeSpan BoxHourly, Func<string, TimeSpan> CameraHourly, TimeOnly NightFrom, TimeOnly NightTo, TimeSpan NightBudget, TimeZoneInfo Zone)
{
    /// <summary>Reads an HH:MM setting; a value that is not one (the validator refuses those) is midnight.</summary>
    public static TimeOnly TimeOfDay(string text) =>
        TimeOnly.TryParseExact(text, "HH':'mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly at) ? at : TimeOnly.MinValue;
}

/// <summary>Which budget a job may spend now: the rolling hour's, the night's, or none (held).</summary>
public enum Tier2Allowance
{
    Hourly,
    Night,
    Held,
}

/// <summary>One finished job's cost: whole-job wall time, decoding included (D6, owner on Task 1), and whose budget paid it.</summary>
/// <param name="Recheck">A second look at skipped frames: it uses what the others leave and is never counted against them.</param>
public readonly record struct Tier2Spend(DateTimeOffset At, string CameraId, string Module, TimeSpan Wall, Tier2Allowance PaidFrom, bool Recheck = false);

/// <summary>
/// The budget's accounts over the rolling hour and the night (1f D6, D6b, Q3). Pure: the caller says what time it is. The hourly cap
/// counts every job's wall time, alerts included (Q3: counted and shown), per box and per camera; a held class runs again when the hour
/// has room, or in the night window within the night's budget. May be used from several threads at once.
/// </summary>
public sealed class Tier2Budget
{
    /// <summary>The rolling window of the hourly cap.</summary>
    public static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>
    /// The share of each cap the catch-up may fill: the rest stays for live work, so a long catch-up never holds a live job (owner,
    /// 2026-11-18: it must never crowd out live jobs).
    /// </summary>
    public const double CatchupShare = 0.8;

    /// <summary>The share of each cap the second look at skipped frames may fill, of what the other work leaves: its time takes no room from them.</summary>
    public const double RecheckShare = 0.5;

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

    /// <summary>Wall time spent in the hour before <paramref name="now"/>, by the box or by one camera.</summary>
    public TimeSpan UsedInHour(DateTimeOffset now, string? cameraId = null) =>
        Sum(spend => !spend.Recheck && spend.At > now - Hour && (cameraId is null || string.Equals(spend.CameraId, cameraId, StringComparison.Ordinal)));

    /// <summary>Wall time the second look at skipped frames spent in the hour before <paramref name="now"/>, by the box or by one camera.</summary>
    public TimeSpan RecheckInHour(DateTimeOffset now, string? cameraId = null) =>
        Sum(spend => spend.Recheck && spend.At > now - Hour && (cameraId is null || string.Equals(spend.CameraId, cameraId, StringComparison.Ordinal)));

    /// <summary>Wall time one camera's work of one module spent in the hour before <paramref name="now"/>: what the backlog shows per row.</summary>
    public TimeSpan UsedInHour(DateTimeOffset now, string cameraId, string module) =>
        Sum(spend => spend.At > now - Hour
            && string.Equals(spend.CameraId, cameraId, StringComparison.Ordinal)
            && string.Equals(spend.Module, module, StringComparison.Ordinal));

    /// <summary>Wall time a module spent in the hour before <paramref name="now"/>: the scheduler's turn order within a class (D6b).</summary>
    public TimeSpan ModuleUsedInHour(DateTimeOffset now, string module) =>
        Sum(spend => spend.At > now - Hour && string.Equals(spend.Module, module, StringComparison.Ordinal));

    /// <summary>Wall time paid from the night's budget since the start of the night <paramref name="now"/> is in; zero outside one.</summary>
    public TimeSpan UsedTonight(DateTimeOffset now, Tier2BudgetSettings settings) =>
        Night(now, settings) is { } night ? Sum(spend => !spend.Recheck && spend.PaidFrom == Tier2Allowance.Night && spend.At >= night.Start) : TimeSpan.Zero;

    /// <summary>
    /// What a job of <paramref name="klass"/> on <paramref name="cameraId"/> may spend now. Alert work always runs on the hour's account
    /// (never held, Q3). Other work runs while the box and the camera both have room in the hour, else in the night window while the
    /// night has room, else it is held. <see cref="Tier2Classes.Catchup"/> and <see cref="Tier2Classes.Measure"/> count the same spends against <see cref="CatchupShare"/> of each cap, <see cref="Tier2Classes.Recheck"/> against <see cref="RecheckShare"/>.
    /// </summary>
    /// <param name="cameraId">The job's camera; null to ask for the box alone (what the backlog shows as held).</param>
    public Tier2Allowance Allow(string klass, string? cameraId, DateTimeOffset now, Tier2BudgetSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Tier2Classes.IsHeldByCap(klass))
        {
            return Tier2Allowance.Hourly;
        }

        if (string.Equals(klass, Tier2Classes.Recheck, StringComparison.Ordinal))
        {
            // Only the hour's, and only what the rest has left of it.
            bool Room(TimeSpan cap, string? camera) =>
                RecheckInHour(now, camera) < cap * RecheckShare && UsedInHour(now, camera) + RecheckInHour(now, camera) < cap;
            return Room(settings.BoxHourly, null) && (cameraId is null || Room(settings.CameraHourly(cameraId), cameraId)) ? Tier2Allowance.Hourly : Tier2Allowance.Held;
        }

        double share = klass is Tier2Classes.Catchup or Tier2Classes.Measure ? CatchupShare : 1;
        if (UsedInHour(now) < settings.BoxHourly * share && (cameraId is null || UsedInHour(now, cameraId) < settings.CameraHourly(cameraId) * share))
        {
            return Tier2Allowance.Hourly;
        }

        return Night(now, settings) is not null && UsedTonight(now, settings) < settings.NightBudget * share ? Tier2Allowance.Night : Tier2Allowance.Held;
    }

    /// <summary>
    /// When work the box's cap holds now may run again (the Intelligence page's "resumes at", 1f Task 19): the first moment enough of the
    /// rolling hour's spends have aged out that its use is under the box's cap, or the start of the next night while the night has a budget,
    /// whichever comes first. Null when the cap holds nothing now (it has room, or the night is paying), or when neither will ever come (a
    /// cap of 0 and no night).
    /// </summary>
    public DateTimeOffset? ResumesAt(DateTimeOffset now, Tier2BudgetSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (Allow(Tier2Classes.Detection, null, now, settings) != Tier2Allowance.Held)
        {
            return null;
        }

        DateTimeOffset? hour = null;
        if (settings.BoxHourly > TimeSpan.Zero)
        {
            List<Tier2Spend> inHour;
            lock (_gate)
            {
                inHour = [.. _spends.Where(spend => !spend.Recheck && spend.At > now - Hour).OrderBy(spend => spend.At)];
            }

            TimeSpan used = inHour.Aggregate(TimeSpan.Zero, (sum, spend) => sum + spend.Wall);
            foreach (Tier2Spend spend in inHour)
            {
                used -= spend.Wall;
                if (used < settings.BoxHourly)
                {
                    hour = spend.At + Hour;
                    break;
                }
            }
        }

        DateTimeOffset? night = settings.NightBudget > TimeSpan.Zero ? NextNightStart(now, settings) : null;
        return (hour, night) switch
        {
            ({ } a, { } b) => a <= b ? a : b,
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => null,
        };
    }

    /// <summary>The next start of the night window after <paramref name="now"/>, in UTC; null when the window is empty.</summary>
    public static DateTimeOffset? NextNightStart(DateTimeOffset now, Tier2BudgetSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.NightFrom == settings.NightTo)
        {
            return null;
        }

        DateTime local = TimeZoneInfo.ConvertTime(now, settings.Zone).DateTime;
        DateTime start = local.Date + settings.NightFrom.ToTimeSpan();
        if (start <= local)
        {
            start = start.AddDays(1);
        }

        return Utc(start, settings.Zone);
    }

    /// <summary>Forgets spends that count for nothing any more: older than the hour and than the start of the present night.</summary>
    public void Prune(DateTimeOffset now, Tier2BudgetSettings settings)
    {
        DateTimeOffset keep = now - Hour;
        if (Night(now, settings) is { } night && night.Start < keep)
        {
            keep = night.Start;
        }

        lock (_gate)
        {
            _spends.RemoveAll(spend => spend.At < keep);
        }
    }

    /// <summary>The night window <paramref name="now"/> falls in, in UTC; null when it falls in none (or the window is empty).</summary>
    public static (DateTimeOffset Start, DateTimeOffset End)? Night(DateTimeOffset now, Tier2BudgetSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.NightFrom == settings.NightTo)
        {
            return null;
        }

        DateTime local = TimeZoneInfo.ConvertTime(now, settings.Zone).DateTime;
        TimeOnly at = TimeOnly.FromDateTime(local);
        DateTime today = local.Date;
        DateTime start;
        if (settings.NightFrom < settings.NightTo)
        {
            if (at < settings.NightFrom || at >= settings.NightTo)
            {
                return null;
            }

            start = today + settings.NightFrom.ToTimeSpan();
        }
        else if (at >= settings.NightFrom)
        {
            start = today + settings.NightFrom.ToTimeSpan();
        }
        else if (at < settings.NightTo)
        {
            start = today.AddDays(-1) + settings.NightFrom.ToTimeSpan();
        }
        else
        {
            return null;
        }

        DateTime end = (settings.NightFrom < settings.NightTo ? start.Date : start.Date.AddDays(1)) + settings.NightTo.ToTimeSpan();
        return (Utc(start, settings.Zone), Utc(end, settings.Zone));
    }

    private static DateTimeOffset Utc(DateTime local, TimeZoneInfo zone) =>
        new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone.GetUtcOffset(local)).ToUniversalTime();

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
