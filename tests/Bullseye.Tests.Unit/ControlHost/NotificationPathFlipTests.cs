using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Notifications;
using Bullseye.Tests.Unit.Filters;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The switch to subscriptions. The box's path is the subscriptions, but it takes it only once the switchover's re-run of the subscriptions copy has written its key
/// (<see cref="SubscriptionMigration.ResyncKey"/>): before that, or when the re-run failed, notices go by the matrix.
/// </summary>
public sealed class NotificationPathFlipTests
{
    [Fact]
    public void The_box_goes_by_subscriptions_only_after_the_rerun_of_the_copy_wrote_its_key()
    {
        Assert.Equal(NotificationPath.Subscriptions, NotificationPaths.Live);
        Assert.Equal("subscriptions_from_matrix_2", SubscriptionMigration.ResyncKey);
        Assert.NotEqual(SubscriptionMigration.DoneKey, SubscriptionMigration.ResyncKey);

        using var box = new SwitchoverBox();
        box.CopyAsF3AndF4();
        FilterPaths paths = box.Paths();
        Assert.Equal(NotificationPath.Matrix, paths.Notifications);
        Assert.Null(box.Meta(SubscriptionMigration.ResyncKey));

        Assert.NotNull(box.Switchover().Run());
        Assert.NotNull(box.Meta(SubscriptionMigration.ResyncKey));
        Assert.Equal(NotificationPath.Subscriptions, paths.Notifications);
        Assert.Equal(NotificationPath.Subscriptions, box.Paths().Notifications);
    }

    [Fact]
    public async Task A_rerun_that_fails_writes_nothing_and_leaves_the_box_on_the_matrix_and_one_before_the_copies_does_nothing()
    {
        using var box = new SwitchoverBox();
        Assert.Null(box.Switchover().Run());
        Assert.Equal(NotificationPath.Matrix, box.Paths().Notifications);

        box.CopyAsF3AndF4();
        box.Execute("DROP TABLE rule_mutes;");
        long before = box.Stamp();
        Assert.ThrowsAny<Exception>(() => box.Switchover().Run());
        Assert.Equal(before, box.Stamp());
        Assert.Null(box.Meta(SubscriptionMigration.ResyncKey));
        Assert.Null(box.Meta(FilterRuleMigration.ResyncKey));
        Assert.Equal(NotificationPath.Matrix, box.Paths().Notifications);

        // As a hosted step it never stops the host: the failure is logged and the next start tries again.
        await box.Switchover().StartAsync(CancellationToken.None);
        Assert.Equal(NotificationPath.Matrix, box.Paths().Notifications);
    }

    [Fact]
    public void A_tests_choice_of_path_is_taken_as_it_is()
    {
        using var box = new SwitchoverBox();
        Assert.Equal(NotificationPath.Subscriptions, box.Paths(notifications: NotificationPath.Subscriptions, pinned: true).Notifications);
        box.CopyAsF3AndF4();
        box.Switchover().Run();
        Assert.Equal(NotificationPath.Matrix, box.Paths(notifications: NotificationPath.Matrix, pinned: true).Notifications);
    }
}
