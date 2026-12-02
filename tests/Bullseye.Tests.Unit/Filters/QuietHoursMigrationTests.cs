using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>The delivery settings take over the subscriptions' quiet hours, once: one set or all alike as they are, different ones the strictest.</summary>
public sealed class QuietHoursMigrationTests
{
    private const string AllEvents = "00000000000000000000000000000001";
    private const string Detections = "00000000000000000000000000000002";

    private static WeekSchedule Hours(Func<int, bool> quiet)
    {
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(new string([.. Enumerable.Range(0, 24).Select(hour => quiet(hour) ? '1' : '0')]), 7)], out WeekSchedule? hours));
        return hours;
    }

    private static string User(ControlHostFixture host, string name) => host.Services.GetRequiredService<AccountStore>()
        .CreateUser(new NewUser(name, null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;

    private static void Subscribe(ControlHostFixture host, string user, string filter, WeekSchedule? quiet) =>
        Assert.True(host.Services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()), user, filter, ["push"], NoticeLevel.Normal, null, quiet, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)));

    private static void Again(ControlHostFixture host) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"DELETE FROM meta WHERE key = '{QuietHoursMigration.DoneKey}';";
        return command.ExecuteNonQuery();
    });

    [Fact]
    public async Task Each_users_quiet_hours_move_to_their_delivery_settings_once()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        WeekSchedule nights = Hours(hour => hour < 6);
        WeekSchedule evenings = Hours(hour => hour >= 22);
        string usera = User(host, "usera"), userb = User(host, "userb"), userd = User(host, "userd"), usere = User(host, "usere"), userf = User(host, "userf");

        Subscribe(host, usera, AllEvents, nights);                                       // one: as it is
        Subscribe(host, usera, Detections, null);
        Subscribe(host, userb, AllEvents, nights);                                       // all alike: as it is
        Subscribe(host, userb, Detections, Hours(hour => hour < 6));
        Subscribe(host, userd, AllEvents, nights);                                       // different: the strictest, logged
        Subscribe(host, userd, Detections, evenings);
        Subscribe(host, usere, AllEvents, null);                                         // none: the defaults
        Subscribe(host, userf, AllEvents, nights);                                       // her own already: kept
        DeliverySettingsStore delivery = host.Services.GetRequiredService<DeliverySettingsStore>();
        delivery.Save(userf, DeliverySettings.Default with { QuietHours = evenings, TimeZone = "Europe/Berlin" });
        Again(host);

        QuietHoursMove move = host.Services.GetRequiredService<QuietHoursMigration>().Run()!;

        Assert.Equal(3, move.Moved);
        Assert.Equal([(userd, 2)], move.Merged);
        Assert.Equal(nights.Days, delivery.Of(usera).QuietHours!.Days);
        Assert.Null(delivery.Of(usera).TimeZone);
        Assert.Equal(nights.Days, delivery.Of(userb).QuietHours!.Days);
        Assert.Equal(Hours(hour => hour < 6 || hour >= 22).Days, delivery.Of(userd).QuietHours!.Days);
        Assert.Equal(DeliverySettings.Default, delivery.Of(usere));
        Assert.Equal(evenings.Days, delivery.Of(userf).QuietHours!.Days);
        Assert.Equal("Europe/Berlin", delivery.Of(userf).TimeZone);

        // Once: a second run does nothing.
        Assert.Null(host.Services.GetRequiredService<QuietHoursMigration>().Run());
    }
}
