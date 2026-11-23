using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Events;

/// <summary>Which camera events are taken from, and the login to do it with. Not a record: a record prints every member.</summary>
public sealed class CameraEventTarget(Uri deviceService, string userName, string password)
{
    public Uri DeviceService { get; } = deviceService ?? throw new ArgumentNullException(nameof(deviceService));

    public string UserName { get; } = userName ?? throw new ArgumentNullException(nameof(userName));

    public string Password { get; } = password ?? throw new ArgumentNullException(nameof(password));

    public override string ToString() => nameof(CameraEventTarget);
}

/// <summary>One PullPoint subscription of a camera: what the watch needs of it, so that the loop is tested against a camera that is not there.</summary>
public interface IEventPullPoint
{
    /// <summary>Waits up to <paramref name="timeout"/> for notifications, at most <paramref name="limit"/>.</summary>
    Task<PullMessagesResult> PullAsync(TimeSpan timeout, int limit, CancellationToken cancellation);

    /// <summary>How long the camera said the subscription lives when it was made; null when it did not say.</summary>
    TimeSpan? Life => null;

    /// <summary>Asks the camera to keep the subscription <paramref name="termination"/> more; returns how long it says it now lives, or null when it does not say.</summary>
    Task<TimeSpan?> RenewAsync(TimeSpan termination, CancellationToken cancellation);

    /// <summary>Asks for the state of every property again (Initialized messages).</summary>
    Task SynchronizeAsync(CancellationToken cancellation);

    Task UnsubscribeAsync(CancellationToken cancellation);
}

/// <summary>A camera that was reached, logged in to, and found to have an events service. Disposing it closes the connection.</summary>
public interface ICameraEventSession : IDisposable
{
    /// <summary>The manufacturer string of <c>GetDeviceInformation</c>, which picks the topic map's vendor entry; empty when the camera did not say.</summary>
    string Manufacturer { get; }

    /// <summary>
    /// The ONVIF profiles the camera claims in its scopes, by letter ("S", "T", "M"); null when it would not say. What a camera's
    /// panel tells about where its events come from.
    /// </summary>
    IReadOnlyList<string>? Profiles => null;

    /// <summary>
    /// The fault code of the camera's last refusal of a subscription, as the camera wrote it (untrusted: cut down before any log); null when
    /// it gave none. Says why a new subscription failed.
    /// </summary>
    string? RefusalCode => null;

    /// <summary>Opens a PullPoint subscription lasting <paramref name="termination"/> unless renewed. Null when the camera refuses PullPoint.</summary>
    Task<IEventPullPoint?> SubscribeAsync(TimeSpan termination, CancellationToken cancellation);

    /// <summary>
    /// Opens a Basic Notification subscription lasting <paramref name="termination"/> unless renewed: the camera posts to
    /// <paramref name="consumer"/>. Null when the camera refuses it (a fault). A camera that offers none, by default.
    /// </summary>
    Task<IBasicSubscription?> SubscribeBasicAsync(Uri consumer, TimeSpan termination, CancellationToken cancellation) =>
        Task.FromResult<IBasicSubscription?>(null);
}

/// <summary>One Basic Notification subscription, as the camera holds it: what the loop asks of it. Its notifications come by the route.</summary>
public interface IBasicSubscription
{
    /// <summary>How long the camera said the subscription lives when it was made; null when it did not say.</summary>
    TimeSpan? Life => null;

    /// <summary>Asks the camera to keep the subscription <paramref name="termination"/> more; returns how long it says it now lives, or null when it does not say.</summary>
    Task<TimeSpan?> RenewAsync(TimeSpan termination, CancellationToken cancellation);

    /// <summary>Asks for the state of every property again (Initialized messages), posted like any notification.</summary>
    Task SynchronizeAsync(CancellationToken cancellation);

    Task UnsubscribeAsync(CancellationToken cancellation);
}

/// <summary>
/// Reaches a camera and finds its events service. Null when the camera has none; throws <see cref="OnvifException"/> when it cannot be
/// reached or refuses the login. The product's goes through the connector that judges certificates; a test's is a fake.
/// </summary>
public delegate Task<ICameraEventSession?> CameraEventsConnect(CameraEventTarget target, CancellationToken cancellation);

/// <summary>
/// How far each camera's clock is from the box's (camera minus box), as the camera clock watch measured it. Null for a camera
/// whose offset is not known, whose events are then dated by their arrival.
/// </summary>
public interface ICameraClockOffsets
{
    TimeSpan? OffsetOf(string cameraId);
}

/// <summary>The offsets the camera clock watch (Task 34) measured, for dating events.</summary>
public sealed class CameraClockOffsets(Time.CameraClockWatch clocks) : ICameraClockOffsets
{
    public TimeSpan? OffsetOf(string cameraId) => clocks.OffsetOf(cameraId);
}

