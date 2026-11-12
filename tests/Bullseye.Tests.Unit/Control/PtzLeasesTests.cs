using Bullseye.Control.Domain.Ptz;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.Control;

public class PtzLeasesTests
{
    private static readonly PtzHolder Alice = PtzHolder.Session("alice");
    private static readonly PtzHolder Bob = PtzHolder.Session("bob");
    private static readonly PtzHolder Patrol = PtzHolder.Rule("patrol");
    private static readonly PtzHolder Home = PtzHolder.System("home");
    private static readonly PtzHolder Follow = PtzHolder.Autotrack("gate");

    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 22, 8, 0, 0, TimeSpan.Zero));

    private PtzLeases Leases() => new(_time);

    [Fact]
    public void A_free_camera_is_leased_to_whoever_asks()
    {
        PtzLeaseResult result = Leases().TryAcquire("gate", Alice, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        Assert.True(result.Granted);
        Assert.Equal(_time.GetUtcNow() + PtzLeases.ManualTimeToLive, result.Lease!.ExpiresAt);
    }

    [Fact]
    public void A_lower_priority_actor_is_refused_while_a_higher_priority_lease_is_live_and_is_told_who_holds_it()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        PtzLeaseResult result = leases.TryAcquire("gate", Patrol, PtzLeases.RulePriority, TimeSpan.FromSeconds(10));

        Assert.False(result.Granted);
        Assert.Equal(Alice, result.Held!.Holder);
    }

    [Fact]
    public void An_equal_priority_takes_over_and_so_does_a_higher_one()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        Assert.True(leases.TryAcquire("gate", Bob, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive).Granted);
        Assert.Equal(Bob, leases.Current("gate")!.Holder);
        Assert.False(leases.TryAcquire("gate", Alice, PtzLeases.RulePriority, PtzLeases.ManualTimeToLive).Granted);
        Assert.True(leases.TryAcquire("gate", Patrol, 200, PtzLeases.ManualTimeToLive).Granted);
        Assert.Equal(Patrol, leases.Current("gate")!.Holder);
    }

    [Fact]
    public void The_holder_renews_its_own_lease_even_at_a_lower_priority_than_it_took_it_with()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, TimeSpan.FromSeconds(10));
        _time.Advance(TimeSpan.FromSeconds(8));

        PtzLeaseResult again = leases.TryAcquire("gate", Alice, PtzLeases.RulePriority, TimeSpan.FromSeconds(10));

        Assert.True(again.Granted);
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromSeconds(10), leases.Current("gate")!.ExpiresAt);
    }

    [Fact]
    public void A_lease_that_ran_out_frees_the_camera_for_a_lower_priority_actor()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, TimeSpan.FromSeconds(30));
        _time.Advance(TimeSpan.FromSeconds(31));

        Assert.Null(leases.Current("gate"));
        Assert.True(leases.TryAcquire("gate", Patrol, PtzLeases.RulePriority, TimeSpan.FromSeconds(10)).Granted);
    }

    [Fact]
    public void Leases_of_two_cameras_do_not_meet()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        Assert.True(leases.TryAcquire("yard", Patrol, PtzLeases.RulePriority, PtzLeases.ManualTimeToLive).Granted);
    }

    [Fact]
    public void A_stop_ends_the_lease_after_the_grace_period_and_not_before()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        leases.Stop("gate", Alice);
        _time.Advance(PtzLeases.Grace - TimeSpan.FromMilliseconds(1));
        Assert.NotNull(leases.Current("gate"));
        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Null(leases.Current("gate"));
    }

    [Fact]
    public void A_stop_by_someone_else_changes_nothing()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        leases.Stop("gate", Bob);

        Assert.Equal(_time.GetUtcNow() + PtzLeases.ManualTimeToLive, leases.Current("gate")!.ExpiresAt);
    }

    [Fact]
    public void A_camera_is_idle_from_the_moment_its_last_lease_ended()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, TimeSpan.FromSeconds(30));
        DateTimeOffset end = _time.GetUtcNow() + TimeSpan.FromSeconds(30);
        Assert.Empty(leases.Idle());

        _time.Advance(TimeSpan.FromMinutes(5));

        (string camera, DateTimeOffset since) = Assert.Single(leases.Idle());
        Assert.Equal(("gate", end), (camera, since));
    }

    [Fact]
    public void A_new_lease_ends_the_idle_time_and_clearing_it_forgets_it()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, TimeSpan.FromSeconds(5));
        leases.TryAcquire("yard", Alice, PtzLeases.ManualPriority, TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromSeconds(10));
        leases.TryAcquire("gate", Bob, PtzLeases.ManualPriority, TimeSpan.FromSeconds(5));

        Assert.Equal(["yard"], leases.Idle().Select(item => item.Camera));
        leases.ClearIdle("yard");
        Assert.Empty(leases.Idle());
    }

    [Fact]
    public void The_boxs_own_lease_never_makes_a_camera_idle()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Home, PtzLeases.SystemPriority, TimeSpan.FromSeconds(15));
        leases.Release("gate", Home);
        leases.TryAcquire("yard", Home, PtzLeases.SystemPriority, TimeSpan.FromSeconds(15));
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Empty(leases.Idle());
    }

    [Fact]
    public void The_boxs_own_move_gives_way_to_a_person()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        Assert.False(leases.TryAcquire("gate", Home, PtzLeases.SystemPriority, TimeSpan.FromSeconds(15)).Granted);
    }

    [Fact]
    public void An_expired_lease_is_stopped_for_only_while_no_lease_has_been_taken_since()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, TimeSpan.FromSeconds(10));
        _time.Advance(TimeSpan.FromSeconds(11));

        (string camera, long epoch) = Assert.Single(leases.TakeExpired());

        Assert.Equal("gate", camera);
        Assert.True(leases.StillExpired("gate", epoch));
        leases.TryAcquire("gate", Bob, PtzLeases.ManualPriority, TimeSpan.FromSeconds(10));
        Assert.False(leases.StillExpired("gate", epoch));
        _time.Advance(TimeSpan.FromSeconds(11));
        Assert.False(leases.StillExpired("gate", epoch));
        Assert.Equal("gate", Assert.Single(leases.TakeExpired()).Camera);
    }

    [Fact]
    public void Expired_leases_are_taken_once_and_the_boxs_own_are_not_among_them()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, TimeSpan.FromSeconds(10));
        leases.TryAcquire("yard", Home, PtzLeases.SystemPriority, TimeSpan.FromSeconds(10));
        _time.Advance(TimeSpan.FromSeconds(11));

        Assert.Equal(["gate"], leases.TakeExpired().Select(item => item.Camera));
        Assert.Empty(leases.TakeExpired());
    }

    // ---- autotrack (1k): a person beats a rule, which beats autotrack, which beats the box's move home

    [Fact]
    public void A_person_takes_over_from_autotrack_and_the_result_names_it_replaced()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Follow, PtzLeases.AutotrackPriority, PtzLeases.AutotrackTimeToLive);

        PtzLeaseResult result = leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        Assert.True(result.Granted);
        Assert.Equal(Follow, result.Replaced!.Holder);
        Assert.Equal(PtzHolderKind.Autotrack, result.Replaced.Holder.Kind);
        Assert.Equal(Alice, leases.Current("gate")!.Holder);
    }

    [Fact]
    public void Autotrack_is_refused_while_a_person_holds_the_camera()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Alice, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        PtzLeaseResult result = leases.TryAcquire("gate", Follow, PtzLeases.AutotrackPriority, PtzLeases.AutotrackTimeToLive);

        Assert.False(result.Granted);
        Assert.Equal(Alice, result.Held!.Holder);
    }

    [Fact]
    public void A_rule_takes_over_from_autotrack()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Follow, PtzLeases.AutotrackPriority, PtzLeases.AutotrackTimeToLive);

        PtzLeaseResult result = leases.TryAcquire("gate", Patrol, PtzLeases.RulePriority, TimeSpan.FromSeconds(10));

        Assert.True(result.Granted);
        Assert.Equal(Follow, result.Replaced!.Holder);
        Assert.False(leases.TryAcquire("gate", Follow, PtzLeases.AutotrackPriority, PtzLeases.AutotrackTimeToLive).Granted);
    }

    [Fact]
    public void Autotrack_takes_over_from_the_idle_move_home()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Home, PtzLeases.SystemPriority, TimeSpan.FromSeconds(15));

        PtzLeaseResult result = leases.TryAcquire("gate", Follow, PtzLeases.AutotrackPriority, PtzLeases.AutotrackTimeToLive);

        Assert.True(result.Granted);
        Assert.Equal(Home, result.Replaced!.Holder);
        Assert.False(leases.TryAcquire("gate", Home, PtzLeases.SystemPriority, TimeSpan.FromSeconds(15)).Granted);
    }

    [Fact]
    public void An_expired_autotrack_lease_is_taken_to_be_stopped()
    {
        PtzLeases leases = Leases();
        leases.TryAcquire("gate", Follow, PtzLeases.AutotrackPriority, PtzLeases.AutotrackTimeToLive);
        _time.Advance(PtzLeases.AutotrackTimeToLive + TimeSpan.FromSeconds(1));

        Assert.Equal("gate", Assert.Single(leases.TakeExpired()).Camera);
    }
}
