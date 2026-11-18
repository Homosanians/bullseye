using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// One camera and module of the backlog: waiting jobs by class and how many of them the budget holds (the box's cap or the camera's
/// own), the oldest, the jobs dropped for gone footage, and the hour's use of this camera's work of this module.
/// </summary>
public sealed record Tier2BacklogRowModel(
    string Camera,
    string Module,
    IReadOnlyDictionary<string, int> Queued,
    DateTimeOffset? OldestAt,
    int SkippedFootageGone,
    double UsedSeconds,
    double? CapSeconds,
    IReadOnlyDictionary<string, int> Held);

/// <summary>
/// The rolling hour's use of the box's cap, and when the work it holds may run again (null when it holds nothing now): the hour having
/// room, or the next night, whichever comes first (add-only, 1f Task 19).
/// </summary>
public sealed record Tier2HourModel(double UsedSeconds, double CapSeconds, DateTimeOffset? ResumesAt = null);

/// <summary>Tonight's window (box-local HH:MM) and its extra budget.</summary>
public sealed record Tier2TonightModel(string From, string To, double BudgetSeconds, double UsedSeconds);

/// <summary>
/// What is left of a module's catch-up: the tracks and hours its model in use has yet to describe, those neither stream has footage for any
/// more, and those that failed and wait to be tried again (add-only).
/// </summary>
public sealed record Tier2CatchUpModel(string Module, int Objects, int Hours, int NoFootage, int Failed);

/// <summary>
/// The second look at skipped frames (<c>detection.recheck_skipped</c>): the spans waiting and the seconds of footage they hold, and in all what it found,
/// what needed no look, and what it could not do: the footage gone, too many waiting, failed (add-only).
/// </summary>
public sealed record Tier2RecheckModel(int Waiting, double WaitingSeconds, int Looked, int Found, int Covered, int FootageGone, int TooMany, int Failed);

/// <summary><c>GET tier2/backlog</c>.</summary>
public sealed record Tier2BacklogModel(IReadOnlyList<Tier2BacklogRowModel> Rows, Tier2HourModel Hour, Tier2TonightModel Tonight)
{
    /// <summary>Each module's catch-up with anything to say; none when no module has one.</summary>
    public IReadOnlyList<Tier2CatchUpModel> CatchUp { get; init; } = [];

    /// <summary>The second look at skipped frames; null while it has nothing to say.</summary>
    public Tier2RecheckModel? Recheck { get; init; }
}

/// <summary>
/// The tier-2 backlog (1f D6, D7; the gate's "the backlog shows in the UI"): per camera and module the jobs waiting by class with the
/// oldest and how many are held, the jobs dropped because their footage went first, and the rolling hour's wall seconds of that camera
/// and module beside the camera's own cap; the
/// box's hour against its cap; tonight's window and budget. Admins only. Seconds are whole-job wall time, the units the cap counts.
/// </summary>
public static class Tier2Api
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("tier2/backlog", (Tier2JobStore jobs, Tier2Dispatcher dispatcher, SettingsStore settings, TimeProvider time) =>
            Results.Ok(Build(jobs, dispatcher, settings, time.GetUtcNow()) with
            {
                CatchUp = [.. dispatcher.CatchUp?.Status().Select(each => new Tier2CatchUpModel(each.Module, each.Objects, each.Hours, each.NoFootage, each.Failed)) ?? []],
                Recheck = dispatcher.Recheck?.Status() is { } recheck
                    ? new Tier2RecheckModel(recheck.Waiting, recheck.WaitingSeconds, recheck.Looked, recheck.Found, recheck.Covered, recheck.FootageGone, recheck.TooMany, recheck.Failed)
                    : null,
            }))
        .WithName("GetTier2Backlog").WithTags("Analysis")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<Tier2BacklogModel>();
    }

    public static Tier2BacklogModel Build(Tier2JobStore jobs, Tier2Dispatcher dispatcher, SettingsStore settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(settings);
        Tier2BudgetSettings budget = dispatcher.BudgetSettings();
        var gone = new Dictionary<(string, string), int>();
        foreach (Tier2UsageRow usage in jobs.Usage(now - Tier2JobStore.UsageKept))
        {
            if (usage.Module != Domain.Modules.ModuleTableRules.Core && usage.Skipped.TryGetValue(Tier2JobStore.FootageGone, out int count))
            {
                gone[(usage.CameraId, usage.Module)] = gone.GetValueOrDefault((usage.CameraId, usage.Module)) + count;
            }
        }

        var rows = new List<Tier2BacklogRowModel>();

        // The second look at skipped frames is the core's and has its own line (Tier2RecheckModel), not a row of a module.
        IReadOnlyList<Tier2BacklogRow> backlog = [.. jobs.Backlog().Where(row => row.Klass != Tier2Classes.Recheck)];
        IEnumerable<(string Camera, string Module)> keys = backlog.Select(row => (row.CameraId, row.Module)).Concat(gone.Keys).Distinct();
        foreach ((string camera, string module) in keys.OrderBy(key => key.Camera, StringComparer.Ordinal).ThenBy(key => key.Module, StringComparer.Ordinal))
        {
            var queued = Tier2Classes.InOrder.ToDictionary(klass => klass, _ => 0, StringComparer.Ordinal);
            var held = Tier2Classes.InOrder.ToDictionary(klass => klass, _ => 0, StringComparer.Ordinal);
            DateTimeOffset? oldest = null;
            foreach (Tier2BacklogRow row in backlog.Where(row => row.CameraId == camera && row.Module == module))
            {
                queued[row.Klass] = row.Count;
                held[row.Klass] = row.Held;
                oldest = oldest is { } before && before <= row.Oldest ? before : row.Oldest;
            }

            ResolvedSettings resolved = settings.Resolve(camera);
            bool own = resolved.Sources.TryGetValue(SettingPaths.Tier2HourlySeconds, out SettingSource source) && source.Layer == SettingLayer.Camera;
            rows.Add(new Tier2BacklogRowModel(
                camera,
                module,
                queued,
                oldest,
                gone.GetValueOrDefault((camera, module)),
                dispatcher.Budget.UsedInHour(now, camera, module).TotalSeconds,
                own ? resolved.Settings.Tier2HourlySeconds : null,
                held));
        }

        EffectiveSettings global = settings.ResolveGlobal().Settings;
        return new Tier2BacklogModel(
            rows,
            new Tier2HourModel(dispatcher.Budget.UsedInHour(now).TotalSeconds, global.Tier2HourlySeconds, dispatcher.Budget.ResumesAt(now, budget)),
            new Tier2TonightModel(global.OvernightFrom, global.OvernightTo, global.OvernightSeconds, dispatcher.Budget.UsedTonight(now, budget).TotalSeconds));
    }
}