/// <summary>The real connection to a camera's events: the project's ONVIF client over the connector that judges certificates.</summary>
public sealed class OnvifCameraEvents(OnvifConnector connect, TimeProvider time, ILoggerFactory loggers)
{
    /// <summary>
    /// The most the read of the camera's profiles may take: it only feeds a panel's (i), so it leaves the connect most of its call
    /// limit for the subscription.
    /// </summary>
    public static readonly TimeSpan ScopesLimit = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The ONVIF profiles the camera claims, or null when it does not answer within <see cref="ScopesLimit"/> or the read fails in any
    /// way but a refused login: only a panel's (i) needs them, so they never cost the camera its events. The connect's own
    /// cancellation still cancels.
    /// </summary>
    private async Task<IReadOnlyList<string>?> ClaimedProfilesAsync(OnvifClient client, CancellationToken cancellation)
    {
        using var limit = new CancellationTokenSource(ScopesLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
        try
        {
            return await client.GetClaimedProfilesAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OnvifException error) when (!error.IsLoginRefused)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    public async Task<ICameraEventSession?> OpenAsync(CameraEventTarget target, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(target);
        HttpClient http = CameraNetwork.Client(connect(target.DeviceService));
        try
        {
            var client = new OnvifClient(http, target.DeviceService, time, loggers.CreateLogger<OnvifClient>());
            await client.SyncClockAsync(cancellation).ConfigureAwait(false);
            client.SetCredentials(target.UserName, target.Password);
            string manufacturer = string.Empty;
            try
            {
                manufacturer = (await client.GetDeviceInformationAsync(cancellation).ConfigureAwait(false)).Manufacturer;
            }
            catch (OnvifException error) when (error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus or OnvifFailure.UnreadableReply && !error.IsLoginRefused)
            {
                // A camera that will not say who it is still has events; the generic entry of the topic map serves it.
            }

            IReadOnlyList<string>? profiles = await ClaimedProfilesAsync(client, cancellation).ConfigureAwait(false);

            Uri? service = await client.GetEventServiceAsync(cancellation).ConfigureAwait(false);
            if (service is null)
            {
                http.Dispose();
                return null;
            }

            return new Session(client, service, http, manufacturer, profiles);
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    private sealed class Session(OnvifClient client, Uri service, HttpClient http, string manufacturer, IReadOnlyList<string>? profiles) : ICameraEventSession
    {
        public string Manufacturer { get; } = manufacturer;

        public IReadOnlyList<string>? Profiles { get; } = profiles;

        public string? RefusalCode { get; private set; }

        public async Task<IEventPullPoint?> SubscribeAsync(TimeSpan termination, CancellationToken cancellation)
        {
            try
            {
                return new PullPoint(client, await client.CreatePullPointAsync(service, termination, cancellation).ConfigureAwait(false));
            }
            catch (OnvifException error) when (error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus && !error.IsLoginRefused)
            {
                RefusalCode = error.FaultCode;
                return null;
            }
        }

        public async Task<IBasicSubscription?> SubscribeBasicAsync(Uri consumer, TimeSpan termination, CancellationToken cancellation)
        {
            try
            {
                return new BasicSubscription(client, await client.SubscribeAsync(service, consumer, termination, cancellation).ConfigureAwait(false));
            }
            catch (OnvifException error) when (error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus && !error.IsLoginRefused)
            {
                RefusalCode = error.FaultCode;
                return null;
            }
        }

        public void Dispose() => http.Dispose();
    }

    private sealed class BasicSubscription(OnvifClient client, EventSubscription subscription) : IBasicSubscription
    {
        public TimeSpan? Life => subscription.Life;

        public Task<TimeSpan?> RenewAsync(TimeSpan termination, CancellationToken cancellation) => client.RenewAsync(subscription, termination, cancellation);

        public Task SynchronizeAsync(CancellationToken cancellation) => client.SynchronizeEventsAsync(subscription, cancellation);

        public Task UnsubscribeAsync(CancellationToken cancellation) => client.UnsubscribeAsync(subscription, cancellation);
    }

    private sealed class PullPoint(OnvifClient client, EventSubscription subscription) : IEventPullPoint
    {
        public Task<PullMessagesResult> PullAsync(TimeSpan timeout, int limit, CancellationToken cancellation) =>
            client.PullMessagesAsync(subscription, timeout, limit, cancellation);

        public TimeSpan? Life => subscription.Life;

        public Task<TimeSpan?> RenewAsync(TimeSpan termination, CancellationToken cancellation) => client.RenewAsync(subscription, termination, cancellation);

        public Task SynchronizeAsync(CancellationToken cancellation) => client.SynchronizeEventsAsync(subscription, cancellation);

        public Task UnsubscribeAsync(CancellationToken cancellation) => client.UnsubscribeAsync(subscription, cancellation);
    }
}
