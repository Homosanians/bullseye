using Bullseye.Control.Host.Notifications;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// F3 review: the guard of the flip to subscriptions (F5). F3's copy of the matrix is stale by then (users added later, matrix edits, mutes,
/// rules), so the flip must first re-run the copy under <see cref="SubscriptionMigration.ResyncKey"/>, and send the armed-only notice.
/// </summary>
public sealed class NotificationPathFlipTests
{
    [Fact]
    public void The_box_stays_on_the_matrix_until_F5_builds_the_resync_of_the_copy()
    {
        // When F5 flips NotificationPaths.Live, this fails until it has also built the re-run of the copy (a runner that writes ResyncKey and
        // is registered as a hosted step) and the admins' armed-only notice; then replace this guard with their tests.
        Assert.Equal(NotificationPath.Matrix, NotificationPaths.Live);
        Assert.Equal("subscriptions_from_matrix_2", SubscriptionMigration.ResyncKey);
        Assert.NotEqual(SubscriptionMigration.DoneKey, SubscriptionMigration.ResyncKey);
    }
}
