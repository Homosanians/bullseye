using System.Globalization;

namespace Bullseye.Control.Domain.Settings;

/// <summary>
/// One thing wrong: the setting's path and what is wrong with it. A problem between
/// two settings also names where each of the two values came from.
/// </summary>
public sealed record SettingProblem(string Path, string Message, IReadOnlyList<SettingSource>? Sources = null);

/// <summary>
/// The ranges the validator enforces. Both ends are allowed values. Days, percents and
/// bytes follow the owner's retention table of 2026-10-13, which gives days no upper end.
/// </summary>
public static class SettingLimits
{
    public const int MinRetentionDays = 1;
    public const double MinPercent = 1;
    public const double MaxPercent = 100;

    /// <summary>A set write-queue budget is at least the 64 MiB the unset default never goes below.</summary>
    public const long MinWriteQueueBudgetBytes = 64L * 1024 * 1024;

    public const int MaxJurisdictionLength = 64;

    public static TimeSpan MaxRoll { get; } = TimeSpan.FromMinutes(10);

    public static TimeSpan MaxHoldWindow { get; } = TimeSpan.FromHours(24);

    public static TimeSpan MinSegmentLength { get; } = TimeSpan.FromSeconds(2);

    public static TimeSpan MaxSegmentLength { get; } = TimeSpan.FromMinutes(10);

    /// <summary>The silence range is the media host's: 1 to 3600 seconds.</summary>
    public static TimeSpan MinSilenceTimeout { get; } = TimeSpan.FromSeconds(1);

    public static TimeSpan MaxSilenceTimeout { get; } = TimeSpan.FromSeconds(3600);
}

/// <summary>
/// Checks settings before they are saved. Returns every problem at once and never
/// throws, whatever it is given: the input is whatever a client sent.
/// </summary>
public static class SettingsValidator
{
    /// <summary>Checks one layer on its own: levels, ranges and shapes.</summary>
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

        check.Level(SettingCatalog.RetentionTotalDays, layer.RetentionTotalDays is not null);
        check.AtLeast(SettingPaths.RetentionTotalDays, layer.RetentionTotalDays, SettingLimits.MinRetentionDays, "day");

        check.Level(SettingCatalog.RetentionTiered, layer.RetentionTiered is not null);

        check.Level(SettingCatalog.RetentionHighQualityDays, layer.RetentionHighQualityDays is not null);
        check.AtLeast(SettingPaths.RetentionHighQualityDays, layer.RetentionHighQualityDays, SettingLimits.MinRetentionDays, "day");

        check.Level(SettingCatalog.RetentionEventDays, layer.RetentionEventDays is not null);
        check.AtLeast(SettingPaths.RetentionEventDays, layer.RetentionEventDays, SettingLimits.MinRetentionDays, "day");

        check.Level(SettingCatalog.SpaceLimitPercent, layer.SpaceLimitPercent is not null);
        check.Percent(SettingPaths.SpaceLimitPercent, layer.SpaceLimitPercent);

        check.Level(SettingCatalog.SpaceLimitBytes, layer.SpaceLimitBytes is not null);
        check.AtLeast(SettingPaths.SpaceLimitBytes, layer.SpaceLimitBytes, 1, "byte");

        check.Level(SettingCatalog.WriteQueueBudgetBytes, layer.WriteQueueBudgetBytes is not null);
        check.AtLeast(SettingPaths.WriteQueueBudgetBytes, layer.WriteQueueBudgetBytes, SettingLimits.MinWriteQueueBudgetBytes, "bytes (64 MiB)");

        check.Level(SettingCatalog.SlowDiskPriority, layer.SlowDiskPriority is not null);
        check.Defined(SettingPaths.SlowDiskPriority, layer.SlowDiskPriority);

        check.Level(SettingCatalog.LockedShareWarningPercent, layer.LockedShareWarningPercent is not null);
        check.Percent(SettingPaths.LockedShareWarningPercent, layer.LockedShareWarningPercent);

        check.Level(SettingCatalog.EnabledAlertRules, layer.EnabledAlertRules is not null);
        check.AlertRules(layer.EnabledAlertRules);

        check.Level(SettingCatalog.Jurisdiction, layer.Jurisdiction is not null);
        check.Jurisdiction(layer.Jurisdiction);

        check.Level(SettingCatalog.UnknownFaceDays, layer.UnknownFaceRetention is not null);
        check.UnknownFaces(layer.UnknownFaceRetention);

        check.Level(SettingCatalog.MainSilenceTimeout, layer.MainSilenceTimeout is not null);
        check.Range(SettingPaths.MainSilenceTimeout, layer.MainSilenceTimeout, SettingLimits.MinSilenceTimeout, SettingLimits.MaxSilenceTimeout);

        check.Level(SettingCatalog.SubSilenceTimeout, layer.SubSilenceTimeout is not null);
        check.Range(SettingPaths.SubSilenceTimeout, layer.SubSilenceTimeout, SettingLimits.MinSilenceTimeout, SettingLimits.MaxSilenceTimeout);

        check.Level(SettingCatalog.LogRules, layer.LogRules is not null);
        check.LogRules(layer.LogRules);

