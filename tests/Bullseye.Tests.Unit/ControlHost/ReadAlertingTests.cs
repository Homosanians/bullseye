using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A read an uncalibrated reader made (its event's <see cref="FilterEvent.UncalibratedKey"/>) is matched by search, the feed and the explain
/// view, and by no reading that alerts: a notice, a rule's verdict, an autotrack start (<see cref="ReadAlerting"/>). Plates are synthetic.
/// </summary>
public sealed class ReadAlertingTests
{
    private const string Plate = "QX7KZ93";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private static Dictionary<string, string> ReadData(string? objectId, bool uncalibrated)
    {
        var data = new Dictionary<string, string>(StringComparer.Ordinal) { [TextMatchCondition.DataKey] = Plate, [ListMatchCondition.DataKey] = """["list-1"]""" };
        if (objectId is not null)
        {
            data[FilterEvent.ObjectKey] = objectId;
        }

        if (uncalibrated)
        {
            data[FilterEvent.UncalibratedKey] = "true";
        }

        return data;
    }

    [Fact]
    public void Read_conditions_refuse_an_uncalibrated_read_only_when_the_reading_can_alert()
    {
        var reading = new FilterContext([], TimeZoneInfo.Utc);
        var alerting = reading with { Alerting = true };
        var calibrated = new FilterEvent("e1", "gate", "server_analytics", "plate", DateTimeOffset.UnixEpoch, [], ReadData(null, uncalibrated: false));
        var uncalibrated = calibrated with { Data = ReadData(null, uncalibrated: true) };
        FilterCondition[] conditions = [new TextMatchCondition(Plate), new ListMatchCondition(["list-1"])];

        foreach (EventCondition condition in conditions.Cast<EventCondition>())
        {
            Assert.True(condition.Passes(calibrated, alerting));
            Assert.True(condition.Passes(uncalibrated, reading));
            Assert.False(condition.Passes(uncalibrated, alerting));
        }

        // The explain view reads without alerting: it shows the read as matching.
        Assert.All(FilterExplain.Check(new FilterConditions([.. conditions]), uncalibrated, reading), check => Assert.Equal(ConditionCheck.Matched, check.State));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task A_text_match_subscription_is_told_of_a_calibrated_read_and_never_of_an_uncalibrated_one(bool uncalibrated, int told)
    {
        AlertWalk walk = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions);
        await using AlertWalk owned = walk;
        IServiceProvider services = walk.Host.Services;
        UserRecord usera = services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("usera", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            FilterMigration.Copy(connection, transaction, now, new Dictionary<string, string>());
            FilterFactsBackfill.Fill(connection, transaction, now);
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM subscriptions; DELETE FROM meta WHERE key IN ('{SubscriptionMigration.DoneKey}', '{SubscriptionMigration.ArmedOnlyKey}');";
            return command.ExecuteNonQuery();
        });
        Assert.NotNull(services.GetRequiredService<SubscriptionMigration>().Run());
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(usera.Id, "Grey van by its plate", new FilterConditions([new TextMatchCondition(Plate)]));
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(now, Random), usera.Id, filter!.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        {
            FollowsLevel = true,
            Nudge = 0,
        }));

        await walk.WalkAsync(walk.Track("confirmed", 1));
        var read = new BoxEvent("plate-1", AnalysisSources.ServerAnalytics, "plate", "gate", EventSeverity.Info, walk.Host.Time.GetUtcNow(), null, "Licence plates: read",
            ReadData(walk.ObjectOf(1).Id, uncalibrated));
        await walk.HandleAsync(new EventChange(read, EventPhase.Started));

        Assert.Equal(told, services.GetRequiredService<NoticeLogStore>().ForEvent(read.Id, usera.Id, 50).Count(row => row.FilterId == filter.Id));
    }

    [Fact]
    public async Task A_rule_s_filter_passes_a_calibrated_read_and_not_an_uncalibrated_one()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        Filter filter = host.Services.GetRequiredService<FilterStore>().AddPublic("admin", "Grey van by its plate", new FilterConditions([new TextMatchCondition(Plate)])).Filter!;
        using (HttpResponseMessage made = await host.Client.PostAsJsonAsync($"api/v1/filters/{filter.Id}/rules", new { kind = "keep_footage" }))
        {
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        }

        EventRules rules = host.Services.GetRequiredService<EventRules>();
        DateTimeOffset now = host.Time.GetUtcNow();
        BoxEvent Read(string id, bool uncalibrated) =>
            new(id, AnalysisSources.ServerAnalytics, "plate", "gate", EventSeverity.Info, now, null, "Licence plates: read", ReadData(null, uncalibrated));

        Assert.Contains(filter.Id, rules.NoteFull(Read("plate-1", uncalibrated: false)).Filters);
        Assert.DoesNotContain(filter.Id, rules.NoteFull(Read("plate-2", uncalibrated: true)).Filters);
    }
}
