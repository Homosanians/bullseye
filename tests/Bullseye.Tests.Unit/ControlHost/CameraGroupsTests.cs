using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Media.Domain;
using Rig = Bullseye.Tests.Unit.ControlHost.CameraHealthPassTests.Rig;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Cameras that go down together are one problem and one notice. The health pass on a real event log, five seconds a pass. Defaults: down
/// after 30 s, a group window of 60 s, two cameras (or half of them) for a group, merged within 5 min; no group in the first 5 min of a process.
/// </summary>
public sealed class CameraGroupsTests : IDisposable
{
    private static readonly TimeSpan Step = CameraHealthPassTests.Step;
    private static readonly StreamRole[] Main = [StreamRole.Main];
    private readonly Rig _rig = new();

    public void Dispose() => _rig.Dispose();

    /// <summary>The cameras, all receiving past the first 5 min of the process.</summary>
    private void Cameras(params string[] ids)
    {
        foreach (string id in ids)
        {
            _rig.Camera(id);
        }

        _rig.For(SystemEventWatch.PlannedStartLimit, Main);
    }

    private BoxEvent Offline(string camera) =>
        _rig.Logged().Where(e => e.Kind == SystemEventKinds.CameraOffline && e.CameraId == camera).OrderByDescending(e => e.StartUtc).First();

    private IReadOnlyList<BoxEvent> Groups() => [.. _rig.Logged().Where(e => e.Kind == SystemEventKinds.CamerasDownTogether)];

    private IReadOnlyList<EventChange> ToldChanges(string camera) =>
        [.. _rig.Bus.Changes.Where(change => change.Event.CameraId == camera && change.Event.Kind == SystemEventKinds.CameraOffline && NotificationRules.TriggerOf(change) == NotificationTriggers.CameraOffline)];

    [Fact]
    public void TwoCamerasWithinWindowAreOneGroup()
    {
        Cameras("a", "b", "c");

        _rig.Dead.Add("a");
        _rig.For(TimeSpan.FromSeconds(20), Main);
        _rig.Dead.Add("b");
        _rig.For(TimeSpan.FromMinutes(3), Main);

        BoxEvent group = Assert.Single(Groups());
        Assert.Null(group.EndUtc);
        Assert.Equal(("a,b", EventSeverity.Error), (group.Data[HealthData.Members], group.Severity));
        Assert.Equal(group.Id, Offline("a").Data[HealthData.Group]);
        Assert.Equal(group.Id, Offline("b").Data[HealthData.Group]);
        Assert.False(Offline("a").Data.ContainsKey(HealthData.Told));
        Assert.False(Offline("b").Data.ContainsKey(HealthData.Told));
        Assert.Empty(ToldChanges("a"));
        Assert.Empty(ToldChanges("b"));
        EventChange started = Assert.Single(_rig.Bus.Changes, change => change.Event.Kind == SystemEventKinds.CamerasDownTogether);
        Assert.Equal(NotificationTriggers.CamerasDownTogether, NotificationRules.TriggerOf(started));
    }

    [Fact]
    public void FarApartAreNotAGroup()
    {
        Cameras("a", "b", "c");

        _rig.Dead.Add("a");
        _rig.For(TimeSpan.FromSeconds(90), Main);
        _rig.Dead.Add("b");
        _rig.For(TimeSpan.FromMinutes(3), Main);

        Assert.Empty(Groups());
        Assert.Single(ToldChanges("a"));
        Assert.Single(ToldChanges("b"));
    }

    [Fact]
    public void ThreeCameraBoxNeedsTwo()
    {
        Cameras("a", "b", "c");

        // Half of three is one, but a group is never fewer than two.
        _rig.Dead.Add("a");
        _rig.For(TimeSpan.FromMinutes(3), Main);

        Assert.Empty(Groups());
        Assert.Single(ToldChanges("a"));
    }