        return check.Problems;
    }

    /// <summary>
    /// Checks the rules that hold between settings, on the values as they resolve for
    /// one camera. Run it on the result of resolving the layers as they would be after
    /// the save, for every camera the save touches.
    /// </summary>
    /// <remarks>
    /// The one rule so far: <c>retention.high_quality_days</c> must not exceed
    /// <c>retention.total_days</c>. It is enforced whether or not <c>retention.tiered</c>
    /// is on, because the retention planner refuses such a policy either way and then
    /// deletes nothing. So lowering a camera's total days below the inherited
    /// high-quality days means lowering those too.
    /// </remarks>
    public static IReadOnlyList<SettingProblem> ValidateResolved(ResolvedSettings? resolved)
    {
        if (resolved?.Settings is not EffectiveSettings settings)
        {
            return [new SettingProblem(string.Empty, "No settings were given.")];
        }

        if (settings.RetentionHighQualityDays <= settings.RetentionTotalDays)
        {
            return [];
        }

        SettingSource high = SourceOf(resolved, SettingPaths.RetentionHighQualityDays);
        SettingSource total = SourceOf(resolved, SettingPaths.RetentionTotalDays);
        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"{high.Path} is {settings.RetentionHighQualityDays} ({Describe(high.Layer)}) but must not exceed {total.Path}, which is {settings.RetentionTotalDays} ({Describe(total.Layer)}).");
        return [new SettingProblem(SettingPaths.RetentionHighQualityDays, message, [high, total])];
    }

    /// <summary>Checks the weekly schedule of modes.</summary>
    /// <param name="schedule">The schedule; null means there is none, which is valid.</param>
    /// <param name="knownModes">The names of the modes that exist, or null to skip that check.</param>
    public static IReadOnlyList<SettingProblem> Validate(ModeSchedule? schedule, IReadOnlyCollection<string>? knownModes = null)
    {
        if (schedule is null)
        {
            return [];
        }

        if (!schedule.IsFullWeek)
        {
            string message = string.Create(
                CultureInfo.InvariantCulture,
                $"A schedule covers a full week of {ModeSchedule.HoursPerWeek} hours; this one has {schedule.Hours?.Count ?? 0}.");
            return [new SettingProblem(SettingPaths.ModeSchedule, message)];
        }

        var problems = new List<SettingProblem>();
        for (int hour = 0; hour < schedule.Hours.Count; hour++)
        {
            string? mode = schedule.Hours[hour];
            if (!IsTrimmedName(mode))
            {
                problems.Add(new SettingProblem(Indexed(SettingPaths.ModeSchedule, hour), "Every hour needs a mode."));
            }
            else if (knownModes is not null && !knownModes.Contains(mode, StringComparer.Ordinal))
            {
                problems.Add(new SettingProblem(Indexed(SettingPaths.ModeSchedule, hour), $"There is no mode '{mode}'."));
            }
        }

        return problems;
    }

    private static SettingSource SourceOf(ResolvedSettings resolved, string path) =>
        resolved.Sources is not null && resolved.Sources.TryGetValue(path, out SettingSource source)
            ? source
            : new SettingSource(SettingLayer.Default, path);

    private static string Describe(SettingLayer layer) => layer switch
    {
        SettingLayer.Global => "set at the global level",
        SettingLayer.Camera => "set on the camera",
        SettingLayer.Mode => "set by the mode",
        _ => "the built-in default",
    };

    private static bool IsTrimmedName([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? name) =>
        !string.IsNullOrEmpty(name) && !char.IsWhiteSpace(name[0]) && !char.IsWhiteSpace(name[^1]);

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

        public void AtLeast(string path, long? value, long min, string unit)
        {
            if (value is long given && given < min)
            {
                Add(path, string.Create(CultureInfo.InvariantCulture, $"Must be at least {min} {unit}."));
            }
        }

        public void Percent(string path, double? value)
        {
            // Written so that NaN, which fails every comparison, is a problem too.
            if (value is double given && !(given >= SettingLimits.MinPercent && given <= SettingLimits.MaxPercent))
            {
                Add(path, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be a number between {SettingLimits.MinPercent} and {SettingLimits.MaxPercent} percent."));
            }
        }

        public void CountedEvents(IReadOnlyList<CountedEvent>? counted)
        {
            for (int i = 0; i < (counted?.Count ?? 0); i++)
            {
                string path = Indexed(SettingPaths.CountedEvents, i);
                CountedEvent? entry = counted![i];
                if (entry is null)
                {
                    Add(path, "The entry is empty.");
                }
                else if (!Enum.IsDefined(entry.Source))
                {
                    Add(path, "Not one of the event sources.");
                }
                else if (entry.Kind is not null && !IsTrimmedName(entry.Kind))
                {
                    Add(path, "A kind must not be empty or start or end with whitespace; leave it out to count every kind.");
                }
            }
        }

        public void AlertRules(IReadOnlyList<string>? ruleIds)
        {
            for (int i = 0; i < (ruleIds?.Count ?? 0); i++)
            {
                if (!IsTrimmedName(ruleIds![i]))
                {
                    Add(Indexed(SettingPaths.EnabledAlertRules, i), "A rule id must not be empty or start or end with whitespace.");
                }
            }
        }

        public void Jurisdiction(string? jurisdiction)
        {
            if (jurisdiction is not null
                && (!IsTrimmedName(jurisdiction) || jurisdiction.Length > SettingLimits.MaxJurisdictionLength))
            {
                Add(SettingPaths.Jurisdiction, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be a preset's name of at most {SettingLimits.MaxJurisdictionLength} characters, without surrounding whitespace; \"none\" for no preset."));
            }
        }

        public void UnknownFaces(UnknownFaceRetention? retention)
        {
            if (retention is { IsIndefinite: false, Days: < 0 })
            {
                Add(SettingPaths.UnknownFaceDays, "Must be 0 or more days, or indefinite.");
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

    private static string Indexed(string path, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]");
}
