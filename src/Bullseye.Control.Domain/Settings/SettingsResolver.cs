namespace Bullseye.Control.Domain.Settings;

/// <summary>
/// Where an effective value came from: the layer, and the path of the setting that
/// supplied it. The path differs from the setting's own only when a per-event-type
/// value fell back to the general one.
/// </summary>
public readonly record struct SettingSource(SettingLayer Layer, string Path);

/// <summary>
/// One camera's effective settings and the source of every setting, keyed by path.
/// A setting whose source is an earlier layer than the one being edited is inherited;
/// "reset to inherited" removes the value from the layer named here.
/// </summary>
public sealed record ResolvedSettings(
    EffectiveSettings Settings,
    IReadOnlyDictionary<string, SettingSource> Sources);

/// <summary>
/// Resolves the setting layers into one effective config for a camera. A pure
/// function: the same layers always give the same result, and nothing is read from
/// outside the arguments.
/// </summary>
public static class SettingsResolver
{
    /// <summary>
    /// Applies the layers in order: defaults, global, the camera's overrides, the
    /// active mode's overrides for that camera. A later layer wins. Which mode is
    /// active is not decided here; see <see cref="Modes.Active"/>.
    ///
    /// Choices:
    /// <list type="bullet">
    /// <item>A value stored at a layer the setting does not belong to (a segment length
    /// on a camera, a retention number in a mode) is ignored here; the validator reports
    /// it before it is saved.</item>
    /// <item>Per-event-type values resolve through the layers on their own, and only a
    /// type that no layer sets falls back to the general value. So a per-type value in
    /// the global layer beats a general value in a camera's overrides.</item>
    /// <item>An optional setting (event days, the byte limits, the alert rules) that no
    /// layer sets stays unset. A later layer cannot unset what an earlier layer set.</item>
    /// </list>
    /// </summary>
    public static ResolvedSettings Resolve(
        EffectiveSettings defaults,
        SettingsLayer global,
        SettingsLayer? camera = null,
        SettingsLayer? mode = null)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(global);

        var pass = new Pass(global, camera, mode);

        // The general rolls are resolved first, in statements of their own, because the
        // per-type values fall back to their sources. Nothing below relies on the order
        // in which an object initializer happens to run.
        TimeSpan preRoll = pass.Value(SettingCatalog.PreRoll, layer => layer.PreRoll, defaults.PreRoll);
        TimeSpan postRoll = pass.Value(SettingCatalog.PostRoll, layer => layer.PostRoll, defaults.PostRoll);
        SortedDictionary<string, EventTypeSettings> perEventType = pass.PerEventType(
            defaults,
            pass.Sources[SettingPaths.PreRoll],
            pass.Sources[SettingPaths.PostRoll]);

        var settings = new EffectiveSettings
        {
            Mode = pass.Value(SettingCatalog.Mode, layer => layer.Mode, defaults.Mode),
            Streams = pass.Value(SettingCatalog.Streams, layer => layer.Streams, defaults.Streams),
            Audio = pass.Value(SettingCatalog.Audio, layer => layer.Audio, defaults.Audio),
            SegmentLength = pass.Value(SettingCatalog.SegmentLength, layer => layer.SegmentLength, defaults.SegmentLength),
            PreRoll = preRoll,
            PostRoll = postRoll,
            CountedEvents = pass.Reference(SettingCatalog.CountedEvents, layer => layer.CountedEvents, defaults.CountedEvents) ?? [],
            HoldWindow = pass.Value(SettingCatalog.HoldWindow, layer => layer.HoldWindow, defaults.HoldWindow),
            PerEventType = perEventType,
            RetentionTotalDays = pass.Value(SettingCatalog.RetentionTotalDays, layer => layer.RetentionTotalDays, defaults.RetentionTotalDays),
            RetentionTiered = pass.Value(SettingCatalog.RetentionTiered, layer => layer.RetentionTiered, defaults.RetentionTiered),
            RetentionHighQualityDays = pass.Value(SettingCatalog.RetentionHighQualityDays, layer => layer.RetentionHighQualityDays, defaults.RetentionHighQualityDays),
            RetentionEventDays = pass.Optional(SettingCatalog.RetentionEventDays, layer => layer.RetentionEventDays, defaults.RetentionEventDays),
            SpaceLimitPercent = pass.Value(SettingCatalog.SpaceLimitPercent, layer => layer.SpaceLimitPercent, defaults.SpaceLimitPercent),
            SpaceLimitBytes = pass.Optional(SettingCatalog.SpaceLimitBytes, layer => layer.SpaceLimitBytes, defaults.SpaceLimitBytes),
            WriteQueueBudgetBytes = pass.Optional(SettingCatalog.WriteQueueBudgetBytes, layer => layer.WriteQueueBudgetBytes, defaults.WriteQueueBudgetBytes),
            SlowDiskPriority = pass.Value(SettingCatalog.SlowDiskPriority, layer => layer.SlowDiskPriority, defaults.SlowDiskPriority),
            LockedShareWarningPercent = pass.Value(SettingCatalog.LockedShareWarningPercent, layer => layer.LockedShareWarningPercent, defaults.LockedShareWarningPercent),
            MainSilenceTimeout = pass.Value(SettingCatalog.MainSilenceTimeout, layer => layer.MainSilenceTimeout, defaults.MainSilenceTimeout),
            SubSilenceTimeout = pass.Value(SettingCatalog.SubSilenceTimeout, layer => layer.SubSilenceTimeout, defaults.SubSilenceTimeout),
            LogRules = pass.Reference(SettingCatalog.LogRules, layer => layer.LogRules, defaults.LogRules) ?? [],
            EnabledAlertRules = pass.Reference(SettingCatalog.EnabledAlertRules, layer => layer.EnabledAlertRules, defaults.EnabledAlertRules),
            Jurisdiction = pass.Reference(SettingCatalog.Jurisdiction, layer => layer.Jurisdiction, defaults.Jurisdiction) ?? "none",
            UnknownFaceRetention = pass.Value(SettingCatalog.UnknownFaceDays, layer => layer.UnknownFaceRetention, defaults.UnknownFaceRetention),
        };