    [Fact]
    public void GroupEndsWithMemberLost()
    {
        Cameras("a", "b", "c");
        _rig.Dead.Add("a");
        _rig.Dead.Add("b");
        _rig.For(TimeSpan.FromMinutes(5), Main);
        Assert.Single(Groups());

        // Both come back.
        _rig.Dead.Clear();
        _rig.For(TimeSpan.FromMinutes(6), Main);

        BoxEvent group = Assert.Single(Groups());
        Assert.NotNull(group.EndUtc);
        string lostA = Offline("a").Data[HealthData.LostSeconds];
        string lostB = Offline("b").Data[HealthData.LostSeconds];
        Assert.Equal($"a:{lostA},b:{lostB}", group.Data[HealthData.MemberLost]);
        Assert.True(long.Parse(lostA, System.Globalization.CultureInfo.InvariantCulture) > 0);
        EventChange ended = Assert.Single(_rig.Bus.Changes, change => change.Event.Kind == SystemEventKinds.CamerasDownTogether && change.Phase == EventPhase.Ended);
        Assert.Equal(NotificationTriggers.CamerasDownTogetherEnded, NotificationRules.TriggerOf(ended));

        // The members were never told on their own, so nobody hears of them being back but through the group.
        Assert.All(_rig.Bus.Changes.Where(change => change.Event.Kind == SystemEventKinds.CameraOffline), change => Assert.Null(NotificationRules.TriggerOf(change)));
    }

    [Fact]
    public void AStreamProblemOpenedWhileAGroupHoldsFoldsIntoIt()
    {
        // Two cameras without a sub stream go offline together; two with one lose only their main stream at the same moment: one network blip.
        _rig.Camera("a");
        _rig.Camera("b");
        _rig.Camera("c", withSub: true);
        _rig.Camera("d", withSub: true);
        _rig.For(SystemEventWatch.PlannedStartLimit, [StreamRole.Main, StreamRole.Sub]);

        _rig.Dead.UnionWith(["a", "b"]);
        _rig.For(TimeSpan.FromMinutes(3), [StreamRole.Sub]);

        BoxEvent group = Assert.Single(Groups());
        foreach (string camera in (string[])["c", "d"])
        {
            BoxEvent degraded = Assert.Single(_rig.Logged(), e => e.Kind == SystemEventKinds.RecordingDegraded && e.CameraId == camera);
            Assert.Equal(group.Id, degraded.Data[HealthData.Group]);
            Assert.False(degraded.Data.ContainsKey(HealthData.Told));
        }

        // All back: the group's end is the one word of it; no camera is told on its own, opening or ending.
        _rig.Dead.Clear();
        _rig.For(TimeSpan.FromMinutes(7), [StreamRole.Main, StreamRole.Sub]);

        Assert.NotNull(Assert.Single(Groups()).EndUtc);
        Assert.Equal(
            [NotificationTriggers.CamerasDownTogether, NotificationTriggers.CamerasDownTogetherEnded],
            _rig.Bus.Changes.Select(NotificationRules.TriggerOf).OfType<string>());
    }

    [Fact]
    public void AFoldedStreamProblemStillHoldingAsTheGroupClearsIsToldThen()
    {
        _rig.Camera("a", withSub: true);
        _rig.Camera("b", withSub: true);
        _rig.Camera("c", withSub: true);
        _rig.For(SystemEventWatch.PlannedStartLimit, [StreamRole.Main, StreamRole.Sub]);

        _rig.Dead.UnionWith(["a", "b"]);
        _rig.For(TimeSpan.FromMinutes(3), [StreamRole.Sub]);
        string group = Assert.Single(Groups()).Id;
        Assert.Equal(group, Assert.Single(_rig.Logged(), e => e.Kind == SystemEventKinds.RecordingDegraded && e.CameraId == "c").Data[HealthData.Group]);

        // The two come back, the third's main stream stays down: the group clears, and the third is told then, once.
        _rig.Dead.Clear();
        _rig.For(TimeSpan.FromMinutes(2), [StreamRole.Sub]);

        BoxEvent degraded = Assert.Single(_rig.Logged(), e => e.Kind == SystemEventKinds.RecordingDegraded && e.CameraId == "c" && e.EndUtc is null);
        Assert.Equal(HealthData.AfterGroup, degraded.Data[HealthData.Told]);
        Assert.Single(_rig.Bus.Changes, change => change.Event.CameraId == "c" && NotificationRules.TriggerOf(change) == NotificationTriggers.RecordingDegraded);
    }

