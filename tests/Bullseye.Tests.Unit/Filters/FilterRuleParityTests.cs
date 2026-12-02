using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Bullseye.Media.Retention;
using Bullseye.Tests.Unit.ControlHost;
using Bullseye.Tests.Unit.Retention;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using static Bullseye.Tests.Unit.Filters.FilterParityTests;
using DomainFootage = Bullseye.Control.Domain.Events.EventFootage;
using DomainSet = Bullseye.Control.Domain.Events.EventFootageSet;
using MediaCamera = Bullseye.Media.Host.EventFootageCamera;
using MediaSet = Bullseye.Media.Host.EventFootageSet;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// A project decision, the rules copy's gate: a fixture day goes through today's alert rules and, on a second host set up alike, through the rules on filters
/// that the rules copy made from them, read as each event arrives. The same segments are kept, camera by camera, in the days mode and the
/// share mode, and the same events are urgent. Every event whose alert footage differs is listed here with its reason.
/// </summary>
public sealed class FilterRuleParityTests(ITestOutputHelper output)
{
    private static readonly string[] Cameras = ["gate", "yard"];

    [Fact]
    public async Task The_same_segments_are_kept_and_the_same_events_are_urgent_on_the_filters_rules_as_today()
    {
        Day today = await Day.RunAsync(RulePath.AlertRules);
        Day rules = await Day.RunAsync(RulePath.FilterRules);
        try
        {
            // The two hosts walked the same day: the same events, each starting at the same moment of the day.
            Assert.Equal(today.Offsets.OrderBy(pair => pair.Key, StringComparer.Ordinal), rules.Offsets.OrderBy(pair => pair.Key, StringComparer.Ordinal));

            // Priority: the same events are urgent (today, a match of an urgent rule; after, an urgent priority rule's filter passed it). The
            // porch person too: an admin's mute of the (urgent) Porch was live, and a mute is notifications only, for everyone, admins included
            //, so the filter's rules stay on.
            Assert.Equal(["gate person", "porch person"], today.Urgent);
            Assert.Equal(["gate person", "porch person"], rules.Urgent);
            output.WriteLine($"urgent today: {string.Join(", ", today.Urgent)}; on the rules: {string.Join(", ", rules.Urgent)}");

            // The alert flag of each event's footage: the differences are exactly the listed ones.
            string[] listed =
            [
                // Today every object grouped into an alert review item (30 s apart or less) keeps alert footage, one no rule matched too: the
                // person walking by while the Gate's person came in. On the filters' rules only the events a keeping filter passed do: the
                // rule of the switchover (only matched events keep alert footage); it changes no kept segment, as below.
                "passer-by beside the gate person (the review item's spread)",
            ];
            string[] differ = [.. today.Alert.Keys.Where(name => today.Alert[name] != rules.Alert[name]).Order(StringComparer.Ordinal)];
            Assert.Equal(listed.Select(line => line[..line.IndexOf(" (", StringComparison.Ordinal)]).Order(StringComparer.Ordinal), differ);
            Assert.All(differ, name => Assert.True(today.Alert[name] && !rules.Alert[name], name));
            foreach (string name in today.Alert.Keys.Order(StringComparer.Ordinal))
            {
                output.WriteLine($"{name}: alert footage today {today.Alert[name]}, on the rules {rules.Alert[name]}");
            }

            // Kept segments, camera by camera, in both modes. Since a project decision an alert range is read as a counted event's, nothing more, so the
            // listed differences keep the same segments.
            foreach ((string mode, RetentionPolicy policy, DateTimeOffset at) in Modes(today))
            {
                RetentionPlan before = Plan(today, policy, at);
                RetentionPlan after = Plan(rules, policy, at);
                foreach (string camera in Cameras)
                {
                    SegmentId[] goneBefore = [.. before.Deletions.Where(deletion => deletion.Segment.CameraId == camera).Select(deletion => deletion.Segment)];
                    SegmentId[] goneAfter = [.. after.Deletions.Where(deletion => deletion.Segment.CameraId == camera).Select(deletion => deletion.Segment)];
                    Assert.Equal(goneBefore, goneAfter);
                    int kept = Segments(today).Count(segment => segment.Id.CameraId == camera) - goneBefore.Length;
                    output.WriteLine($"{mode}, {camera}: {kept} segments kept on both, {goneBefore.Length} deleted on both");
                }

                // The day reaches the modes: event footage is kept where regular footage of the same age goes.
                Assert.NotEmpty(before.Deletions);
                Assert.Contains(before.Deletions, deletion => deletion.Class == FootageClass.Regular);
                Assert.Contains(Segments(today), segment => segment.Id.Stream == StreamRole.Main && !before.Deletions.Any(deletion => deletion.Segment == segment.Id)
                    && today.Set.Cameras.Any(camera => camera.CameraId == segment.Id.CameraId && camera.Ranges.Any(range => range.Start <= segment.Id.StartUtc + segment.Duration && range.End >= segment.Id.StartUtc)));
            }
        }
        finally
        {
            await today.DisposeAsync();
            await rules.DisposeAsync();
        }
    }

