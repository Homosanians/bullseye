using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;

namespace Bullseye.Control.Domain.Notifications;

/// <summary>
/// What a delivery step reads (urgency and visible exceptions): whose notice, by which subscription and filter, at which
/// level, about which event, when; the user's delivery settings and zones; and every channel the box can send by.
/// </summary>
public sealed record DeliveryRequest(
    string UserId,
    Subscription Subscription,
    Filter Filter,
    NoticeLevel Level,
    BoxEvent Event,
    DateTimeOffset Now,
    DeliverySettings Settings,
    TimeZoneInfo? UserZone,
    TimeZoneInfo BoxZone,
    IReadOnlyList<string> Channels);

/// <summary>Where a notice goes so far: the channels, and what is done with it.</summary>
public sealed record DeliveryPlan(IReadOnlyList<string> Channels, NoticeDelivery Outcome)
{
    /// <summary>True when the notice goes out (as usual or silent) by at least one channel.</summary>
    public bool Goes => Channels.Count > 0 && NoticeDeliveries.Goes(Outcome);
}

/// <summary>
/// One step of the delivery pipeline. The steps run in their order, each taking the plan so far and giving the next.
/// The built-in steps hold the slots 100 (the level's channels in Settings), 200 (the subscription's override) and 300 (quiet hours and
/// pause); the critical guarantee always runs last. A module adds a step through its manifest's <c>deliverySteps</c>, at a slot
/// of its own from 1 to 999; the core never names a module.
/// </summary>
public interface IDeliveryPolicy
{
    /// <summary>The step's id: a built-in's name, or the id its module's manifest declares it by.</summary>
    string Id { get; }

    DeliveryPlan Apply(DeliveryRequest request, DeliveryPlan plan);
}

/// <summary>The built-in steps and the run of a pipeline. Pure.</summary>
public static class DeliveryPolicies
{
    public const int LevelTableOrder = 100;
    public const int OverrideOrder = 200;
    public const int QuietAndPauseOrder = 300;

    /// <summary>The slots a module's step may take: any but the built-ins'. Two modules may share a slot: they run by module id (additive points).</summary>
    public const int FirstModuleSlot = 1;
    public const int LastModuleSlot = 999;

    public static bool IsBuiltInSlot(int order) => order is LevelTableOrder or OverrideOrder or QuietAndPauseOrder;

    /// <summary>The built-in steps with their slots, in order.</summary>
    public static IReadOnlyList<(int Order, IDeliveryPolicy Step)> BuiltIn { get; } =
    [
        (LevelTableOrder, new LevelTable()),
        (OverrideOrder, new SubscriptionOverride()),
        (QuietAndPauseOrder, new QuietHoursAndPause()),
    ];

    /// <summary>The channels a subscription's notice goes by before quiet hours, pause and any module: its override, else its level's.</summary>
    public static IReadOnlyList<string> BaseChannels(DeliveryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        // The one place that decides a subscription's channels (Subscription.Resolved), kept to the channels the box sends by.
        return [.. request.Subscription.Resolved(request.Settings, request.Channels).Where(channel => request.Channels.Contains(channel, StringComparer.Ordinal))];
    }

    /// <summary>
    /// Runs the steps in their order, then the critical guarantee. A step that throws is passed over: the plan stays as it was before it,
    /// <paramref name="failed"/> is told, and the rest run (a module never brings Bullseye down).
    /// </summary>
    public static DeliveryPlan Run(IEnumerable<(int Order, IDeliveryPolicy Step)> steps, DeliveryRequest request, Action<IDeliveryPolicy, Exception>? failed = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(request);
        var plan = new DeliveryPlan([], NoticeDelivery.Sent);
        foreach ((_, IDeliveryPolicy step) in steps.OrderBy(step => step.Order))
        {
            try
            {
                plan = step.Apply(request, plan) ?? plan;
            }
#pragma warning disable CA1031 // Any step may fail in any way; the notice must still be planned by the others.
            catch (Exception error)
#pragma warning restore CA1031
            {
                failed?.Invoke(step, error);
            }
        }

        return CriticalGuarantee(request, plan);
    }

    /// <summary>
    /// The last word on every plan. Its channels are only channels the box sends by (a step may name one that does not exist). Critical always
    /// arrives: never held, paused or silent, and by its base channels when the steps left it none the box sends by. A plan
    /// with no channel at all is <see cref="NoticeDelivery.NoChannel"/>.
    /// </summary>
    public static DeliveryPlan CriticalGuarantee(DeliveryRequest request, DeliveryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        plan = plan with { Channels = [.. (plan.Channels ?? []).Where(channel => request.Channels.Contains(channel, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal)] };
        if (Urgencies.TimingLevel(request.Subscription, request.Level) == NoticeLevel.Critical)
        {
            plan = new DeliveryPlan(plan.Channels.Count > 0 ? plan.Channels : BaseChannels(request), NoticeDelivery.Sent);
        }

        return plan.Channels.Count == 0 ? plan with { Outcome = NoticeDelivery.NoChannel } : plan;
    }

    /// <summary>Slot 100: the channels the user's Settings give the level.</summary>
    public sealed class LevelTable : IDeliveryPolicy
    {
        public string Id => "level_table";

        public DeliveryPlan Apply(DeliveryRequest request, DeliveryPlan plan)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(plan);
            // The level's row, for every subscription (an override replaces it at slot 200), read the one way Subscription.Resolved reads it.
            return plan with { Channels = BaseChannels(request with { Subscription = request.Subscription with { FollowsLevel = true } }) };
        }
    }

    /// <summary>Slot 200: a subscription with channels of its own (a visible override) goes by those instead.</summary>
    public sealed class SubscriptionOverride : IDeliveryPolicy
    {
        public string Id => "subscription_override";

        public DeliveryPlan Apply(DeliveryRequest request, DeliveryPlan plan)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(plan);
            return request.Subscription.FollowsLevel ? plan : plan with { Channels = BaseChannels(request) };
        }
    }

    /// <summary>Slot 300: pause all and quiet hours (<see cref="DeliverySettings.Decide"/>).</summary>
    public sealed class QuietHoursAndPause : IDeliveryPolicy
    {
        public string Id => "quiet_hours_and_pause";

        public DeliveryPlan Apply(DeliveryRequest request, DeliveryPlan plan)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(plan);
            return plan with { Outcome = request.Settings.Decide(Urgencies.TimingLevel(request.Subscription, request.Level), request.Now, request.UserZone, request.BoxZone) };
        }
    }
}
