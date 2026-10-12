using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public class SettingsResolverTests
{
    private static readonly EffectiveSettings Defaults = BuiltInDefaults.Settings;

    /// <summary>
    /// One whole-value setting: how to set it at a layer and how to read it back.
    /// <c>Set</c> gets the layer's number (1 global, 2 camera, 3 mode) and must give
    /// each layer a value that differs from the layer before, and layer 1 one that
    /// differs from the default.
    /// </summary>
    private sealed record Probe(
        SettingInfo Info,
        Func<SettingsLayer, int, SettingsLayer> Set,
        Func<EffectiveSettings, object?> Read,
        Func<int, object?> Value);

    private static readonly RecordingMode[] Modes = [RecordingMode.EventsOnly, RecordingMode.Never, RecordingMode.EventsOnly];
    private static readonly RecordedStreams[] StreamChoices = [RecordedStreams.Main, RecordedStreams.Sub, RecordedStreams.Main];
    private static readonly SlowDiskPriority[] Priorities = [SlowDiskPriority.ProtectHighQuality, SlowDiskPriority.Equal, SlowDiskPriority.ProtectHighQuality];

    private static readonly Dictionary<string, Probe> Probes = new Probe[]
    {
        new(SettingCatalog.Mode, (l, n) => l with { Mode = Modes[n - 1] }, s => s.Mode, n => Modes[n - 1]),
        new(SettingCatalog.Streams, (l, n) => l with { Streams = StreamChoices[n - 1] }, s => s.Streams, n => StreamChoices[n - 1]),
        new(SettingCatalog.Audio, (l, n) => l with { Audio = n != 2 }, s => s.Audio, n => n != 2),
        new(SettingCatalog.SegmentLength, (l, n) => l with { SegmentLength = Seconds(20 + n) }, s => s.SegmentLength, n => Seconds(20 + n)),
        new(SettingCatalog.PreRoll, (l, n) => l with { PreRoll = Seconds(20 + n) }, s => s.PreRoll, n => Seconds(20 + n)),
        new(SettingCatalog.PostRoll, (l, n) => l with { PostRoll = Seconds(30 + n) }, s => s.PostRoll, n => Seconds(30 + n)),
        new(SettingCatalog.CountedEvents, (l, n) => l with { CountedEvents = Counted(n) }, s => string.Join(',', s.CountedEvents), n => string.Join<CountedEvent>(',', Counted(n))),
        new(SettingCatalog.HoldWindow, (l, n) => l with { HoldWindow = Seconds(100 + n) }, s => s.HoldWindow, n => Seconds(100 + n)),
        new(SettingCatalog.RetentionTotalDays, (l, n) => l with { RetentionTotalDays = 40 + n }, s => s.RetentionTotalDays, n => 40 + n),
        new(SettingCatalog.RetentionTiered, (l, n) => l with { RetentionTiered = n != 2 }, s => s.RetentionTiered, n => n != 2),
        new(SettingCatalog.RetentionHighQualityDays, (l, n) => l with { RetentionHighQualityDays = 5 + n }, s => s.RetentionHighQualityDays, n => 5 + n),
        new(SettingCatalog.RetentionEventDays, (l, n) => l with { RetentionEventDays = 60 + n }, s => s.RetentionEventDays, n => 60 + n),
        new(SettingCatalog.SpaceLimitPercent, (l, n) => l with { SpaceLimitPercent = 50.5 + n }, s => s.SpaceLimitPercent, n => 50.5 + n),
        new(SettingCatalog.SpaceLimitBytes, (l, n) => l with { SpaceLimitBytes = 1_000_000_000_000L + n }, s => s.SpaceLimitBytes, n => 1_000_000_000_000L + n),
        new(SettingCatalog.WriteQueueBudgetBytes, (l, n) => l with { WriteQueueBudgetBytes = 100_000_000L + n }, s => s.WriteQueueBudgetBytes, n => 100_000_000L + n),
        new(SettingCatalog.SlowDiskPriority, (l, n) => l with { SlowDiskPriority = Priorities[n - 1] }, s => s.SlowDiskPriority, n => Priorities[n - 1]),
        new(SettingCatalog.LockedShareWarningPercent, (l, n) => l with { LockedShareWarningPercent = 30.0 + n }, s => s.LockedShareWarningPercent, n => 30.0 + n),
        new(SettingCatalog.MainSilenceTimeout, (l, n) => l with { MainSilenceTimeout = Seconds(40 + n) }, s => s.MainSilenceTimeout, n => Seconds(40 + n)),
        new(SettingCatalog.SubSilenceTimeout, (l, n) => l with { SubSilenceTimeout = Seconds(50 + n) }, s => s.SubSilenceTimeout, n => Seconds(50 + n)),
        new(SettingCatalog.LogRules, (l, n) => l with { LogRules = Rules(n) }, s => string.Join(',', s.LogRules), n => string.Join<LogRuleSetting>(',', Rules(n))),
        new(SettingCatalog.EnabledAlertRules, (l, n) => l with { EnabledAlertRules = AlertRules(n) }, s => s.EnabledAlertRules is null ? null : string.Join(',', s.EnabledAlertRules), n => string.Join(',', AlertRules(n))),
        new(SettingCatalog.Jurisdiction, (l, n) => l with { Jurisdiction = $"preset-{n}" }, s => s.Jurisdiction, n => $"preset-{n}"),
        new(SettingCatalog.UnknownFaceDays, (l, n) => l with { UnknownFaceRetention = Faces(n) }, s => s.UnknownFaceRetention, n => Faces(n)),
    }.ToDictionary(probe => probe.Info.Path, StringComparer.Ordinal);

    public static TheoryData<string, bool, bool, bool> EveryLayerCombination
    {
        get
        {
            var data = new TheoryData<string, bool, bool, bool>();
            foreach (string path in Probes.Keys)
            {
                for (int mask = 0; mask < 8; mask++)
                {
                    data.Add(path, (mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(EveryLayerCombination))]
    public void The_latest_layer_that_may_set_a_setting_wins(string path, bool inGlobal, bool inCamera, bool inMode)
    {
        Probe probe = Probes[path];
        SettingsLayer global = inGlobal ? probe.Set(SettingsLayer.Empty, 1) : SettingsLayer.Empty;
        SettingsLayer? camera = inCamera ? probe.Set(SettingsLayer.Empty, 2) : null;
        SettingsLayer? mode = inMode ? probe.Set(SettingsLayer.Empty, 3) : null;

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, global, camera, mode);

        // A value at a layer the setting does not belong to is ignored, not applied.
        SettingLayer winner =
            inMode && probe.Info.AllowedAt(SettingLayer.Mode) ? SettingLayer.Mode
            : inCamera && probe.Info.AllowedAt(SettingLayer.Camera) ? SettingLayer.Camera
            : inGlobal && probe.Info.AllowedAt(SettingLayer.Global) ? SettingLayer.Global
            : SettingLayer.Default;
        object? expected = winner == SettingLayer.Default ? probe.Read(Defaults) : probe.Value((int)winner);

        Assert.Equal(expected, probe.Read(resolved.Settings));
        Assert.Equal(new SettingSource(winner, path), resolved.Sources[path]);
    }

    [Fact]
    public void The_probes_cover_every_setting_that_is_not_per_event_type()
    {
        IEnumerable<string> expected = SettingCatalog.All
            .Select(info => info.Path)
            .Where(path => !path.Contains(SettingPaths.EventTypePlaceholder, StringComparison.Ordinal));

        Assert.Equal(expected.Order(StringComparer.Ordinal), Probes.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_probe_sets_a_first_value_that_differs_from_the_default()
    {
        Assert.All(Probes.Values, probe => Assert.NotEqual(probe.Read(Defaults), probe.Value(1)));
    }

    [Fact]
    public void The_built_in_defaults_are_the_table_the_owner_accepted()
    {
        EffectiveSettings d = BuiltInDefaults.Settings;

        Assert.Equal(RecordingMode.Always, d.Mode);
        Assert.Equal(RecordedStreams.Both, d.Streams);
        Assert.Equal(90, d.SpaceLimitPercent);
        Assert.Null(d.SpaceLimitBytes);
        Assert.Equal(30, d.RetentionTotalDays);
        Assert.False(d.RetentionTiered);
        Assert.Equal(14, d.RetentionHighQualityDays);
        Assert.Null(d.RetentionEventDays);
        Assert.Equal(30, d.EventRetentionDays);
        Assert.Equal(Seconds(5), d.PreRoll);
        Assert.Equal(Seconds(10), d.PostRoll);
        Assert.False(d.Audio);
        Assert.Equal(Seconds(60), d.SegmentLength);
        Assert.Equal(SlowDiskPriority.ProtectLowQuality, d.SlowDiskPriority);
        Assert.Null(d.WriteQueueBudgetBytes);
        Assert.Equal(20, d.LockedShareWarningPercent);
        Assert.Equal([new CountedEvent(EventSource.OnvifProfileM), new CountedEvent(EventSource.ServerAnalytics)], d.CountedEvents);
        Assert.Equal("none", d.Jurisdiction);
        Assert.Equal(UnknownFaceRetention.OfDays(14), d.UnknownFaceRetention);
        Assert.Null(d.EnabledAlertRules);
        Assert.Empty(d.PerEventType);
        Assert.Empty(d.LogRules);

        // Not in the accepted table: the media host's own silence timeout.
        Assert.Equal(Seconds(20), d.MainSilenceTimeout);
        Assert.Equal(Seconds(20), d.SubSilenceTimeout);
    }

    [Fact]
    public void By_default_detections_count_as_events_and_plain_motion_does_not()
    {
        EffectiveSettings d = BuiltInDefaults.Settings;

        Assert.True(d.Counts(EventSource.OnvifProfileM, "person"));
        Assert.True(d.Counts(EventSource.ServerAnalytics, "plate"));
        Assert.True(d.Counts(EventSource.ServerAnalytics, null));
        Assert.False(d.Counts(EventSource.OnvifProfileT, "motion"));
        Assert.False(d.Counts(EventSource.OnvifProfileT, "tamper"));
        Assert.False(d.Counts(EventSource.ServerMotion, "motion"));
    }

    [Fact]
    public void A_counted_entry_with_a_kind_counts_that_kind_of_that_source_only()
    {
        var camera = new SettingsLayer
        {
            CountedEvents = [new CountedEvent(EventSource.OnvifProfileT, "tamper"), new CountedEvent(EventSource.ServerMotion)],
        };

        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera).Settings;

        Assert.True(settings.Counts(EventSource.OnvifProfileT, "tamper"));
        Assert.False(settings.Counts(EventSource.OnvifProfileT, "motion"));
        Assert.False(settings.Counts(EventSource.OnvifProfileT, "Tamper"));
        Assert.False(settings.Counts(EventSource.OnvifProfileM, "tamper"));
        Assert.True(settings.Counts(EventSource.ServerMotion, "motion"));

        // The camera's list replaced the inherited one as a whole.
        Assert.False(settings.Counts(EventSource.ServerAnalytics, "person"));
    }

    [Fact]
    public void Event_footage_is_kept_for_the_total_age_unless_it_has_its_own_number()
    {
        var global = new SettingsLayer { RetentionTotalDays = 20 };
        var camera = new SettingsLayer { RetentionEventDays = 90 };

        Assert.Equal(20, SettingsResolver.Resolve(Defaults, global).Settings.EventRetentionDays);
        Assert.Equal(90, SettingsResolver.Resolve(Defaults, global, camera).Settings.EventRetentionDays);
    }

    [Fact]
    public void The_main_stream_is_kept_for_the_high_quality_days_only_when_the_feature_is_on()
    {
        var global = new SettingsLayer { RetentionTotalDays = 30, RetentionHighQualityDays = 7 };
        var camera = new SettingsLayer { RetentionTiered = true };

        Assert.Equal(30, SettingsResolver.Resolve(Defaults, global).Settings.MainRetentionDays);
        Assert.Equal(7, SettingsResolver.Resolve(Defaults, global, camera).Settings.MainRetentionDays);
    }

    [Fact]
    public void A_mode_changes_the_recording_mode_and_the_active_alert_rules_and_nothing_else()
    {
        var camera = new SettingsLayer { RetentionTotalDays = 20, PreRoll = Seconds(7) };
        var away = new SettingsLayer
        {
            Mode = RecordingMode.EventsOnly,
            EnabledAlertRules = ["gate-person"],
            RetentionTotalDays = 1,
            RetentionEventDays = 1,
            PreRoll = Seconds(1),
            Audio = true,
        };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera, away);

        Assert.Equal(RecordingMode.EventsOnly, resolved.Settings.Mode);
        Assert.True(resolved.Settings.AlertRuleEnabled("gate-person"));
        Assert.False(resolved.Settings.AlertRuleEnabled("yard-vehicle"));
        Assert.Equal(20, resolved.Settings.RetentionTotalDays);
        Assert.Null(resolved.Settings.RetentionEventDays);
        Assert.Equal(Seconds(7), resolved.Settings.PreRoll);
        Assert.False(resolved.Settings.Audio);
    }

    [Fact]
    public void Without_a_mode_that_restricts_them_every_alert_rule_is_active()
    {
        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, null, SettingsLayer.Empty).Settings;

        Assert.Null(settings.EnabledAlertRules);
        Assert.True(settings.AlertRuleEnabled("anything"));
    }

    [Fact]
    public void With_empty_layers_every_setting_is_the_default_and_says_so()
    {
        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty);

        Assert.All(Probes.Values, probe => Assert.Equal(probe.Read(Defaults), probe.Read(resolved.Settings)));
        Assert.Equal(Probes.Count, resolved.Sources.Count);
        Assert.All(resolved.Sources, source => Assert.Equal(new SettingSource(SettingLayer.Default, source.Key), source.Value));
    }

    [Fact]
    public void The_sources_cannot_be_changed_by_whoever_receives_them()
    {
        var camera = new SettingsLayer { PerEventType = PerType("person", new EventTypeSettings(PostRoll: Seconds(60))) };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera);

        Assert.IsNotType<Dictionary<string, SettingSource>>(resolved.Sources);
        var asCollection = Assert.IsAssignableFrom<ICollection<KeyValuePair<string, SettingSource>>>(resolved.Sources);
        Assert.True(asCollection.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => asCollection.Clear());
    }

    [Fact]
    public void Settings_in_different_layers_resolve_independently()
    {
        var global = new SettingsLayer { Mode = RecordingMode.EventsOnly, PreRoll = Seconds(5), RetentionTotalDays = 7 };
        var camera = new SettingsLayer { PreRoll = Seconds(15), Audio = true };
        var mode = new SettingsLayer { Mode = RecordingMode.Never };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, global, camera, mode);

        Assert.Equal(RecordingMode.Never, resolved.Settings.Mode);
        Assert.Equal(Seconds(15), resolved.Settings.PreRoll);
        Assert.True(resolved.Settings.Audio);
        Assert.Equal(7, resolved.Settings.RetentionTotalDays);
        Assert.Equal(Defaults.PostRoll, resolved.Settings.PostRoll);
        Assert.Equal(SettingLayer.Mode, resolved.Sources[SettingPaths.Mode].Layer);
        Assert.Equal(SettingLayer.Camera, resolved.Sources[SettingPaths.PreRoll].Layer);
        Assert.Equal(SettingLayer.Camera, resolved.Sources[SettingPaths.Audio].Layer);
        Assert.Equal(SettingLayer.Global, resolved.Sources[SettingPaths.RetentionTotalDays].Layer);
        Assert.Equal(SettingLayer.Default, resolved.Sources[SettingPaths.PostRoll].Layer);
    }

    [Fact]
    public void A_per_type_value_in_an_earlier_layer_beats_the_general_value_of_a_later_layer()
    {
        var global = new SettingsLayer { PerEventType = PerType("person", new EventTypeSettings(PostRoll: Seconds(60))) };
        var camera = new SettingsLayer { PostRoll = Seconds(30) };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, global, camera);

        Assert.Equal(Seconds(60), resolved.Settings.PostRollFor("person"));
        Assert.Equal(Seconds(30), resolved.Settings.PostRollFor("vehicle"));
        Assert.Equal(
            new SettingSource(SettingLayer.Global, SettingPaths.PostRollFor("person")),
            resolved.Sources[SettingPaths.PostRollFor("person")]);
    }

    [Fact]
    public void A_per_type_value_that_no_layer_sets_falls_back_to_the_general_value_and_names_its_source()
    {
        var global = new SettingsLayer { PerEventType = PerType("person", new EventTypeSettings(PostRoll: Seconds(60))) };
        var camera = new SettingsLayer { PreRoll = Seconds(15) };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, global, camera);

        Assert.Equal(Seconds(15), resolved.Settings.PreRollFor("person"));
        Assert.Equal(
            new SettingSource(SettingLayer.Camera, SettingPaths.PreRoll),
            resolved.Sources[SettingPaths.PreRollFor("person")]);
    }

    [Theory]
    [InlineData(false, false, false, 0)]
    [InlineData(true, false, false, 1)]
    [InlineData(false, true, false, 2)]
    [InlineData(true, true, false, 2)]
    [InlineData(false, false, true, 0)]
    [InlineData(true, false, true, 1)]
    [InlineData(true, true, true, 2)]
    public void Per_type_values_resolve_through_the_layers_per_type(bool inGlobal, bool inCamera, bool inMode, int winner)
    {
        static SettingsLayer Layer(int n) => new()
        {
            PerEventType = PerType("person", new EventTypeSettings(Seconds(20 + n), Seconds(30 + n))),
        };

        ResolvedSettings resolved = SettingsResolver.Resolve(
            Defaults,
            inGlobal ? Layer(1) : SettingsLayer.Empty,
            inCamera ? Layer(2) : null,
            inMode ? Layer(3) : null);

        // Per-type values have no mode level, so the mode layer's are ignored.
        EffectiveSettings settings = resolved.Settings;
        if (winner == 0)
        {
            Assert.Empty(settings.PerEventType);
            Assert.Equal(Defaults.PreRoll, settings.PreRollFor("person"));
            Assert.Equal(Defaults.PostRoll, settings.PostRollFor("person"));
            Assert.DoesNotContain(SettingPaths.PreRollFor("person"), resolved.Sources.Keys);
            return;
        }

        var layer = (SettingLayer)winner;
        Assert.Equal(Seconds(20 + winner), settings.PreRollFor("person"));
        Assert.Equal(Seconds(30 + winner), settings.PostRollFor("person"));
        Assert.Equal(new SettingSource(layer, SettingPaths.PreRollFor("person")), resolved.Sources[SettingPaths.PreRollFor("person")]);
        Assert.Equal(new SettingSource(layer, SettingPaths.PostRollFor("person")), resolved.Sources[SettingPaths.PostRollFor("person")]);
    }

    [Fact]
    public void The_values_of_one_event_type_merge_across_layers_value_by_value()
    {
        var global = new SettingsLayer { PerEventType = PerType("person", new EventTypeSettings(PreRoll: Seconds(20))) };
        var camera = new SettingsLayer { PerEventType = PerType("person", new EventTypeSettings(PostRoll: Seconds(60))) };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, global, camera);

        Assert.Equal(new EventTypeSettings(Seconds(20), Seconds(60)), resolved.Settings.PerEventType["person"]);
        Assert.Equal(SettingLayer.Global, resolved.Sources[SettingPaths.PreRollFor("person")].Layer);
        Assert.Equal(SettingLayer.Camera, resolved.Sources[SettingPaths.PostRollFor("person")].Layer);
    }

    [Fact]
    public void Per_type_values_in_the_defaults_take_part_as_the_first_layer()
    {
        EffectiveSettings defaults = Defaults with { PerEventType = PerType("person", new EventTypeSettings(PreRoll: Seconds(3))) };
        var camera = new SettingsLayer { PerEventType = PerType("vehicle", new EventTypeSettings(PreRoll: Seconds(4))) };

        ResolvedSettings resolved = SettingsResolver.Resolve(defaults, SettingsLayer.Empty, camera);

        Assert.Equal(Seconds(3), resolved.Settings.PreRollFor("person"));
        Assert.Equal(Seconds(4), resolved.Settings.PreRollFor("vehicle"));
        Assert.Equal(SettingLayer.Default, resolved.Sources[SettingPaths.PreRollFor("person")].Layer);
        Assert.Equal(SettingLayer.Camera, resolved.Sources[SettingPaths.PreRollFor("vehicle")].Layer);
    }

    [Fact]
    public void Broken_per_type_entries_are_skipped_without_throwing()
    {
        var global = new SettingsLayer
        {
            PerEventType = new Dictionary<string, EventTypeSettings>
            {
                ["person"] = null!,
                ["vehicle"] = new EventTypeSettings(PreRoll: Seconds(7)),
            },
        };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, global);

        Assert.Equal(["vehicle"], resolved.Settings.PerEventType.Keys);
        Assert.Equal(Seconds(7), resolved.Settings.PreRollFor("vehicle"));
    }

    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);

    private static CountedEvent[] Counted(int n) => n switch
    {
        1 => [new CountedEvent(EventSource.ServerMotion)],
        2 => [new CountedEvent(EventSource.OnvifProfileM, "person"), new CountedEvent(EventSource.OnvifProfileT, "tamper")],
        _ => [],
    };

    private static LogRuleSetting[] Rules(int n) => [new LogRuleSetting((LogSeverity)n, CategoryPrefix: "Bullseye.Media")];

    private static string[] AlertRules(int n) => [$"rule-{n}"];

    private static UnknownFaceRetention Faces(int n) => n == 2 ? UnknownFaceRetention.Indefinite : UnknownFaceRetention.OfDays(n);

    private static Dictionary<string, EventTypeSettings> PerType(string eventType, EventTypeSettings settings) =>
        new(StringComparer.Ordinal) { [eventType] = settings };
}
