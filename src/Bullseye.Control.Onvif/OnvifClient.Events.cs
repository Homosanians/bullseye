namespace Bullseye.Control.Onvif;

public sealed partial class OnvifClient
{
    /// <summary>
    /// The address of the camera's events service, or null when it has none. Asks <c>GetServices</c> first and, for a camera that
    /// does not know it, <c>GetCapabilities</c>. The address is the camera's word: it is kept on the host this client was
    /// pointed at, and over HTTPS only on that host and port. A refused login and an unreachable camera are
    /// thrown, never taken for "no events".
    /// </summary>
    public async Task<Uri?> GetEventServiceAsync(CancellationToken cancellationToken)
    {
        try
        {
            string services = await PostAsync(_deviceService, OnvifMessages.GetServices, signed: true, cancellationToken).ConfigureAwait(false);
            if (OnvifMessages.ParseServiceAddress(services, EventMessages.EventsWsdl) is { } named)
            {
                return OnDeviceService(named);
            }
        }
        catch (OnvifException error) when (error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus && !error.IsLoginRefused)
        {
            // An older camera has no GetServices.
        }

        try
        {
            string capabilities = await PostAsync(_deviceService, EventMessages.GetEventsCapabilities, signed: true, cancellationToken).ConfigureAwait(false);
            return EventMessages.ParseCapabilityAddress(capabilities) is { } address ? OnDeviceService(address) : null;
        }
        catch (OnvifException error) when (error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus && !error.IsLoginRefused)
        {
            // A camera that refuses the question has no events to ask about.
            return null;
        }
    }

    /// <summary>
    /// Opens a PullPoint subscription that lasts <paramref name="initialTermination"/> unless renewed. Throws <see cref="OnvifException"/>
    /// when the camera refuses (a fault: it has no PullPoint, or no room for another subscription) or does not answer.
    /// </summary>
    public async Task<EventSubscription> CreatePullPointAsync(Uri eventsService, TimeSpan initialTermination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(eventsService);
        string reply = await PostAsync(
            eventsService,
            EventMessages.CreatePullPointSubscription(initialTermination),
            signed: true,
            cancellationToken,
            EventMessages.CreatePullPointAction).ConfigureAwait(false);
        Uri address = EventMessages.ParseSubscriptionAddress(reply)
            ?? throw new OnvifException("The camera's reply names no subscription.") { Failure = OnvifFailure.UnreadableReply };
        return new EventSubscription(OnDeviceService(address)) { Life = EventMessages.ParseLife(reply) };
    }

    /// <summary>
    /// Opens a Basic Notification subscription: the camera posts its notifications to <paramref name="consumer"/> until it is let go or
    /// <paramref name="initialTermination"/> passes unrenewed. <see cref="RenewAsync"/>, <see cref="SynchronizeEventsAsync"/> and
    /// <see cref="UnsubscribeAsync"/> take the subscription this returns. Throws <see cref="OnvifException"/> when the camera refuses
    /// (a fault: it has no Basic Notification, or no room for another subscription) or does not answer.
    /// </summary>
    public async Task<EventSubscription> SubscribeAsync(Uri eventsService, Uri consumer, TimeSpan initialTermination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(eventsService);
        ArgumentNullException.ThrowIfNull(consumer);
        string reply = await PostAsync(
            eventsService,
            EventMessages.Subscribe(consumer, initialTermination),
            signed: true,
            cancellationToken,
            EventMessages.SubscribeAction).ConfigureAwait(false);
        Uri address = EventMessages.ParseSubscriptionAddress(reply)
            ?? throw new OnvifException("The camera's reply names no subscription.") { Failure = OnvifFailure.UnreadableReply };
        return new EventSubscription(OnDeviceService(address)) { Life = EventMessages.ParseLife(reply) };
    }

    /// <summary>Waits up to <paramref name="timeout"/> for the camera's notifications, at most <paramref name="limit"/> of them.</summary>
    public async Task<PullMessagesResult> PullMessagesAsync(EventSubscription subscription, TimeSpan timeout, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return EventMessages.ParsePullMessages(await PostAsync(
            subscription.Address,
            EventMessages.PullMessages(timeout, limit),
            signed: true,
            cancellationToken,
            EventMessages.PullMessagesAction).ConfigureAwait(false));
    }

    /// <summary>
    /// Asks the camera to keep the subscription for <paramref name="termination"/> more. Returns how long the camera says it now lives
    /// (<see cref="EventMessages.ParseLife"/>), or null when its answer does not say.
    /// </summary>
    public async Task<TimeSpan?> RenewAsync(EventSubscription subscription, TimeSpan termination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        string reply = await PostAsync(subscription.Address, EventMessages.Renew(termination), signed: true, cancellationToken, EventMessages.RenewAction).ConfigureAwait(false);
        return EventMessages.ParseLife(reply);
    }

    /// <summary>Ends the subscription, so that the camera does not keep a slot for it.</summary>
    public async Task UnsubscribeAsync(EventSubscription subscription, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        await PostAsync(subscription.Address, EventMessages.Unsubscribe, signed: true, cancellationToken, EventMessages.UnsubscribeAction).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the camera to send the state of every property again, as Initialized messages, to the subscription. Some cameras
    /// send them on their own when a subscription starts and others only when asked. Throws when the camera refuses.
    /// </summary>
    public async Task SynchronizeEventsAsync(EventSubscription subscription, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        await PostAsync(subscription.Address, EventMessages.SetSynchronizationPoint, signed: true, cancellationToken, EventMessages.SynchronizeAction).ConfigureAwait(false);
    }

    /// <summary>The topics the camera says it can send, with the names of their items. For the camera probe.</summary>
    public async Task<IReadOnlyList<AdvertisedTopic>> GetEventTopicsAsync(Uri eventsService, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(eventsService);
        return EventMessages.ParseTopicSet(await PostAsync(
            eventsService,
            EventMessages.GetEventProperties,
            signed: true,
            cancellationToken,
            EventMessages.GetPropertiesAction).ConfigureAwait(false));
    }
}
