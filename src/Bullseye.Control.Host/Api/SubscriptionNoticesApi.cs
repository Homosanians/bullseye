using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// One filter's notices to the signed-in user (<c>GET subscriptions/mine/activity</c>): how many today, on the user's wall clock (their
/// delivery settings' zone, else the box's), counting each event's change once, and when the last was.
/// </summary>
public sealed record SubscriptionActivityModel(string FilterId, int Today, DateTimeOffset LastAt);

/// <summary>The answer of <c>POST subscriptions/{id}/test</c>: the channels the test reached and failed on, and why none, when none.</summary>
public sealed record SubscriptionTestModel(int Sent, int Failed, string? Problem);

/// <summary>
/// The Notifications tab's own routes, add-only beside the filters routes: each subscription's notices today and the last
/// one's time, and "Send a test", which sends one notice marked as a test through the real delivery pipeline to the caller only. Both are for
/// the signed-in user's own subscriptions; none takes a user id, and an admin's call is no different.
/// </summary>
public static class SubscriptionNoticesApi
{
    /// <summary>One test per user in this time: a test goes out by real channels, so it is never a way to flood a device or an inbox.</summary>
    public static readonly TimeSpan TestEvery = TimeSpan.FromSeconds(10);

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("subscriptions/mine/activity", MyActivity)
            .WithName("MySubscriptionActivity").WithTags("Filters")
            .WithDescription("For each filter that noticed the signed-in user: how many notices today (their zone) and when the last was.")
            .RequireAccess(AccessAction.UseApp)
            .Produces<IReadOnlyList<SubscriptionActivityModel>>();

        api.MapPost("subscriptions/{id}/test", TestAsync)
            .WithName("TestSubscription").WithTags("Filters")
            .WithDescription("Sends one notice of the signed-in user's own subscription, marked as a test, through the delivery pipeline to them only. Audited; one per user every 10 s.")
            .RequireAccess(AccessAction.UseApp)
            .Produces<SubscriptionTestModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    private static IResult MyActivity(HttpContext context, NoticeLogStore log, DeliverySettingsStore delivery, SettingsStore settings, TimeProvider time)
    {
        string userId = context.Principal()!.User.Id;
        TimeZoneInfo zone = SettingTimeZones.Find(delivery.Of(userId).TimeZone) ?? settings.ResolveGlobal().Settings.TimeZone;
        DateTime local = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).Date;
        var midnight = new DateTimeOffset(local, zone.GetUtcOffset(local));
        return Results.Ok(log.Activity(userId, midnight).Select(row => new SubscriptionActivityModel(row.FilterId, row.Since, row.Last)).ToList());
    }

    private static async Task<IResult> TestAsync(
        string id, HttpContext context, SubscriptionStore subscriptions, FilterStore filters, NotificationDispatcher dispatcher, SubscriptionTestGate gate,
        TimeProvider time)
    {
        UserRecord user = context.SignedInUser()!;
        // Only the caller's own: anyone else's, an admin's call included, is as missing as one that is not there.
        if (subscriptions.Find(id) is not { } subscription || subscription.UserId != user.Id
            || filters.Find(subscription.FilterId) is not { } filter || !FiltersApi.Usable(filter, user.Id))
        {
            return Problems.Missing("The subscription");
        }

        if (gate.Wait(user.Id, time.GetUtcNow(), TestEvery) is { } wait)
        {
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyTests, "A test was sent a moment ago", "Ask again in a few seconds.");
        }

        SubscriptionTestResult result = await dispatcher.SendTestAsync(user, subscription, filter, context.RequestAborted).ConfigureAwait(false);
        string outcome = result.Sent > 0 ? "done" : "failed";
        context.Record(context.Audit(AuditActions.NoticeTested, $"{user.Name} sent themselves a test notice of the filter {filter.Name}.", outcome: outcome, target: filter.Id));
        return Results.Ok(new SubscriptionTestModel(result.Sent, result.Failed, result.Problem));
    }
}

/// <summary>When each user last asked for a subscription's test (one gate per host): <see cref="SubscriptionNoticesApi.TestEvery"/> apart.</summary>
public sealed class SubscriptionTestGate
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _last = new(StringComparer.Ordinal);

    /// <summary>Null, and the test counted as asked for now, when it may go; otherwise how long the user still waits.</summary>
    public TimeSpan? Wait(string userId, DateTimeOffset now, TimeSpan every)
    {
        ArgumentNullException.ThrowIfNull(userId);
        lock (_gate)
        {
            if (_last.TryGetValue(userId, out DateTimeOffset last) && now - last < every)
            {
                return every - (now - last);
            }

            _last[userId] = now;
            return null;
        }
    }
}
