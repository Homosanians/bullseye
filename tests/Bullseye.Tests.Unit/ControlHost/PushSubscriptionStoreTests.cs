using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class PushSubscriptionStoreTests
{
    private static readonly byte[] Key = [1, 2, 3];
    private static readonly byte[] Auth = [4, 5];

    private static UserRecord AddUser(ControlHostFixture host, string name) =>
        host.Services.GetRequiredService<AccountStore>().CreateUser(new NewUser(name, null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));

    [Fact]
    public async Task A_device_is_kept_for_its_user_and_removed_only_by_them()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<PushSubscriptionStore>();
        UserRecord userf = AddUser(host, "Userf");
        UserRecord wendy = AddUser(host, "Wendy");

        PushSubscriptionRecord device = store.Add(userf.Id, "https://push.example.com/a", Key, Auth, "Phone");

        Assert.Equal([device.Id], store.ForUser(userf.Id).Select(found => found.Id));
        Assert.Empty(store.ForUser(wendy.Id));
        Assert.Equal(Key, device.P256dh);
        Assert.False(store.Remove(wendy.Id, device.Id));
        Assert.Single(store.ForUser(userf.Id));
        Assert.True(store.Remove(userf.Id, device.Id));
        Assert.Empty(store.ForUser(userf.Id));
    }

    [Fact]
    public async Task An_endpoint_that_is_stored_already_moves_to_the_new_user_and_starts_clean()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<PushSubscriptionStore>();
        UserRecord userf = AddUser(host, "Userf");
        UserRecord wendy = AddUser(host, "Wendy");
        PushSubscriptionRecord first = store.Add(userf.Id, "https://push.example.com/a", Key, Auth, "Phone");
        store.Failed(first.Id);

        PushSubscriptionRecord moved = store.Add(wendy.Id, "https://push.example.com/a", Key, Auth, "Tablet");

        Assert.Equal(first.Id, moved.Id);
        Assert.Equal(wendy.Id, moved.UserId);
        Assert.Equal(0, moved.Failures);
        Assert.Empty(store.ForUser(userf.Id));
        Assert.Equal(["Tablet"], store.ForUser(wendy.Id).Select(found => found.Label));
    }

    [Fact]
    public async Task Failures_are_counted_a_delivery_clears_them_and_a_gone_device_is_deleted()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<PushSubscriptionStore>();
        UserRecord userf = AddUser(host, "Userf");
        PushSubscriptionRecord device = store.Add(userf.Id, "https://push.example.com/a", Key, Auth, "Phone");

        for (int failure = 0; failure < PushSubscriptionRecord.FailingFrom; failure++)
        {
            store.Failed(device.Id);
        }

        Assert.True(store.ForUser(userf.Id).Single().IsFailing);
        store.Delivered(device.Id, host.Time.GetUtcNow());
        PushSubscriptionRecord delivered = store.ForUser(userf.Id).Single();
        Assert.False(delivered.IsFailing);
        Assert.Equal(host.Time.GetUtcNow(), delivered.LastDeliveredUtc);

        store.Gone(device.Id);
        Assert.Empty(store.ForUser(userf.Id));
        Assert.Null(store.Find(device.Id));
    }

    [Fact]
    public async Task A_device_goes_with_its_user()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<PushSubscriptionStore>();
        UserRecord userf = AddUser(host, "Userf");
        PushSubscriptionRecord device = store.Add(userf.Id, "https://push.example.com/a", Key, Auth, "Phone");

        host.Services.GetRequiredService<AccountStore>().DeleteUser(userf.Id);

        Assert.Null(store.Find(device.Id));
    }

    [Fact]
    public async Task A_device_prints_nothing_of_itself()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        UserRecord userf = AddUser(host, "Userf");
        PushSubscriptionRecord device = host.Services.GetRequiredService<PushSubscriptionStore>().Add(userf.Id, "https://push.example.com/secret-endpoint", Key, Auth, "Phone");

        Assert.DoesNotContain("secret-endpoint", device.ToString(), StringComparison.Ordinal);
    }
}
