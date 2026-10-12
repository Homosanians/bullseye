using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public class SettingsResolverTests
{
    private static readonly EffectiveSettings Defaults = BuiltInDefaults.Settings;

    /// <summary>
    /// One whole-value setting: how to set it at a layer and how to read it back.
    /// <c>Set</c> gets the layer's number (1 global, 2 camera, 3 mode) and must give
    /// each layer a value that differs from the default and from the layer before.
    /// </summary>
    private sealed record Probe(
        SettingInfo Info,
        Func<SettingsLayer, int, SettingsLayer> Set,
        Func<EffectiveSettings, object?> Read,
        Func<int, object?> Value);

    private static readonly RecordingMode[] Modes = [RecordingMode.EventsOnly, RecordingMode.Never, RecordingMode.EventsOnly];
    private static readonly RecordedStreams[] StreamChoices = [RecordedStreams.Main, RecordedStreams.Sub, RecordedStreams.Main];

    private static readonly Dictionary<string, Probe> Probes = new Probe[]
    {
        new(SettingCatalog.Mode, (l, n) => l with { Mode = Modes[n - 1] }, s => s.Mode, n => Modes[n - 1]),
        new(SettingCatalog.Schedule, (l, n) => l with { Schedule = Grid(n) }, s => s.Schedule, n => Grid(n)),
        new(SettingCatalog.Streams, (l, n) => l with { Streams = StreamChoices[n - 1] }, s => s.Streams, n => StreamChoices[n - 1]),
        new(SettingCatalog.Audio, (l, n) => l with { Audio = n != 2 }, s => s.Audio, n => n != 2),
        new(SettingCatalog.SegmentLength, (l, n) => l with { SegmentLength = Seconds(20 + n) }, s => s.SegmentLength, n => Seconds(20 + n)),
        new(SettingCatalog.PreRoll, (l, n) => l with { PreRoll = Seconds(20 + n) }, s => s.PreRoll, n => Seconds(20 + n)),
        new(SettingCatalog.PostRoll, (l, n) => l with { PostRoll = Seconds(30 + n) }, s => s.PostRoll, n => Seconds(30 + n)),
        new(SettingCatalog.CountedEvents, (l, n) => l with { CountedEvents = Counted(n) }, s => string.Join(',', s.CountedEvents), n => string.Join(',', Counted(n))),
        new(SettingCatalog.HoldWindow, (l, n) => l with { HoldWindow = Seconds(100 + n) }, s => s.HoldWindow, n => Seconds(100 + n)),
        new(SettingCatalog.RetentionMain, (l, n) => l with { RetentionMainDays = 40 + n }, s => s.RetentionMainDays, n => 40 + n),
        new(SettingCatalog.RetentionSub, (l, n) => l with { RetentionSubDays = 50 + n }, s => s.RetentionSubDays, n => 50 + n),
        new(SettingCatalog.CameraShare, (l, n) => l with { CameraSharePercent = 5 + n }, s => s.CameraSharePercent, n => 5 + n),
        new(SettingCatalog.EventCap, (l, n) => l with { EventCapPercent = 60 + n }, s => s.EventCapPercent, n => 60 + n),
        new(SettingCatalog.MainSilenceTimeout, (l, n) => l with { MainSilenceTimeout = Seconds(40 + n) }, s => s.MainSilenceTimeout, n => Seconds(40 + n)),
        new(SettingCatalog.SubSilenceTimeout, (l, n) => l with { SubSilenceTimeout = Seconds(50 + n) }, s => s.SubSilenceTimeout, n => Seconds(50 + n)),
        new(SettingCatalog.LogRules, (l, n) => l with { LogRules = Rules(n) }, s => string.Join(',', s.LogRules), n => string.Join(',', Rules(n))),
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
        var global = new SettingsLayer { Mode = RecordingMode.EventsOnly, PreRoll = Seconds(5), RetentionMainDays = 7 };
        var camera = new SettingsLayer { PreRoll = Seconds(15), Audio = true };
        var mode = new SettingsLayer { Mode = RecordingMode.Never };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, global, camera, mode);

        Assert.Equal(RecordingMode.Never, resolved.Settings.Mode);
        Assert.Equal(Seconds(15), resolved.Settings.PreRoll);
        Assert.True(resolved.Settings.Audio);
        Assert.Equal(7, resolved.Settings.RetentionMainDays);
        Assert.Equal(Defaults.PostRoll, resolved.Settings.PostRoll);
        Assert.Equal(SettingLayer.Mode, resolved.Sources[SettingPaths.Mode].Layer);
        Assert.Equal(SettingLayer.Camera, resolved.Sources[SettingPaths.PreRoll].Layer);
        Assert.Equal(SettingLayer.Camera, resolved.Sources[SettingPaths.Audio].Layer);
        Assert.Equal(SettingLayer.Global, resolved.Sources[SettingPaths.RetentionMain].Layer);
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
            PerEventType = PerType("person", new EventTypeSettings(Seconds(20 + n), Seconds(30 + n), 80 + n)),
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
            Assert.Null(settings.RetentionDaysFor("person"));
            Assert.DoesNotContain(SettingPaths.PreRollFor("person"), resolved.Sources.Keys);
            return;
        }

        var layer = (SettingLayer)winner;
        Assert.Equal(Seconds(20 + winner), settings.PreRollFor("person"));
        Assert.Equal(Seconds(30 + winner), settings.PostRollFor("person"));
        Assert.Equal(80 + winner, settings.RetentionDaysFor("person"));
        Assert.Equal(new SettingSource(layer, SettingPaths.PreRollFor("person")), resolved.Sources[SettingPaths.PreRollFor("person")]);
        Assert.Equal(new SettingSource(layer, SettingPaths.PostRollFor("person")), resolved.Sources[SettingPaths.PostRollFor("person")]);
        Assert.Equal(new SettingSource(layer, SettingPaths.RetentionFor("person")), resolved.Sources[SettingPaths.RetentionFor("person")]);
    }

    [Fact]
    public void The_values_of_one_event_type_merge_across_layers_value_by_value()
    {
        var global = new SettingsLayer { PerEventType = PerType("person", new EventTypeSettings(PreRoll: Seconds(20), RetentionDays: 90)) };
        var camera = new SettingsLayer { PerEventType = PerType("person", new EventTypeSettings(PostRoll: Seconds(60))) };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, global, camera);

        Assert.Equal(new EventTypeSettings(Seconds(20), Seconds(60), 90), resolved.Settings.PerEventType["person"]);
        Assert.Equal(SettingLayer.Global, resolved.Sources[SettingPaths.PreRollFor("person")].Layer);
        Assert.Equal(SettingLayer.Camera, resolved.Sources[SettingPaths.PostRollFor("person")].Layer);
        Assert.Equal(SettingLayer.Global, resolved.Sources[SettingPaths.RetentionFor("person")].Layer);
    }

    [Fact]
    public void An_event_type_without_its_own_retention_has_none_and_the_source_is_the_default()
    {
        var camera = new SettingsLayer { PerEventType = PerType("person", new EventTypeSettings(PostRoll: Seconds(60))) };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera);

        Assert.Null(resolved.Settings.RetentionDaysFor("person"));
        Assert.Equal(
            new SettingSource(SettingLayer.Default, SettingPaths.RetentionFor("person")),
            resolved.Sources[SettingPaths.RetentionFor("person")]);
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

    [Fact]
    public void A_schedule_overrides_the_mode_in_the_hours_it_fills()
    {
        RecordingMode?[] hours = new RecordingMode?[WeeklySchedule.HoursPerWeek];
        hours[0] = RecordingMode.Never; // Monday 00:00
        hours[^1] = RecordingMode.EventsOnly; // Sunday 23:00
        var camera = new SettingsLayer { Mode = RecordingMode.Always, Schedule = new WeeklySchedule(hours) };

        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera).Settings;

        Assert.Equal(RecordingMode.Never, settings.RecordingModeAt(DayOfWeek.Monday, 0));
        Assert.Equal(RecordingMode.EventsOnly, settings.RecordingModeAt(DayOfWeek.Sunday, 23));
        Assert.Equal(RecordingMode.Always, settings.RecordingModeAt(DayOfWeek.Monday, 1));
        Assert.Equal(RecordingMode.Always, settings.RecordingModeAt(DayOfWeek.Sunday, 0));
        Assert.Equal(RecordingMode.Always, settings.RecordingModeAt(DayOfWeek.Monday, 24));
    }

    [Fact]
    public void A_camera_switches_an_inherited_schedule_off_with_an_empty_grid()
    {
        var global = new SettingsLayer { Schedule = WeeklySchedule.Filled(RecordingMode.Never) };
        var camera = new SettingsLayer { Schedule = WeeklySchedule.Filled(null) };

        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, global, camera).Settings;

        Assert.Equal(Defaults.Mode, settings.RecordingModeAt(DayOfWeek.Wednesday, 12));
    }

    [Fact]
    public void An_active_modes_recording_mode_displaces_the_schedule()
    {
        var camera = new SettingsLayer { Schedule = WeeklySchedule.Filled(RecordingMode.Never) };
        var mode = new SettingsLayer { Mode = RecordingMode.Always };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera, mode);

        Assert.Null(resolved.Settings.Schedule);
        Assert.Equal(RecordingMode.Always, resolved.Settings.RecordingModeAt(DayOfWeek.Wednesday, 12));
        Assert.Equal(new SettingSource(SettingLayer.Mode, SettingPaths.Mode), resolved.Sources[SettingPaths.Schedule]);
    }

    [Fact]
    public void A_mode_that_leaves_the_recording_mode_alone_keeps_the_schedule()
    {
        var camera = new SettingsLayer { Schedule = WeeklySchedule.Filled(RecordingMode.Never) };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera, SettingsLayer.Empty);

        Assert.Equal(RecordingMode.Never, resolved.Settings.RecordingModeAt(DayOfWeek.Wednesday, 12));
        Assert.Equal(new SettingSource(SettingLayer.Camera, SettingPaths.Schedule), resolved.Sources[SettingPaths.Schedule]);
    }

    [Fact]
    public void Two_schedules_with_the_same_cells_are_equal()
    {
        Assert.Equal(WeeklySchedule.Filled(RecordingMode.Never), WeeklySchedule.Filled(RecordingMode.Never));
        Assert.Equal(WeeklySchedule.Filled(RecordingMode.Never).GetHashCode(), WeeklySchedule.Filled(RecordingMode.Never).GetHashCode());
        Assert.NotEqual(WeeklySchedule.Filled(RecordingMode.Never), WeeklySchedule.Filled(null));
    }

    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);

    private static WeeklySchedule Grid(int n) => WeeklySchedule.Filled(Modes[n - 1]);

    private static string[] Counted(int n) => n switch
    {
        1 => ["motion"],
        2 => ["person", "tamper"],
        _ => [],
    };

    private static LogRuleSetting[] Rules(int n) => [new LogRuleSetting((LogSeverity)n, CategoryPrefix: "Bullseye.Media")];

    private static Dictionary<string, EventTypeSettings> PerType(string eventType, EventTypeSettings settings) =>
        new(StringComparer.Ordinal) { [eventType] = settings };
}
