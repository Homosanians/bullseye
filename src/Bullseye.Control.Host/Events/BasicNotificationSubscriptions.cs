using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// The camera's address, as the box resolved it when it subscribed, and the box's own address on the way to it: the address the camera's
/// notifications must come from, and the one they are sent to.
/// </summary>
public sealed record CameraRoute(IPAddress Camera, IPAddress Local);

/// <summary>Finds a camera's <see cref="CameraRoute"/> from its device service, or null when there is none. The product's resolves and asks the system's routes; a test's is a fake.</summary>
public delegate Task<CameraRoute?> CameraRouteFinder(Uri deviceService, CancellationToken cancellation);

/// <summary>
/// The Basic Notification subscriptions the box holds open (Task 36): for a camera that refuses PullPoint, the camera posts to
/// <c>POST api/v1/camera-events/{subscriptionId}</c>, the one route a camera's network reaches without a session.
/// <para>
/// Each subscription has an id of 32 random bytes (base64url), made when it is made and held here and by its loop only: it is not stored,
/// logged or answered. A notification is taken when the id is live and the sender is the camera it was made for; it then waits in the
/// subscription's inbox for the loop, which reads it as it reads a pull. Ending the subscription ends the id.
/// </para>
/// </summary>
public sealed class BasicNotificationSubscriptions(Func<int?> httpPort, CameraRouteFinder findRoute, bool behindProxy = false)
{
    /// <summary>True when the box runs behind a reverse proxy: there is no Basic Notification, and the path says why.</summary>
    public bool BehindProxy { get; } = behindProxy;

    /// <summary>The route's path below the base, without the id.</summary>
    public const string RoutePath = "/api/v1/camera-events";

    /// <summary>The largest notification body taken, in bytes.</summary>
    public const int MaxBody = 64 * 1024;

    /// <summary>How many notifications wait for the loop at most; more are dropped and counted as unreadable.</summary>
    public const int MaxQueued = 1024;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, BasicNotificationSubscription> _live = new(StringComparer.Ordinal);

    /// <summary>
    /// The plain-HTTP port a camera posts to, or null when the box does not take notifications over HTTP: it binds nothing, or it is behind a
    /// reverse proxy, whose plain port serves the proxy alone.
    /// </summary>
    public int? HttpPort => httpPort();

    /// <summary>Finds where a camera is and how the box reaches it.</summary>
    public CameraRouteFinder FindRoute { get; } = findRoute ?? throw new ArgumentNullException(nameof(findRoute));

