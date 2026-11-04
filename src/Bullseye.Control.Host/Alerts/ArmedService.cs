using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>
/// Armed and Disarmed on the box (1d Task 15b). The switch is the global <c>alerts.armed</c> and its schedule
/// <c>alerts.arm_schedule</c>; when it was last switched here is kept in the control database's <c>meta</c> table (<see cref="SwitchedAtKey"/>,
/// no schema change), so a switch by hand holds until the schedule's next change across a restart (<see cref="ArmedState"/>). A value set
/// through the settings routes has no moment: with a schedule, the schedule decides. May be used from several threads at once.
/// </summary>
public sealed class ArmedService(ControlDatabase database, SettingsStore settings, TimeProvider time)
{
    /// <summary>The <c>meta</c> key of the last switch's moment, in unix milliseconds.</summary>
    public const string SwitchedAtKey = "alerts_armed_at";

    /// <summary>Whether the box is armed now, why, and until when.</summary>
    public ArmedNow Now()
    {
        EffectiveSettings global = settings.ResolveGlobal().Settings;
        WeekSchedule? schedule = WeekSchedule.TryParse(global.ArmSchedule, out WeekSchedule? parsed) ? parsed : null;
        return ArmedState.At(new ArmedSwitch(global.Armed, SwitchedAt()), schedule, time.GetUtcNow(), global.TimeZone);
    }

    /// <summary>The schedule as stored; null when there is none.</summary>
    public IReadOnlyList<string>? Schedule() => settings.ResolveGlobal().Settings.ArmSchedule;

    /// <summary>Switches the box to armed or disarmed by hand, now.</summary>
    /// <returns>The problems of the save; empty when it was kept.</returns>
    public IReadOnlyList<SettingProblem> Switch(bool armed)
    {
        SettingsSaveResult saved = settings.UpdateGlobal(new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            [SettingPaths.Armed] = JsonSerializer.SerializeToElement(armed),
        });
        if (saved.IsSaved)
        {
            database.Write((connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
                command.Parameters.AddWithValue("$key", SwitchedAtKey);
                command.Parameters.AddWithValue("$value", time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
                return command.ExecuteNonQuery();
            });
        }

        return Problems(saved);
    }

    /// <summary>Sets the weekly schedule, or removes it with null.</summary>
    /// <returns>The problems of the save; empty when it was kept.</returns>
    public IReadOnlyList<SettingProblem> SetSchedule(IReadOnlyList<string>? schedule) => Problems(schedule is null
        ? settings.UpdateGlobal(new Dictionary<string, JsonElement>(StringComparer.Ordinal), [SettingPaths.ArmSchedule])
        : settings.UpdateGlobal(new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [SettingPaths.ArmSchedule] = JsonSerializer.SerializeToElement(schedule) }));

    private static IReadOnlyList<SettingProblem> Problems(SettingsSaveResult saved) =>
        saved.IsSaved ? [] : saved.Problems.Count > 0 ? [.. saved.Problems.Select(found => found.Problem)] : [new SettingProblem(string.Empty, "The settings changed meanwhile; try again.")];

    private DateTimeOffset? SwitchedAt()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", SwitchedAtKey);
        return command.ExecuteScalar() is string text && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : null;
    }
}