    /// <summary>The days mode 20 days on (regular main footage is gone after 14, event footage stays 30), and a share of the space under a limit.</summary>
    private static IEnumerable<(string Mode, RetentionPolicy Policy, DateTimeOffset At)> Modes(Day day)
    {
        yield return ("days", Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera)), day.Now.AddDays(20));
        long stored = Segments(day).Sum(segment => segment.SizeBytes);
        yield return ("share", Footage.Policy(Footage.Camera with { EventMode = EventFootageMode.Share }, stored / 2), day.Now);
    }

    private static RetentionPlan Plan(Day day, RetentionPolicy policy, DateTimeOffset at) =>
        RetentionPlanner.Plan(Footage.Snapshot(Segments(day), MediaEvents(day.Set)), policy, at);

    /// <summary>One-minute segments of both streams of both cameras, from before the day's first event to its end.</summary>
    private static IEnumerable<RecordedSegment> Segments(Day day)
    {
        DateTimeOffset from = day.Start.AddMinutes(-30);
        for (DateTimeOffset at = from; at < day.Now; at += Footage.Minute)
        {
            foreach (string camera in Cameras)
            {
                yield return Footage.Segment(camera, StreamRole.Main, at);
                yield return Footage.Segment(camera, StreamRole.Sub, at);
            }
        }
    }

    /// <summary>The set as the media core reads it, through its own wire form.</summary>
    private static IReadOnlyList<RecordedEvent> MediaEvents(DomainSet set)
    {
        static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();
        MediaCamera[] cameras =
        [
            .. set.Cameras.Select(camera => new MediaCamera(
                camera.CameraId,
                [.. camera.Ranges.Select(range => Ms(range.Start))],
                [.. camera.Ranges.Select(range => Ms(range.End))],
                camera.OpenFrom is { } open ? Ms(open) : null,
                [.. camera.AlertRanges.Select(range => Ms(range.Start))],
                [.. camera.AlertRanges.Select(range => Ms(range.End))],
                camera.AlertOpenFrom is { } alertOpen ? Ms(alertOpen) : null)),
        ];
        MediaSet media = MediaSet.Create([1], cameras, out string? problem) ?? throw new InvalidOperationException(problem);
        return media.Events;
    }

    /// <summary>One host's fixture day, and what it made of it.</summary>
    private sealed class Day : IAsyncDisposable
    {
        private Day(Parity parity) => Parity = parity;

        public Parity Parity { get; }

        public DateTimeOffset Start { get; private set; }

        public DateTimeOffset Now { get; private set; }

        /// <summary>Each event's name in the day, by its id.</summary>
        public Dictionary<string, string> Names { get; } = new(StringComparer.Ordinal);

        /// <summary>Whether each named event's footage is alert footage on this host's path.</summary>
        public Dictionary<string, bool> Alert { get; } = new(StringComparer.Ordinal);

        /// <summary>The named events that are urgent on this host's path.</summary>
        public SortedSet<string> Urgent { get; } = new(StringComparer.Ordinal);

        /// <summary>When each named event started, from the start of the day.</summary>
        public Dictionary<string, TimeSpan> Offsets { get; } = new(StringComparer.Ordinal);

        public DomainSet Set { get; private set; } = new([], false);

        public static async Task<Day> RunAsync(RulePath path)
        {
            var day = new Day(await Parity.StartAsync(path));
            await day.WalkAsync(path);
            return day;
        }

        public ValueTask DisposeAsync() => Parity.DisposeAsync();

        private T Get<T>()
            where T : notnull => Parity.Walk.Host.Services.GetRequiredService<T>();

        private async Task WalkAsync(RulePath path)
        {
            // The rules: the Gate and the Porch urgent, the Drive's left normal, a rule for any car that does not push, an urgent one switched off.
            Parity.Walk.EditRule(AlertWalk.GateZone, rule => rule with { Urgency = NoticeLevel.Critical });
            Parity.Walk.EditRule(AlertWalk.PorchZone, rule => rule with { Urgency = NoticeLevel.Critical });
            Parity.Add("Any car", RuleConditions.Any with { Labels = Pick.Only("vehicle") }, RuleTrigger.Enters);
            Rule off = Parity.Add("Off", RuleConditions.Any, RuleTrigger.Enters, enabled: false);
            Get<ControlDatabase>().Write((connection, transaction) =>
            {
                Get<AlertRuleStore>().Update(connection, transaction, off with { Urgency = NoticeLevel.Critical });
                return 0;
            });
            AlertWalk.AddCamera(Parity.Walk.Host, "yard", "Yard");
            Parity.Backfill();
            // An admin muted the Porch's rule for a day: their notices are held; the filter's rules stay on (a mute is notifications only).
            // An admin muted the Porch's rule for a day: their notices are held today; on the filters' rules, its rules are off until then.
            DateTimeOffset now = Parity.Walk.Host.Time.GetUtcNow();
            Rule porch = Parity.Rule(AlertWalk.PorchZone);
            Execute($"""
                INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('f4-admin', 'f4-admin', 'f4-admin', 'x', 'admin', 0);
                INSERT INTO rule_mutes (user_id, rule_id, until_ms) VALUES ('f4-admin', '{porch.Id}', {now.AddDays(1).ToUnixTimeMilliseconds()});
                """);

            // The migration as it runs on the box at the update, over the rules the box has then (the host ran it at its start, before the
            // rules above were added).
            Get<SubscriptionMigration>().Run();
            Execute($"DELETE FROM filter_rules; DELETE FROM meta WHERE key = '{FilterRuleMigration.DoneKey}';");
            Assert.NotNull(Get<FilterRuleMigration>().Run());

            Start = Parity.Walk.Host.Time.GetUtcNow();

            // A person walks into the Gate (urgent); a passer-by outside every zone at the same moment shares the review item.
            var gatePerson = new Walker(Parity, 1);
            var passerBy = new Walker(Parity, 2);
            await passerBy.ConfirmAsync(0.5f, 0.3f, []);
            DateTimeOffset inGate = await gatePerson.WalkInAsync(AlertWalk.GateZone);
            await passerBy.MoveAsync(0.6f, 0.3f, []);
            await gatePerson.EndAsync(new Visit(AlertWalk.GateZone, inGate, Parity.Walk.Host.Time.GetUtcNow()));
            await passerBy.EndAsync();
            Name(gatePerson, "gate person");
            Name(passerBy, "passer-by beside the gate person");
            Apart();

            // A car parked in the Drive (it never entered moving: no rule), then a car that drives in (the Drive's and "Any car").
            var parked = new Walker(Parity, 3, "vehicle");
            DateTimeOffset since = Parity.Walk.Host.Time.GetUtcNow();
            await parked.ConfirmAsync(0.5f, 0.7f, [AlertWalk.DriveZone], new Visit(AlertWalk.DriveZone, since));
            await parked.StandAsync(ptzAway: false, new Visit(AlertWalk.DriveZone, since));
            await parked.EndAsync(new Visit(AlertWalk.DriveZone, since, Parity.Walk.Host.Time.GetUtcNow()));
            Name(parked, "parked car");
            Apart();
            var car = new Walker(Parity, 4, "vehicle");
            DateTimeOffset driveIn = await car.WalkInAsync(AlertWalk.DriveZone);
            await car.EndAsync(new Visit(AlertWalk.DriveZone, driveIn, Parity.Walk.Host.Time.GetUtcNow()));
            Name(car, "car into the drive");
            Apart();

            // A person into the Porch, whose rule an admin muted; a person alone outside every zone.
            var porchPerson = new Walker(Parity, 5);
            DateTimeOffset inPorch = await porchPerson.WalkInAsync(AlertWalk.PorchZone);
            await porchPerson.EndAsync(new Visit(AlertWalk.PorchZone, inPorch, Parity.Walk.Host.Time.GetUtcNow()));
            Name(porchPerson, "porch person");
            Apart();
            var alone = new Walker(Parity, 6);
            await alone.ConfirmAsync(0.5f, 0.3f, []);
            await alone.MoveAsync(0.6f, 0.3f, []);
            await alone.EndAsync();
            Name(alone, "person outside the zones");
            Apart();

            // The cameras' own events, each ended after ten seconds: the gate's tamper and motion, the yard's tamper and its person.
            foreach ((string source, string kind, string camera) in new[]
            {
                (CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate"), (CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate"),
                (CameraEventSources.ProfileT, CameraEventKinds.Tamper, "yard"), (CameraEventSources.ProfileM, CameraEventKinds.Person, "yard"),
            })
            {
                BoxEvent e = Parity.Raise(source, kind, camera);
                Get<IEventBus>().Publish(new EventChange(e, EventPhase.Started));
                Parity.Walk.Host.Time.Advance(TimeSpan.FromSeconds(10));
                Parity.Walk.Host.Events.Update(e with { EndUtc = Parity.Walk.Host.Time.GetUtcNow() });
                Names[e.Id] = $"{camera} {kind}";
                Apart();
            }

            Now = Parity.Walk.Host.Time.GetUtcNow();
            await SettleAsync();
            Read(path);
        }

        /// <summary>Over a minute apart, so that two scenes never share a review item (<c>ReviewGrouping.Join</c>).</summary>
        private void Apart() => Parity.Walk.Host.Time.Advance(TimeSpan.FromMinutes(2));

        private void Name(Walker walker, string name) => Names[walker.Event().Id] = name;

        /// <summary>Waits until the reader has checked every change so far (its own queue on the bus).</summary>
        private async Task SettleAsync()
        {
            EventRules rules = Get<EventRules>();
            if (rules.Path != RulePath.FilterRules)
            {
                return;
            }

            var marker = new BoxEvent("f4-marker", "test_marker", "marker", null, EventSeverity.Info, Now, null, "-", new Dictionary<string, string>());
            Get<IEventBus>().Publish(new EventChange(marker, EventPhase.Started));
            DateTime limit = DateTime.UtcNow.AddSeconds(10);
            while (rules.LastNoted != marker.Id)
            {
                Assert.True(DateTime.UtcNow < limit, "The reader did not take the changes.");
                await Task.Delay(10);
            }
        }

        private void Read(RulePath path)
        {
            EventRules rules = Get<EventRules>();
            SettingsStore settings = Get<SettingsStore>();
            var counted = new HashSet<(string Source, string? Kind)>();
            foreach (string camera in Cameras)
            {
                foreach (CountedEvent entry in settings.CountedBefore.For(camera))
                {
                    counted.Add((EventSourceNames.Name(entry.Source), entry.Kind));
                }
            }

            // As the media link builds the set (MediaLink.BuildEventFootage): the log's rows, their alert footage from the path. The ids are read on
            // both paths here, to name the events; the link reads them only on the filters' rules.
            IReadOnlyList<EventFootageRow> rows = rules.Keeping(Get<EventStore>().FootageRows(null, counted, withIds: true));
            Set = DomainFootage.Protect(rows, id => settings.Resolve(id).Settings, Cameras.ToHashSet(StringComparer.Ordinal), Now,
                keeps: row => settings.CountedBefore.Counts(row.CameraId, row.Source, row.Kind));
            foreach (EventFootageRow row in rows.Where(row => Names.ContainsKey(row.EventId!)))
            {
                Alert[Names[row.EventId!]] = row.Alert;
            }

            foreach (string name in Names.Values.Where(name => !Alert.ContainsKey(name)))
            {
                Alert[name] = false;
            }

            AlertMatchStore matches = Get<AlertMatchStore>();
            foreach ((string id, string name) in Names)
            {
                Offsets[name] = Parity.Walk.Host.Events.Find(id)!.StartUtc - Start;
                bool urgent = path == RulePath.AlertRules
                    ? matches.ForEvent(id).Any(row => row.Urgency == "critical")
                    : rules.Of(id).Urgency == NoticeLevel.Critical;
                if (urgent)
                {
                    Urgent.Add(name);
                }
            }
        }

        private void Execute(string sql) => Get<ControlDatabase>().Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command.ExecuteNonQuery();
        });
    }
}
