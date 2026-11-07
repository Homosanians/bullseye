using System.Security.Cryptography;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The owner's gate for F8 item 7: "everyone who got a notice still gets the same notice, and the same footage is kept". One fixture stream goes
/// through a box that still answers as <c>events.counted</c> did (the built-in rule, the counted gate, footage by the list) and, on another set up
/// alike, through the box after the camera alarms conversion (one "Camera alarms" filter, its subscriptions and keep-footage rule). Every notice
/// of before comes again, to the same user, on the same channel, in the same order, and the same event footage is protected on each camera.
/// The listed differences, which never take a notice or footage away:
/// <list type="bullet">
/// <item>a subscription to a filter other than Camera alarms (here All events) that passes a camera kind which was not ticked Alert notifies of it now;</item>
/// <item>a user's channels are one set for every camera kind (the controller's ruling: the delivery settings own channels, PR 158): a channel a
/// user had for one kind now sends for the others too;</item>
/// <item>a camera's event kept by Camera alarms' keep-footage rule is alert footage too (retention reads both alike since a project decision): the
/// alert part only grows.</item>
/// </list>
/// </summary>
public sealed class CameraAlarmsGateTests(ITestOutputHelper output)
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    [Fact]
    public async Task Everyone_who_got_a_notice_still_gets_the_same_notice_and_the_same_footage_is_kept()
    {
        await using AlertWalk before = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions, email: true, rules: RulePath.FilterRules);
        await using AlertWalk after = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions, email: true, rules: RulePath.FilterRules);
        var opened = new Dictionary<AlertWalk, BoxEvent>();
        foreach (AlertWalk walk in new[] { before, after })
        {
            Arrange(walk);
            opened[walk] = await RaiseAsync(walk, CameraEventSources.ProfileT, CameraEventKinds.Tamper, "yard", end: false);
            walk.Host.Time.Advance(TimeSpan.FromMinutes(1));
        }

        // The update: the box converts, with an event still open.
        CameraAlarmsCopy copy = new CameraAlarmsMigration(after.Host.Services.GetRequiredService<ControlDatabase>(), after.Host.Time, NullLogger.Instance).Run()!;
        output.WriteLine($"converted: {copy}");
        Assert.True(copy.Wider > 0);
        Assert.Null(before.Host.Services.GetRequiredService<CameraAlarmsState>().ConvertedAt);
        Assert.NotNull(after.Host.Services.GetRequiredService<CameraAlarmsState>().ConvertedAt);

        var footage = new Dictionary<AlertWalk, (EventFootageSet Set, DateTimeOffset Now)>();
        foreach (AlertWalk walk in new[] { before, after })
        {
            footage[walk] = await StreamAsync(walk, opened[walk]);
        }

        List<string> old = Notices(before);
        List<string> now = Notices(after);
        output.WriteLine("Before:" + Environment.NewLine + string.Join(Environment.NewLine, old));
        output.WriteLine("After:" + Environment.NewLine + string.Join(Environment.NewLine, now));

        // Nothing lost: every notice of before, in its order, among those of after.
        string[] extra = [.. now.Where(line => !old.Contains(line))];
        Assert.Equal(old, [.. now.Where(line => !extra.Contains(line))]);
        output.WriteLine("Extra:" + Environment.NewLine + string.Join(Environment.NewLine, extra));

        // The listed differences, and nothing else. Boris's All events now tells him of the yard's person and loud sound, which the yard did
        // not tick Alert (the gate's motion stays out: our detector is on there). A user's rows are one subscription now: Anna's e-mail, which
        // she had for tamper, comes for every camera alarm, and the admin, who had motion's row off, is told of the yard's motion by push, as of
        // the rest of Camera alarms.
        string[] wider = [.. extra.Where(line => line.StartsWith("boris push ", StringComparison.Ordinal))];
        Assert.Equal(
            ["boris push onvif_profile_m.person yard", "boris push onvif_profile_t.audio_alarm yard"],
            wider.Select(line => line[..line.IndexOf(" started", StringComparison.Ordinal)]));
        string[] rows = [.. extra.Except(wider).Select(line => line[..line.IndexOf(" started", StringComparison.Ordinal)])];
        Assert.Equal(["admin push onvif_profile_t.motion yard", "anna email onvif_profile_t.motion yard", "anna email onvif_profile_m.line_cross gate"], rows);

        // The stream reaches every kind of notice: none agrees by sending nothing.
        Assert.Contains(old, line => line.StartsWith("anna email onvif_profile_t.tamper", StringComparison.Ordinal));
        Assert.Contains(old, line => line.StartsWith("anna push onvif_profile_t.motion yard", StringComparison.Ordinal));
        Assert.DoesNotContain(old, line => line.StartsWith("anna push onvif_profile_t.motion gate", StringComparison.Ordinal));
        Assert.Contains(old, line => line.StartsWith("anna push onvif_profile_m.line_cross", StringComparison.Ordinal));
        // Boris left line crossing's row but has All events, which passes it: one notice, as before.
        Assert.Single(old, line => line.StartsWith("boris push onvif_profile_m.line_cross", StringComparison.Ordinal));
        Assert.DoesNotContain(old, line => line.Contains("onvif_profile_m.person gate", StringComparison.Ordinal));
        Assert.DoesNotContain(now, line => line.Contains("onvif_profile_m.person gate", StringComparison.Ordinal));
        Assert.Contains(old, line => line.Contains("alert_rule.", StringComparison.Ordinal));

        // The footage, its two parts apart, once after the cameras' own events and once at the end (our detector's person still open): the
        // event footage the same on each camera, the event open at the conversion included; the alert footage of before all still alert footage
        // after, which only grows (the listed difference); never less.
        foreach (((EventFootageSet Set, DateTimeOffset Now) kept, (EventFootageSet Set, DateTimeOffset Now) converted) in new[]
            { (footage[before], footage[after]), (Footage(before), Footage(after)) })
        {
            string[] eventsBefore = Events(kept.Set, kept.Now);
            string[] eventsAfter = Events(converted.Set, converted.Now);
            output.WriteLine($"Event footage: before {string.Join("; ", eventsBefore)}; after {string.Join("; ", eventsAfter)}");
            output.WriteLine($"Alert footage: before {string.Join("; ", Alerts(kept.Set, kept.Now))}; after {string.Join("; ", Alerts(converted.Set, converted.Now))}");
            Assert.Equal(eventsBefore, eventsAfter);
            foreach (CameraEventFootage camera in kept.Set.Cameras)
            {
                CameraEventFootage grown = converted.Set.Cameras.Single(one => one.CameraId == camera.CameraId);
                Assert.All(camera.AlertRanges, range => Assert.Contains(grown.AlertRanges, wide => wide.Start <= range.Start && wide.End >= range.End));
                Assert.True(camera.AlertOpenFrom is null || grown.AlertOpenFrom <= camera.AlertOpenFrom);
            }

            Assert.False(kept.Set.Coarsened || converted.Set.Coarsened);
        }

        // The cameras' events reach the footage: the gate's tamper, line crossing and person (counted there, though our detector's to alert on);
        // the yard's tamper open at the conversion, its motion and its tamper; not the gate's motion, the yard's person or loud sound.
        Assert.Equal(["gate: -2965..-2940, -1855..-1830, -1485..-1460 open ", "yard: -3385..-3310, -2225..-2200, -375..-350 open "],
            Events(footage[before].Set, footage[before].Now));
        // The alert part grew: the yard's tamper and motion after the update are Camera alarms' kept footage.
        Assert.True(footage[after].Set.Cameras.Sum(camera => camera.AlertRanges.Count) > footage[before].Set.Cameras.Sum(camera => camera.AlertRanges.Count));
    }

    /// <summary>
    /// The box: the gate (our detector on) follows the global list, the yard has its own (tamper and motion, not the analytics). Anna pushes
    /// motion and e-mails tamper; Boris turned line crossing off and gets All events by push.
    /// </summary>
    private static void Arrange(AlertWalk walk)
    {
        AlertWalk.AddCamera(walk.Host, "yard", "Yard");
        CountedBox.Set(walk.Host.Services,
            [new CountedEvent(EventSource.OnvifProfileM), new CountedEvent(EventSource.OnvifProfileT, CameraEventKinds.Tamper), new CountedEvent(EventSource.ServerAnalytics)],
            CountedBox.Own("yard", new CountedEvent(EventSource.OnvifProfileT, CameraEventKinds.Tamper), new CountedEvent(EventSource.OnvifProfileT, CameraEventKinds.Motion)));
        AccountStore accounts = walk.Host.Services.GetRequiredService<AccountStore>();
        NotificationStore notifications = walk.Host.Services.GetRequiredService<NotificationStore>();
        string anna = accounts.CreateUser(new NewUser("anna", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;
        string boris = accounts.CreateUser(new NewUser("boris", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;
        notifications.Save(anna, [.. notifications.Rules(anna, isAdmin: false).Select(row => row.Trigger switch
        {
            "onvif_profile_t.motion" => row with { Push = true },
            "onvif_profile_t.tamper" => row with { Email = true },
            _ => row,
        })], CameraScope.All);
        walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            // Boris left line crossing (its row's subscription), and Notify on All events.
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM subscriptions WHERE user_id = $user AND filter_id = $filter;";
            command.Parameters.AddWithValue("$user", boris);
            command.Parameters.AddWithValue("$filter", SystemFilters.IdOf("onvif_profile_m.line_cross"));
            command.ExecuteNonQuery();
            return SubscriptionStore.Insert(connection, transaction, new Subscription("s-boris-all", boris, BuiltInFilters.AllEventsId, ["push"], NoticeLevel.Normal, null, null,
                SubscriptionSetBy.Self, boris, SubscriptionPolicy.MayLeave, null), walk.Host.Time.GetUtcNow());
        });
    }

    /// <summary>The fixture stream after the update: the open event's end, the cameras' own events on both cameras, then a person into the Gate.</summary>
    /// <returns>The footage after the cameras' own events.</returns>
    private static async Task<(EventFootageSet Set, DateTimeOffset Now)> StreamAsync(AlertWalk walk, BoxEvent open)
    {
        await walk.HandleAsync(new EventChange(open with { EndUtc = walk.Host.Time.GetUtcNow() }, EventPhase.Ended));
        walk.Host.Time.Advance(TimeSpan.FromMinutes(6));
        foreach ((string source, string kind, string camera) in new[]
        {
            (CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate"), (CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate"),
            (CameraEventSources.ProfileT, CameraEventKinds.Motion, "yard"), (CameraEventSources.ProfileM, CameraEventKinds.LineCross, "gate"),
            (CameraEventSources.ProfileM, CameraEventKinds.Person, "gate"), (CameraEventSources.ProfileM, CameraEventKinds.Person, "yard"),
            (CameraEventSources.ProfileT, CameraEventKinds.AudioAlarm, "yard"), (CameraEventSources.ProfileT, CameraEventKinds.Tamper, "yard"),
        })
        {
            await RaiseAsync(walk, source, kind, camera, end: true);
            walk.Host.Time.Advance(TimeSpan.FromMinutes(6));
        }

        (EventFootageSet Set, DateTimeOffset Now) footage = Footage(walk);
        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));
        foreach (BoxEvent e in walk.Host.Events.List(new EventQuery(null, null, null, null, null, null, 1000)).Where(e => e.Source == "server_analytics"))
        {
            walk.Host.Services.GetRequiredService<EventRules>().Note(e);
        }

        return footage;
    }

    private static async Task<BoxEvent> RaiseAsync(AlertWalk walk, string source, string kind, string camera, bool end)
    {
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        var e = new BoxEvent(EventIds.New(now, Random), source, kind, camera, EventSeverity.Info, now, null, "The camera says so.", new Dictionary<string, string>());
        await walk.HandleAsync(new EventChange(e, EventPhase.Started));
        walk.Host.Services.GetRequiredService<EventRules>().Note(e);
        if (!end)
        {
            return e;
        }

        walk.Host.Time.Advance(TimeSpan.FromSeconds(10));
        BoxEvent ended = e with { EndUtc = walk.Host.Time.GetUtcNow() };
        await walk.HandleAsync(new EventChange(ended, EventPhase.Ended));
        return ended;
    }

    /// <summary>Every notice sent, in order, by user name and channel: what a user sees, the box's own ids aside.</summary>
    private static List<string> Notices(AlertWalk walk)
    {
        AccountStore accounts = walk.Host.Services.GetRequiredService<AccountStore>();
        Dictionary<string, string> names = walk.Host.Services.GetRequiredService<AlertRuleStore>().List()
            .ToDictionary(rule => NotificationTriggers.ForAlertRule(rule.Id), rule => "alert_rule." + rule.Name, StringComparer.Ordinal);
        var calls = new List<(long Order, string Line)>();
        foreach ((string channel, FakeNotificationChannel fake) in new[] { ("push", walk.Push), ("email", walk.Email!) })
        {
            foreach (FakeNotificationChannel.Call call in fake.Calls)
            {
                Notice n = call.Notice;
                string user = accounts.FindUser(call.UserId)!.Role == Role.Admin ? "admin" : accounts.FindUser(call.UserId)!.Name;
                calls.Add((call.Sequence, $"{user} {channel} {names.GetValueOrDefault(n.Trigger, n.Trigger)} {n.CameraId} {n.Phase} | {n.Title} | {n.Body} | {n.AtUtc:O}"));
            }
        }

        return [.. calls.OrderBy(call => call.Order).Select(call => call.Line)];
    }

    /// <summary>The protected footage per camera as retention reads it (event ranges and alert ranges alike), merged; relative to the box's start.</summary>
    private static (EventFootageSet Set, DateTimeOffset Now) Footage(AlertWalk walk)
    {
        SettingsStore settings = walk.Host.Services.GetRequiredService<SettingsStore>();
        string[] cameras = [.. walk.Host.Services.GetRequiredService<CameraStore>().List().Select(camera => camera.Id)];
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        return (KeptFootage.Build(walk.Host.Events, settings.Snapshot(), cameras, settings.CountedBefore, walk.Host.Services.GetRequiredService<EventRules>(), now), now);
    }

    /// <summary>The event footage per camera (its ranges and open start), relative to the moment the set was built.</summary>
    private static string[] Events(EventFootageSet set, DateTimeOffset now) =>
        [.. set.Cameras.Select(camera => $"{camera.CameraId}: {Said(camera.Ranges, now)} open {(camera.OpenFrom - now)?.TotalSeconds}")];

    /// <summary>The alert footage per camera, alike.</summary>
    private static string[] Alerts(EventFootageSet set, DateTimeOffset now) =>
        [.. set.Cameras.Select(camera => $"{camera.CameraId}: {Said(camera.AlertRanges, now)} open {(camera.AlertOpenFrom - now)?.TotalSeconds}")];

    private static string Said(IEnumerable<EventFootageRange> ranges, DateTimeOffset now) =>
        string.Join(", ", ranges.Select(range => $"{(range.Start - now).TotalSeconds}..{(range.End - now).TotalSeconds}"));
}