    [Fact]
    public void AStreamProblemLongAfterTheGroupBeganIsItsOwn()
    {
        _rig.Camera("a");
        _rig.Camera("b");
        _rig.Camera("c", withSub: true);
        _rig.For(SystemEventWatch.PlannedStartLimit, [StreamRole.Main, StreamRole.Sub]);

        // A dead switch holds a group for 10 minutes; then an unrelated camera loses its main stream.
        _rig.Dead.UnionWith(["a", "b"]);
        _rig.For(TimeSpan.FromMinutes(10), [StreamRole.Main, StreamRole.Sub]);
        _rig.For(TimeSpan.FromMinutes(3), [StreamRole.Sub]);

        Assert.Null(Assert.Single(Groups()).EndUtc);
        BoxEvent degraded = Assert.Single(_rig.Logged(), e => e.Kind == SystemEventKinds.RecordingDegraded && e.CameraId == "c");
        Assert.False(degraded.Data.ContainsKey(HealthData.Group));
        Assert.Equal(HealthData.Yes, degraded.Data[HealthData.Told]);
    }

    [Fact]
    public void StragglerIsToldWhenGroupEnds()
    {
        Cameras("a", "b", "c", "d");
        _rig.Dead.UnionWith(["a", "b", "c"]);
        _rig.For(TimeSpan.FromMinutes(3), Main);
        Assert.Equal("a,b,c", Assert.Single(Groups()).Data[HealthData.Members]);

        // Two come back, one stays down: fewer than two still down, so the group clears; once clear for 5 min it ends and the straggler is told.
        _rig.Dead.Remove("a");
        _rig.Dead.Remove("b");
        _rig.For(TimeSpan.FromMinutes(7), Main);

        Assert.NotNull(Assert.Single(Groups()).EndUtc);
        Assert.Equal(HealthData.AfterGroup, Offline("c").Data[HealthData.Told]);
        Assert.Single(ToldChanges("c"));
        Assert.Empty(ToldChanges("a"));
    }

    [Fact]
    public void AMemberDownAgainAfterItsGroupIsToldOnce()
    {
        Cameras("a", "b", "c");
        _rig.Dead.UnionWith(["a", "b"]);
        _rig.For(TimeSpan.FromMinutes(3), Main);

        // a comes back for a minute: the group clears, and a down again within the merge window is the same group once more.
        _rig.Dead.Remove("a");
        _rig.For(TimeSpan.FromMinutes(1), Main);
        Assert.NotEqual(string.Empty, Assert.Single(Groups()).Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty));
        _rig.Dead.Add("a");
        _rig.For(TimeSpan.FromMinutes(1), Main);
        BoxEvent again = Assert.Single(Groups());
        Assert.Null(again.EndUtc);
        Assert.Equal(("2", string.Empty), (again.Data[HealthData.Count], again.Data[HealthData.ClearedAt]));

        // a back for good: the group ends once clear for 5 min, and b, still down, is told then; a never is.
        _rig.Dead.Remove("a");
        _rig.For(TimeSpan.FromMinutes(10), Main);

