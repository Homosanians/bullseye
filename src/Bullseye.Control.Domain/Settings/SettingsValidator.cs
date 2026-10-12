using System.Globalization;

namespace Bullseye.Control.Domain.Settings;

/// <summary>One thing wrong with a layer: the setting's path and what is wrong with it.</summary>
public sealed record SettingProblem(string Path, string Message);

/// <summary>The ranges the validator enforces. Both ends are allowed values.</summary>
public static class SettingLimits
{
    public const int MinRetentionDays = 1;
    public const int MaxRetentionDays = 3650;
    public const int MaxPercent = 100;

    public static TimeSpan MaxRoll { get; } = TimeSpan.FromMinutes(10);

    public static TimeSpan MaxHoldWindow { get; } = TimeSpan.FromHours(24);

    public static TimeSpan MinSegmentLength { get; } = TimeSpan.FromSeconds(2);

    public static TimeSpan MaxSegmentLength { get; } = TimeSpan.FromMinutes(10);

    public static TimeSpan MinSilenceTimeout { get; } = TimeSpan.FromSeconds(1);

    public static TimeSpan MaxSilenceTimeout { get; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// Checks one layer before it is saved. Returns every problem at once and never
/// throws, whatever the layer holds: the input is whatever a client sent.
/// </summary>
public static class SettingsValidator
{
    /// <param name="layer">The settings to check.</param>
    /// <param name="level">Which layer they would be saved to: global, camera or mode.</param>
    public static IReadOnlyList<SettingProblem> Validate(SettingsLayer? layer, SettingLayer level)
    {
        if (layer is null)
        {
            return [new SettingProblem(string.Empty, "No settings were given.")];
        }

        if (level is not (SettingLayer.Global or SettingLayer.Camera or SettingLayer.Mode))
        {
            return [new SettingProblem(string.Empty, "Settings are saved to the global, camera or mode level only.")];
        }

        var check = new Check(level);

        check.Level(SettingCatalog.Mode, layer.Mode is not null);
        check.Defined(SettingPaths.Mode, layer.Mode);

        check.Level(SettingCatalog.Schedule, layer.Schedule is not null);
        check.Schedule(layer.Schedule);

        check.Level(SettingCatalog.Streams, layer.Streams is not null);
        check.Defined(SettingPaths.Streams, layer.Streams);

        check.Level(SettingCatalog.Audio, layer.Audio is not null);

        check.Level(SettingCatalog.SegmentLength, layer.SegmentLength is not null);
        check.Range(SettingPaths.SegmentLength, layer.SegmentLength, SettingLimits.MinSegmentLength, SettingLimits.MaxSegmentLength);

        check.Level(SettingCatalog.PreRoll, layer.PreRoll is not null);
        check.Range(SettingPaths.PreRoll, layer.PreRoll, TimeSpan.Zero, SettingLimits.MaxRoll);

        check.Level(SettingCatalog.PostRoll, layer.PostRoll is not null);
        check.Range(SettingPaths.PostRoll, layer.PostRoll, TimeSpan.Zero, SettingLimits.MaxRoll);

        check.Level(SettingCatalog.CountedEvents, layer.CountedEvents is not null);
        check.CountedEvents(layer.CountedEvents);

        check.Level(SettingCatalog.HoldWindow, layer.HoldWindow is not null);
        check.Range(SettingPaths.HoldWindow, layer.HoldWindow, TimeSpan.Zero, SettingLimits.MaxHoldWindow);

        check.PerEventType(layer.PerEventType);

        check.Level(SettingCatalog.RetentionMain, layer.RetentionMainDays is not null);
        check.Range(SettingPaths.RetentionMain, layer.RetentionMainDays, SettingLimits.MinRetentionDays, SettingLimits.MaxRetentionDays, "days");

        check.Level(SettingCatalog.RetentionSub, layer.RetentionSubDays is not null);
        check.Range(SettingPaths.RetentionSub, layer.RetentionSubDays, SettingLimits.MinRetentionDays, SettingLimits.MaxRetentionDays, "days");

        check.Level(SettingCatalog.CameraShare, layer.CameraSharePercent is not null);
        check.Range(SettingPaths.CameraShare, layer.CameraSharePercent, 0, SettingLimits.MaxPercent, "percent");

        check.Level(SettingCatalog.EventCap, layer.EventCapPercent is not null);
        check.Range(SettingPaths.EventCap, layer.EventCapPercent, 0, SettingLimits.MaxPercent, "percent");

        check.Level(SettingCatalog.MainSilenceTimeout, layer.MainSilenceTimeout is not null);
        check.Range(SettingPaths.MainSilenceTimeout, layer.MainSilenceTimeout, SettingLimits.MinSilenceTimeout, SettingLimits.MaxSilenceTimeout);

        check.Level(SettingCatalog.SubSilenceTimeout, layer.SubSilenceTimeout is not null);
        check.Range(SettingPaths.SubSilenceTimeout, layer.SubSilenceTimeout, SettingLimits.MinSilenceTimeout, SettingLimits.MaxSilenceTimeout);

        check.Level(SettingCatalog.LogRules, layer.LogRules is not null);
        check.LogRules(layer.LogRules);

        return check.Problems;
    }

    private sealed class Check(SettingLayer level)
    {
        public List<SettingProblem> Problems { get; } = [];

        public void Level(SettingInfo info, bool isSet) => Level(info, info.Path, isSet);

        public void Defined<T>(string path, T? value)
            where T : struct, Enum
        {
            if (value is T given && !Enum.IsDefined(given))
            {
                Add(path, "Not one of the allowed values.");
            }
        }

        public void Range(string path, TimeSpan? value, TimeSpan min, TimeSpan max)
        {
            if (value is TimeSpan given && (given < min || given > max))
            {
                Add(path, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be between {min.TotalSeconds} and {max.TotalSeconds} seconds."));
            }
        }

        public void Range(string path, int? value, int min, int max, string unit)
        {
            if (value is int given && (given < min || given > max))
            {
                Add(path, string.Create(CultureInfo.InvariantCulture, $"Must be between {min} and {max} {unit}."));
            }
        }

        public void Schedule(WeeklySchedule? schedule)
        {
            if (schedule is null)
            {
                return;
            }

            if (!schedule.IsFullWeek)
            {
                Add(SettingPaths.Schedule, string.Create(
                    CultureInfo.InvariantCulture,
                    $"A schedule covers a full week of {WeeklySchedule.HoursPerWeek} hours; this one has {schedule.Hours?.Count ?? 0}."));
                return;
            }

            for (int hour = 0; hour < schedule.Hours.Count; hour++)
            {
                Defined(Indexed(SettingPaths.Schedule, hour), schedule.Hours[hour]);
            }
        }

        public void CountedEvents(IReadOnlyList<string>? counted)
        {
            for (int i = 0; i < (counted?.Count ?? 0); i++)
            {
                if (!EventTypes.IsKnown(counted![i]))
                {
                    Add(Indexed(SettingPaths.CountedEvents, i), $"Unknown event type '{counted[i]}'.");
                }
            }
        }

        public void PerEventType(IReadOnlyDictionary<string, EventTypeSettings>? perType)
        {
            foreach ((string eventType, EventTypeSettings? entry) in perType ?? new Dictionary<string, EventTypeSettings>())
            {
                string entryPath = $"{SettingPaths.PerEventType}.{eventType}";
                if (!EventTypes.IsKnown(eventType))
                {
                    Add(entryPath, $"Unknown event type '{eventType}'.");
                }

                if (entry is null)
                {
                    Add(entryPath, "The event type has no values.");
                    continue;
                }

                string preRoll = SettingPaths.PreRollFor(eventType);
                Level(SettingCatalog.PerTypePreRoll, preRoll, entry.PreRoll is not null);
                Range(preRoll, entry.PreRoll, TimeSpan.Zero, SettingLimits.MaxRoll);

                string postRoll = SettingPaths.PostRollFor(eventType);
                Level(SettingCatalog.PerTypePostRoll, postRoll, entry.PostRoll is not null);
                Range(postRoll, entry.PostRoll, TimeSpan.Zero, SettingLimits.MaxRoll);

                string retention = SettingPaths.RetentionFor(eventType);
                Level(SettingCatalog.PerTypeRetention, retention, entry.RetentionDays is not null);
                Range(retention, entry.RetentionDays, SettingLimits.MinRetentionDays, SettingLimits.MaxRetentionDays, "days");
            }
        }

        public void LogRules(IReadOnlyList<LogRuleSetting>? rules)
        {
            for (int i = 0; i < (rules?.Count ?? 0); i++)
            {
                string path = Indexed(SettingPaths.LogRules, i);
                LogRuleSetting? rule = rules![i];
                if (rule is null)
                {
                    Add(path, "The rule is empty.");
                }
                else if (!Enum.IsDefined(rule.MinimumLevel))
                {
                    Add(path, "The minimum level is not a log level.");
                }
                else if (rule.CategoryPrefix is { Length: 0 } || rule.AttributeName is { Length: 0 })
                {
                    Add(path, "A category prefix or attribute name must not be empty; leave it out instead.");
                }
                else if ((rule.AttributeName is null) != (rule.AttributeValue is null))
                {
                    Add(path, "An attribute rule needs both the attribute's name and its value.");
                }
            }
        }

        private static string Indexed(string path, int index) =>
            string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]");

        private void Level(SettingInfo info, string path, bool isSet)
        {
            if (isSet && !info.AllowedAt(level))
            {
                string name = level switch
                {
                    SettingLayer.Camera => "a camera",
                    SettingLayer.Mode => "a mode",
                    _ => "the global level",
                };
                Add(path, $"This setting cannot be set on {name}.");
            }
        }

        private void Add(string path, string message) => Problems.Add(new SettingProblem(path, message));
    }
}