    /// <summary>Makes a new id for one subscription of <paramref name="cameraId"/>, whose notifications must come from <paramref name="camera"/>.</summary>
    public BasicNotificationSubscription Register(string cameraId, IPAddress camera)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        ArgumentNullException.ThrowIfNull(camera);
        lock (_gate)
        {
            string id;
            do
            {
                id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            }
            while (_live.ContainsKey(id));

            var subscription = new BasicNotificationSubscription(this, id, cameraId, Normal(camera));
            _live[id] = subscription;
            return subscription;
        }
    }

    /// <summary>The live subscription with this id whose camera is <paramref name="sender"/>, or null: an unknown id, an ended one and a wrong sender are one answer.</summary>
    public BasicNotificationSubscription? Find(string id, IPAddress? sender)
    {
        if (sender is null || string.IsNullOrEmpty(id))
        {
            return null;
        }

        IPAddress from = Normal(sender);
        lock (_gate)
        {
            return _live.TryGetValue(id, out BasicNotificationSubscription? found) && found.Camera.Equals(from) ? found : null;
        }
    }

    /// <summary>How many subscriptions are live.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _live.Count;
            }
        }
    }

    internal void Remove(BasicNotificationSubscription subscription)
    {
        lock (_gate)
        {
            if (_live.TryGetValue(subscription.Id, out BasicNotificationSubscription? found) && ReferenceEquals(found, subscription))
            {
                _live.Remove(subscription.Id);
            }
        }
    }

    /// <summary>
    /// The product's <see cref="CameraRouteFinder"/>: the device service's host, resolved now (a name is looked up; the first address is
    /// taken), and the local address the system would send from to reach it. Nothing is sent: a datagram socket is only connected. Null
    /// when the name does not resolve or there is no route.
    /// </summary>
    public static async Task<CameraRoute?> FindRouteAsync(Uri deviceService, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        try
        {
            IPAddress? camera = deviceService.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 && IPAddress.TryParse(deviceService.DnsSafeHost, out IPAddress? literal)
                ? literal
                : (await Dns.GetHostAddressesAsync(deviceService.DnsSafeHost, cancellation).ConfigureAwait(false)).FirstOrDefault();
            if (camera is null)
            {
                return null;
            }

            camera = Normal(camera);
            using var socket = new Socket(camera.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(camera, deviceService.Port is > 0 and <= 65535 ? deviceService.Port : 80));
            return socket.LocalEndPoint is IPEndPoint { Address: { } local } && !local.Equals(IPAddress.Any) && !local.Equals(IPAddress.IPv6Any)
                ? new CameraRoute(camera, Normal(local))
                : null;
        }
        catch (SocketException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>An IPv4 address the dual-stack listener gives as <c>::ffff:a.b.c.d</c> is <c>a.b.c.d</c>, as <c>ClientAddress</c> gives it.</summary>
    private static IPAddress Normal(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}

/// <summary>
/// One Basic Notification subscription's id and inbox. The route puts what a camera posted in; the loop takes it out as it takes a pull.
/// Disposing it ends the id at once.
/// </summary>
public sealed class BasicNotificationSubscription : IDisposable
{
    private readonly BasicNotificationSubscriptions _owner;
    private readonly Lock _gate = new();
    private readonly List<CameraNotification> _queue = [];
    private int _unreadable;
    private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal BasicNotificationSubscription(BasicNotificationSubscriptions owner, string id, string cameraId, IPAddress camera)
    {
        _owner = owner;
        Id = id;
        CameraId = cameraId;
        Camera = camera;
    }

    /// <summary>The id in the consumer address. Never logged or answered.</summary>
    public string Id { get; }

    public string CameraId { get; }

    /// <summary>The only address this subscription's notifications are taken from.</summary>
    public IPAddress Camera { get; }

    /// <summary>The consumer address handed to the camera: <c>http://{local}:{port}/api/v1/camera-events/{id}</c>.</summary>
    public Uri ConsumerAt(IPAddress local, int port)
    {
        ArgumentNullException.ThrowIfNull(local);
        return new UriBuilder(Uri.UriSchemeHttp, local.ToString(), port, $"{BasicNotificationSubscriptions.RoutePath}/{Id}").Uri;
    }

    /// <summary>Puts what one post said in the inbox; beyond <see cref="BasicNotificationSubscriptions.MaxQueued"/> it is counted as unreadable.</summary>
    public void Deliver(PullMessagesResult posted)
    {
        ArgumentNullException.ThrowIfNull(posted);
        lock (_gate)
        {
            int room = Math.Max(0, BasicNotificationSubscriptions.MaxQueued - _queue.Count);
            _queue.AddRange(posted.Notifications.Take(room));
            _unreadable += posted.Unreadable + Math.Max(0, posted.Notifications.Count - room);
            _signal.TrySetResult();
        }
    }

    /// <summary>Waits up to <paramref name="timeout"/> (on <paramref name="time"/>) for what was posted, at most <paramref name="limit"/> notifications.</summary>
    public async Task<PullMessagesResult> PullAsync(TimeSpan timeout, int limit, TimeProvider time, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(time);
        Task signal;
        lock (_gate)
        {
            if (Take(limit) is { } ready)
            {
                return ready;
            }

            _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            signal = _signal.Task;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Task delay = Task.Delay(timeout, time, stop.Token);
        await Task.WhenAny(signal, delay).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Take(limit) ?? new PullMessagesResult([], 0);
        }
    }

    /// <summary>Ends the id: a post with it is refused from now on.</summary>
    public void Dispose() => _owner.Remove(this);

    private PullMessagesResult? Take(int limit)
    {
        if (_queue.Count == 0 && _unreadable == 0)
        {
            return null;
        }

        List<CameraNotification> taken = [.. _queue.Take(Math.Max(1, limit))];
        _queue.RemoveRange(0, taken.Count);
        int unreadable = _unreadable;
        _unreadable = 0;
        return new PullMessagesResult(taken, unreadable);
    }
}
