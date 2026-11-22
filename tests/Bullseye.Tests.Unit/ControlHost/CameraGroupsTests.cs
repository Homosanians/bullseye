using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Events;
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
    public void StragglerIsToldWhenGroupEnds()
    {
        Cameras("a", "b", "c", "d");
        _rig.Dead.UnionWith(["a", "b", "c"]);
        _rig.For(TimeSpan.FromMinutes(3), Main);
        Assert.Equal("a,b,c", Assert.Single(Groups()).Data[HealthData.Members]);

        // Two come back, one stays down: fewer than two still down, so the group ends and the straggler is told on its own, once.
        _rig.Dead.Remove("a");
        _rig.Dead.Remove("b");
        _rig.For(TimeSpan.FromMinutes(3), Main);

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

        // a comes back: the group ends and b is told; a goes down again within its merge window and stays down.
        _rig.Dead.Remove("a");
        _rig.For(TimeSpan.FromMinutes(1), Main);
        Assert.NotNull(Assert.Single(Groups()).EndUtc);
        _rig.Dead.Add("a");
        _rig.For(TimeSpan.FromMinutes(10), Main);

        Assert.Single(ToldChanges("a"));
        Assert.Single(ToldChanges("b"));
        Assert.Single(Groups());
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
        _rig.For(TimeSpan.FromMinutes(1), Main);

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
