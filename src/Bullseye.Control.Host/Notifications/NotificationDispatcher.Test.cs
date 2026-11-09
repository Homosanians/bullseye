using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Notifications;

/// <summary>What one subscription's test came to: the channels it reached and failed on, and why none, when none.</summary>
public sealed record SubscriptionTestResult(int Sent, int Failed, string? Problem);

public sealed partial class NotificationDispatcher
{
    /// <summary>The trigger, event id and phase a test notice is marked by: it belongs to no event and is never in the notice log.</summary>
    public const string TestMark = "test";

    /// <summary>
    /// Sends one notice of <paramref name="subscription"/>, marked as a test, to its own user only (the Notifications tab's
    /// "Send a test"). It goes the way a real notice of that subscription would: the delivery pipeline plans its channels (the level's in
    /// Settings, the subscription's override, quiet hours and pause, the modules' steps, the critical guarantee), and a held or paused plan is
    /// said, not sent. Not written to the notice log: a test is not a notice of the filter's, so it never counts as one.
    /// </summary>
    public async Task<SubscriptionTestResult> SendTestAsync(UserRecord user, Subscription subscription, Filter filter, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(filter);
        // At the level a real notice of it goes at: the filter's urgency with its nudge.
        subscription = EffectiveOne(subscription);
        DateTimeOffset now = _time.GetUtcNow();
        if (subscription.Paused(now))
        {
            return new SubscriptionTestResult(0, 0, "Not sent: this notification is paused.");
        }

        DeliverySettings delivery = DeliveryOf(user.Id);
        var e = new BoxEvent(TestMark, EventSources.System, TestMark, null, EventSeverity.Info, now, now, "A test notice.", new Dictionary<string, string>());
        DeliveryPlan plan = _pipeline.Plan(new DeliveryRequest(user.Id, subscription, filter, subscription.Level, e, now, delivery,
            SettingTimeZones.Find(delivery.TimeZone), _settings.ResolveGlobal().Settings.TimeZone, ChannelNames));
        if (!NoticeDeliveries.Goes(plan.Outcome))
        {
            return new SubscriptionTestResult(0, 0, plan.Outcome == NoticeDelivery.Held
                ? "Not sent: your quiet hours are on now."
                : "Not sent: your notifications are paused.");
        }

        INotificationChannel[] wanted = [.. _channels.Values.Where(channel =>
            plan.Channels.Contains(channel.Name, StringComparer.Ordinal) && channel.UnavailableReason(user) is null)];
        if (wanted.Length == 0)
        {
            return new SubscriptionTestResult(0, 0, "Not sent: none of its channels can reach you.");
        }

        Notice notice = NoticeTexts.TestOf(TestNameOf(filter), now) with { Silent = plan.Outcome == NoticeDelivery.Silent };
        int sent = 0;
        int failed = 0;
        foreach (INotificationChannel channel in wanted)
        {
            DeliveryResult result;
            try
            {
                using var limit = new CancellationTokenSource(SendLimit, _time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
                result = await channel.DeliverAsync(user, notice, linked.Token).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A channel that throws is a test that failed; only the kind of exception is kept.
            catch (Exception error) when (error is not OperationCanceledException || !cancellation.IsCancellationRequested)
#pragma warning restore CA1031
            {
                ControlLog.NotificationChannelThrew(_logger, channel.Name, "-", error.GetType().Name);
                result = new DeliveryResult(DeliveryOutcome.Failed, null);
            }

            bool went = result.Outcome == DeliveryOutcome.Sent;
            ControlLog.NotificationTested(_logger, user.Id, channel.Name, went ? "sent" : "failed");
            if (went)
            {
                sent++;
            }
            else
            {
                failed++;
            }
        }

        return new SubscriptionTestResult(sent, failed, failed > 0 && sent == 0 ? "The test notification could not be sent." : null);
    }

    /// <summary>The filter's name as a test notice says it; a camera event's own row has no name of its own yet, so it is said generally.</summary>
    private static string? TestNameOf(Filter filter) =>
        SystemFilters.TriggerOf(filter.BuiltIn) is { } trigger && SystemFilters.NameOf(trigger) == trigger ? null : filter.Name;
}