        Assert.NotNull(Assert.Single(Groups()).EndUtc);
        Assert.Empty(ToldChanges("a"));
        Assert.Single(ToldChanges("b"));
    }

    [Fact]
    public void AnotherOutageSoonAfterIsAGroupOfItsOwn()
    {
        Cameras("a", "b", "c", "d", "e");
        _rig.Dead.UnionWith(["a", "b"]);
        _rig.For(TimeSpan.FromMinutes(2), Main);
        _rig.Dead.Clear();
        _rig.For(TimeSpan.FromMinutes(1), Main);

        // Within the first group's merge window, two other cameras drop together and stay down.
        _rig.Dead.UnionWith(["d", "e"]);
        _rig.For(TimeSpan.FromMinutes(10), Main);

        Assert.Equal(2, Groups().Count);
        BoxEvent first = Groups().Single(group => group.Data[HealthData.Members] == "a,b");
        BoxEvent second = Groups().Single(group => group.Data[HealthData.Members] == "d,e");
        Assert.NotNull(first.EndUtc);
        Assert.Equal("1", first.Data[HealthData.Count]);
        Assert.Null(second.EndUtc);
        Assert.Equal(2, _rig.Bus.Changes.Count(change => NotificationRules.TriggerOf(change) == NotificationTriggers.CamerasDownTogether));
    }

    [Fact]
    public void AMemberStillDownIsToldAsTheGroupClearsAndTheEndNamesOnlyThoseBack()
    {
        Cameras("a", "b", "c", "d");
        _rig.Dead.UnionWith(["a", "b", "c"]);
        _rig.For(TimeSpan.FromMinutes(3), Main);

        // a and b come back: the group clears, and c, still down, is told on its own at once.
        _rig.Dead.Remove("a");
        _rig.Dead.Remove("b");
        _rig.For(TimeSpan.FromSeconds(10), Main);
        Assert.Single(ToldChanges("c"));
        Assert.Null(Assert.Single(Groups()).EndUtc);

        _rig.For(TimeSpan.FromMinutes(6), Main);
        BoxEvent group = Assert.Single(Groups());
        Assert.NotNull(group.EndUtc);
        Assert.Equal(["a", "b"], NoticeTexts.BackOf(group));
        Assert.Single(ToldChanges("c"));
    }

    [Fact]
    public void AMemberToldOnItsOwnIsBackOnItsOwnOnly()
    {
        Cameras("a", "b", "c", "d");
        _rig.Dead.UnionWith(["a", "b", "c"]);
        _rig.For(TimeSpan.FromMinutes(3), Main);

        // a and b come back, so c is told on its own; c comes back too before the group ends.
        _rig.Dead.Remove("a");
        _rig.Dead.Remove("b");
        _rig.For(TimeSpan.FromSeconds(30), Main);
        Assert.Single(ToldChanges("c"));
        _rig.Dead.Remove("c");
        _rig.For(TimeSpan.FromMinutes(12), Main);

        BoxEvent group = Assert.Single(Groups());
        Assert.NotNull(group.EndUtc);
        Assert.Equal(["a", "b"], NoticeTexts.BackOf(group));
        EventChange end = Assert.Single(_rig.Bus.Changes, change => NotificationRules.TriggerOf(change) == NotificationTriggers.CamerasDownTogetherEnded);
        Notice notice = NoticeTexts.For(NotificationTriggers.CamerasDownTogetherEnded, end.Event, end.Phase, string.Empty, TimeZoneInfo.Utc, ClockFormat.H24, 0);
        Assert.Equal("2 cameras are back", notice.Title);
        Assert.Single(_rig.Bus.Changes, change => change.Event.CameraId == "c" && NotificationRules.TriggerOf(change) == NotificationTriggers.CameraOnline);
    }

    [Fact]
    public void AGroupThatKeepsFailingIsOneGroup()
    {
        Cameras("a", "b", "c");

        // a and b drop together for 45 s every two minutes for an hour, then stay up.
        for (int cycle = 0; cycle < 30; cycle++)
        {
            _rig.Dead.UnionWith(["a", "b"]);
            _rig.For(TimeSpan.FromSeconds(45), Main);
            _rig.Dead.Clear();
            _rig.For(TimeSpan.FromSeconds(75), Main);
        }

        _rig.For(TimeSpan.FromMinutes(6), Main);

        BoxEvent group = Assert.Single(Groups());
        Assert.NotNull(group.EndUtc);
        Assert.Equal("30", group.Data[HealthData.Count]);
        Assert.Single(_rig.Bus.Changes, change => NotificationRules.TriggerOf(change) == NotificationTriggers.CamerasDownTogether);
        Assert.Single(_rig.Bus.Changes, change => NotificationRules.TriggerOf(change) == NotificationTriggers.CamerasDownTogetherEnded);
        Assert.Empty(ToldChanges("a"));
        Assert.Empty(ToldChanges("b"));
        Assert.DoesNotContain(_rig.Bus.Changes, change => NotificationRules.TriggerOf(change) == NotificationTriggers.CameraOnline);
    }

    [Fact]
    public void ARecorderRestartSoonAfterAGroupTellsNothing()
    {
        Cameras("a", "b", "c");
        _rig.Dead.UnionWith(["a", "b"]);
        _rig.For(TimeSpan.FromMinutes(3), Main);
        _rig.Dead.Clear();
        _rig.For(TimeSpan.FromMinutes(1), Main);

        // The recorder restarts: a new lifetime, and every camera dark for 50 s before its video comes back.
        _rig.NewLifetime();
        _rig.Pass.Restart();
        _rig.Dead.UnionWith(["a", "b", "c"]);
        _rig.For(TimeSpan.FromSeconds(50), Main);
        _rig.Dead.Clear();
        _rig.For(TimeSpan.FromMinutes(10), Main);

        Assert.DoesNotContain(_rig.Bus.Changes, change => NotificationRules.TriggerOf(change) == NotificationTriggers.CameraOffline);
        Assert.DoesNotContain(_rig.Bus.Changes, change => NotificationRules.TriggerOf(change) == NotificationTriggers.CameraOnline);
    }

    [Fact]
    public void CamerasExactlyAGroupWindowApartAreOneNotice()
    {
        Cameras("a", "b", "c");

        // a's last frame, then b's exactly 60 s later: together, by the same cutoff the hold uses.
        _rig.Dead.Add("a");
        _rig.For(TimeSpan.FromSeconds(60), Main);
        _rig.Dead.Add("b");
        _rig.For(TimeSpan.FromMinutes(3), Main);

        Assert.Single(Groups());
        Assert.Empty(ToldChanges("a"));
        Assert.Empty(ToldChanges("b"));
    }

    [Fact]
    public void DeployIsNoGroup()
    {
        Cameras("a", "b", "c");

        // The link goes away and comes back with a new lifetime, and two cameras never send again.
        _rig.NewLifetime();
        _rig.Pass.Restart();
        _rig.Dead.UnionWith(["a", "b"]);
        _rig.For(TimeSpan.FromMinutes(3), Main);
        Assert.Empty(Groups());
    }

    [Fact]
    public void ANewLifetimeAloneIsNoGroup()
    {
        Cameras("a", "b", "c");

        // The media core restarted between two looks: a new started_unix_ms, the link never away.
        _rig.NewLifetime();
        _rig.Dead.UnionWith(["a", "b"]);
        _rig.For(TimeSpan.FromMinutes(3), Main);
        Assert.Empty(Groups());
    }

    [Fact]
    public void NoGroupInTheFirstMinutesOfTheProcess()
    {
        _rig.Camera("a");
        _rig.Camera("b");
        _rig.Camera("c");
        _rig.For(TimeSpan.FromSeconds(30), Main);

        _rig.Dead.UnionWith(["a", "b"]);
        _rig.For(TimeSpan.FromMinutes(2), Main);

        Assert.Empty(Groups());
        Assert.Single(ToldChanges("a"));
    }

    [Fact]
    public void AGroupOpenAcrossARestartOfThisProcessStillEnds()
    {
        Cameras("a", "b", "c");
        _rig.Dead.UnionWith(["a", "b"]);
        _rig.For(TimeSpan.FromMinutes(3), Main);
        Assert.Single(Groups());

        _rig.NewProcess();
        _rig.For(TimeSpan.FromMinutes(1), Main);
        _rig.Dead.Remove("a");
        _rig.For(TimeSpan.FromMinutes(6), Main);

        Assert.NotNull(Assert.Single(Groups()).EndUtc);
        Assert.Single(ToldChanges("b"));
    }

    [Fact]
    public void StormTellsOnce()
    {
        Cameras("a", "b", "c");

        // a drops for 45 s every two minutes for an hour, then stays up.
        for (int cycle = 0; cycle < 30; cycle++)
        {
            _rig.Dead.Add("a");
            _rig.For(TimeSpan.FromSeconds(45), Main);
            _rig.Dead.Remove("a");
            _rig.For(TimeSpan.FromSeconds(75), Main);
        }

        _rig.For(TimeSpan.FromMinutes(6), Main);

        Assert.Empty(Groups());
        Assert.Single(ToldChanges("a"));
        EventChange ended = Assert.Single(_rig.Bus.Changes, change => change.Event.CameraId == "a" && change.Phase == EventPhase.Ended);
        Assert.Equal(NotificationTriggers.CameraOnline, NotificationRules.TriggerOf(ended));
    }
}