        return new ResolvedSettings(settings, pass.Sources.AsReadOnly());
    }

    private static EventTypeSettings? Entry(IReadOnlyDictionary<string, EventTypeSettings>? perType, string eventType) =>
        perType is not null && perType.TryGetValue(eventType, out EventTypeSettings? entry) ? entry : null;

    /// <summary>One resolution: the layers, latest first, and the sources found so far.</summary>
    private sealed class Pass(SettingsLayer global, SettingsLayer? camera, SettingsLayer? mode)
    {
        private readonly (SettingLayer Level, SettingsLayer? Values)[] _layers =
        [
            (SettingLayer.Mode, mode),
            (SettingLayer.Camera, camera),
            (SettingLayer.Global, global),
        ];

        public Dictionary<string, SettingSource> Sources { get; } = new(StringComparer.Ordinal);

        /// <summary>A setting that always has a value.</summary>
        public T Value<T>(SettingInfo info, Func<SettingsLayer, T?> read, T fallback)
            where T : struct =>
            Optional(info, read, fallback) ?? fallback;

        /// <summary>A setting that may stay unset when neither a layer nor the defaults set it.</summary>
        public T? Optional<T>(SettingInfo info, Func<SettingsLayer, T?> read, T? fallback)
            where T : struct
        {
            if (Find(info, info.Path, read) is T found)
            {
                return found;
            }

            Sources[info.Path] = new SettingSource(SettingLayer.Default, info.Path);
            return fallback;
        }

        public T? Reference<T>(SettingInfo info, Func<SettingsLayer, T?> read, T? fallback)
            where T : class
        {
            foreach ((SettingLayer level, SettingsLayer? values) in _layers)
            {
                if (values is not null && info.AllowedAt(level) && read(values) is T found)
                {
                    Sources[info.Path] = new SettingSource(level, info.Path);
                    return found;
                }
            }

            Sources[info.Path] = new SettingSource(SettingLayer.Default, info.Path);
            return fallback;
        }

        /// <summary>
        /// Merges the per-type overrides of every layer, value by value. The result
        /// holds only what some layer set; the sources also cover the values that fall back.
        /// </summary>
        /// <param name="defaults">The built-in defaults, whose per-type values are the first layer.</param>
        /// <param name="preRollSource">The source of the general pre-roll, for types that fall back to it.</param>
        /// <param name="postRollSource">The source of the general post-roll, for types that fall back to it.</param>
        public SortedDictionary<string, EventTypeSettings> PerEventType(
            EffectiveSettings defaults,
            SettingSource preRollSource,
            SettingSource postRollSource)
        {
            var merged = new SortedDictionary<string, EventTypeSettings>(StringComparer.Ordinal);
            foreach (string eventType in MentionedEventTypes(defaults))
            {
                EventTypeSettings? shipped = Entry(defaults.PerEventType, eventType);
                string preRollPath = SettingPaths.PreRollFor(eventType);
                string postRollPath = SettingPaths.PostRollFor(eventType);

                var entry = new EventTypeSettings(
                    PerType(SettingCatalog.PerTypePreRoll, preRollPath, eventType, e => e.PreRoll, shipped?.PreRoll, preRollSource),
                    PerType(SettingCatalog.PerTypePostRoll, postRollPath, eventType, e => e.PostRoll, shipped?.PostRoll, postRollSource));

                if (entry != new EventTypeSettings())
                {
                    merged[eventType] = entry;
                }
            }

            return merged;
        }

        private T? PerType<T>(
            SettingInfo info,
            string path,
            string eventType,
            Func<EventTypeSettings, T?> read,
            T? shipped,
            SettingSource whenUnset)
            where T : struct
        {
            T? found = Find(info, path, layer => Entry(layer.PerEventType, eventType) is { } entry ? read(entry) : null);
            if (found is not null)
            {
                return found;
            }

            Sources[path] = shipped is null ? whenUnset : new SettingSource(SettingLayer.Default, path);
            return shipped;
        }

        private SortedSet<string> MentionedEventTypes(EffectiveSettings defaults)
        {
            var eventTypes = new SortedSet<string>(StringComparer.Ordinal);
            Collect(defaults.PerEventType);
            foreach ((SettingLayer level, SettingsLayer? values) in _layers)
            {
                // The per-type settings share their levels, so one check covers them.
                if (SettingCatalog.PerTypePreRoll.AllowedAt(level))
                {
                    Collect(values?.PerEventType);
                }
            }

            return eventTypes;

            void Collect(IReadOnlyDictionary<string, EventTypeSettings>? perType)
            {
                foreach ((string eventType, EventTypeSettings? entry) in perType ?? new Dictionary<string, EventTypeSettings>())
                {
                    if (entry is not null)
                    {
                        eventTypes.Add(eventType);
                    }
                }
            }
        }

        private T? Find<T>(SettingInfo info, string path, Func<SettingsLayer, T?> read)
            where T : struct
        {
            foreach ((SettingLayer level, SettingsLayer? values) in _layers)
            {
                if (values is not null && info.AllowedAt(level) && read(values) is T found)
                {
                    Sources[path] = new SettingSource(level, path);
                    return found;
                }
            }

            return null;
        }
    }
}
