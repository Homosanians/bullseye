using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Adoption;

/// <summary>True when a TCP connection to the port opens in a short time. The product's is <see cref="CameraScanner.TcpOpener"/>; a test's answers what the test set.</summary>
public delegate Task<bool> PortOpener(IPAddress address, int port, CancellationToken cancellation);

/// <summary>Sends a WS-Discovery probe by unicast to each address and gathers the replies. The product's is <see cref="WsDiscoveryClient.ProbeUnicastAsync"/>.</summary>
public delegate Task<IReadOnlyList<DiscoveredDevice>> UnicastDiscovery(IReadOnlyList<IPAddress> targets, TimeSpan wait, CancellationToken cancellation);

/// <summary>What a camera found by a scan says it is before a login ("Manufacturer Model"), or null. The product's asks it over ONVIF (<see cref="OnvifCameraReader.IdentifyAsync"/>).</summary>
public delegate Task<string?> CameraIdentity(Uri deviceService, CancellationToken cancellation);

/// <summary>The kinds of scan.</summary>
public enum ScanKind
{
    /// <summary>Every TCP port of one camera, then an ONVIF check of the open ones.</summary>
    Ports,

    /// <summary>Every address of a private network: a unicast WS-Discovery probe, then the known ONVIF ports of those that did not reply.</summary>
    Network,
}

/// <summary>Where a scan is.</summary>
public enum ScanState
{
    Running,
    Done,
    Cancelled,
    Failed,
}

/// <summary>A scan as it is now: <paramref name="Done"/> of <paramref name="Total"/> steps, and the cameras found so far.</summary>
public sealed record ScanSnapshot(ScanKind Kind, ScanState State, long Done, long Total, IReadOnlyList<FoundCamera> Found, IReadOnlyList<int> OpenPorts, string? Message);

/// <summary>
/// The scans a person starts from the wizard when discovery and the known ports find nothing:
/// all the ports of one camera, or all the addresses of one private network. One scan runs at a
/// time per box; a finished one is shown for <see cref="Kept"/>. Every scan is bounded (the
/// connections in flight, the time each may take, the ports and addresses asked) and can be
/// cancelled. Only addresses <see cref="CameraNetwork.MayReach"/> allows are asked: the caller
/// checks the address or range, and the product's opener checks each address again.
/// Cameras found are remembered in the <see cref="DiscoveryCache"/>, so they are adopted by id.
/// </summary>
public sealed class CameraScanner(
    PortOpener open,
    OnvifPortCheck check,
    UnicastDiscovery unicast,
    CameraIdentity identify,
    DiscoveryCache cache,
    Func<Uri, bool> isAdopted,
    TimeProvider time,
    ILogger logger) : IDisposable
{
    /// <summary>The TCP connections a port scan has in flight at most.</summary>
    public const int PortScanParallel = 512;

    /// <summary>The TCP connections a network scan has in flight at most.</summary>
    public const int NetworkParallel = 256;

    /// <summary>The ONVIF checks of open ports in flight at most.</summary>
    public const int OnvifParallel = OnvifPorts.Parallel;

    /// <summary>The most open ports of one camera that are asked whether they are ONVIF.</summary>
    public const int MaxCheckedPorts = 64;

    /// <summary>The most cameras one scan remembers, half of what <see cref="DiscoveryCache"/> holds.</summary>
    public const int MaxFoundPerScan = DiscoveryCache.MaxEntries / 2;

    /// <summary>The highest TCP port.</summary>
    public const int LastPort = 65535;

    /// <summary>How long the product's opener waits for a connection; with <see cref="PortScanParallel"/> a port scan of a host that drops everything takes under a minute.</summary>
    public static readonly TimeSpan ConnectWait = TimeSpan.FromMilliseconds(300);

    /// <summary>How long a network scan listens for unicast discovery replies.</summary>
    public static readonly TimeSpan UnicastWait = TimeSpan.FromSeconds(2);

    /// <summary>How long a finished scan is shown.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromMinutes(15);

    private readonly Lock _gate = new();
    private Scan? _scan;
    private bool _disposed;

    /// <summary>The product's opener: a TCP connect to an address the wizard may reach, given up after <see cref="ConnectWait"/> on <paramref name="clock"/>.</summary>
    public static PortOpener TcpOpener(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return async (address, port, cancellation) =>
        {
            if (!CameraNetwork.MayReach(address))
            {
                throw new CameraAddressRefusedException();
            }

            using var limit = new CancellationTokenSource(ConnectWait, clock);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), linked.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return false;
            }
            catch (SocketException)
            {
                return false;
            }
        };
    }

    /// <summary>The scan running, or the last one while it is kept; null when there is none.</summary>
    public ScanSnapshot? Current()
    {
        lock (_gate)
        {
            if (_scan is null)
            {
                return null;
            }

            if (_scan.State != ScanState.Running && time.GetUtcNow() - _scan.EndedAt > Kept)
            {
                _scan = null;
                return null;
            }

            return _scan.Snapshot();
        }
    }

    /// <summary>Starts a scan of every port of <paramref name="address"/>. Null when a scan is running already.</summary>
    public ScanSnapshot? StartPorts(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return Start(ScanKind.Ports, LastPort, (scan, cancellation) => RunPortsAsync(scan, address, cancellation));
    }

    /// <summary>Starts a scan of the addresses of <paramref name="range"/>. Null when a scan is running already.</summary>
    public ScanSnapshot? StartNetwork(ScanRange range)
    {
        ArgumentNullException.ThrowIfNull(range);
        IPAddress[] hosts = [.. range.Hosts()];
        return Start(ScanKind.Network, hosts.Length, (scan, cancellation) => RunNetworkAsync(scan, hosts, cancellation));
    }

    /// <summary>Starts a scan of the addresses of several ranges, one after the other, each address once. Null when a scan is running already.</summary>
    public ScanSnapshot? StartNetwork(IReadOnlyList<ScanRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        IPAddress[] hosts = [.. ranges.SelectMany(range => range.Hosts()).Distinct()];
        return Start(ScanKind.Network, hosts.Length, (scan, cancellation) => RunNetworkAsync(scan, hosts, cancellation));
    }

    /// <summary>Cancels the scan that runs. False when none runs.</summary>
    public bool Cancel()
    {
        lock (_gate)
        {
            if (_scan is not { State: ScanState.Running })
            {
                return false;
            }

            _scan.Stop.Cancel();
            return true;
        }
    }

    /// <summary>The task of the scan that runs, for a test to wait on; a finished task when none runs.</summary>
    public Task Running()
    {
        lock (_gate)
        {
            return _scan?.Task ?? Task.CompletedTask;
        }
    }

    /// <summary>How long shutting down waits for a cancelled scan to end, so it does not outlive the services it uses.</summary>
    public static readonly TimeSpan StopWait = TimeSpan.FromSeconds(5);

    public void Dispose()
    {
        Scan? scan;
        lock (_gate)
        {
            _disposed = true;
            scan = _scan;
            if (scan is { State: ScanState.Running })
            {
                scan.Stop.Cancel();
            }
        }

        if (scan is null)
        {
            return;
        }

        // Its end is logged and kept; whatever it ended with was handled in RunAsync.
        if (scan.Task.Wait(StopWait, CancellationToken.None))
        {
            scan.Stop.Dispose();
        }
    }

    private ScanSnapshot? Start(ScanKind kind, long total, Func<Scan, CancellationToken, Task> run)
    {
        Scan scan;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_scan is { State: ScanState.Running })
            {
                return null;
            }

            _scan?.Stop.Dispose();
            scan = new Scan(kind, total);
            _scan = scan;
        }

        ControlLog.ScanStarted(logger, kind, total);
        scan.Task = Task.Run(() => RunAsync(scan, run), CancellationToken.None);
        return scan.Snapshot();
    }

    private async Task RunAsync(Scan scan, Func<Scan, CancellationToken, Task> run)
    {
        ScanState state;
        try
        {
            await run(scan, scan.Stop.Token).ConfigureAwait(false);
            state = ScanState.Done;
        }
        catch (OperationCanceledException) when (scan.Stop.IsCancellationRequested)
        {
            state = ScanState.Cancelled;
            scan.Message ??= "The scan was cancelled.";
        }
        catch (Exception error)
        {
            // Nobody waits on a scan: whatever stopped it is shown as its end, never left running.
            state = ScanState.Failed;
            scan.Message = "The scan stopped on an error. Try again.";
            ControlLog.ScanFailed(logger, scan.Kind, error.GetType().Name);
        }

        lock (_gate)
        {
            scan.EndedAt = time.GetUtcNow();
            scan.State = state;
        }

        ControlLog.ScanEnded(logger, scan.Kind, state, scan.FoundCount);
    }

    private async Task RunPortsAsync(Scan scan, IPAddress address, CancellationToken cancellation)
    {
        var opened = new ConcurrentBag<int>();
        int next = 0;
        async Task ConnectAsync(CancellationToken token)
        {
            while (true)
            {
                int port = Interlocked.Increment(ref next);
                if (port > LastPort)
                {
                    return;
                }

                if (await open(address, port, token).ConfigureAwait(false))
                {
                    opened.Add(port);
                }

                scan.Advance();
            }
        }

        await WorkersAsync(PortScanParallel, ConnectAsync, cancellation).ConfigureAwait(false);
        int[] ports = [.. opened.Order()];
        scan.SetOpenPorts(ports);
        int[] asked = [.. ports.Take(MaxCheckedPorts)];
        scan.AddTotal(asked.Length);

        Uri typed = new UriBuilder(Uri.UriSchemeHttp, address.ToString(), 80, DeviceServices.DefaultPath).Uri;
        var onvif = new ConcurrentBag<PortAnswer>();
        var untrusted = new ConcurrentBag<int>();
        int nextAsked = -1;
        async Task CheckAsync(CancellationToken token)
        {
            while (true)
            {
                int index = Interlocked.Increment(ref nextAsked);
                if (index >= asked.Length)
                {
                    return;
                }

                int port = asked[index];
                PortAnswer answer = await check(OnvifPorts.On(typed, port, OnvifPorts.SchemeFor(port)), token).ConfigureAwait(false);
                if (!answer.IsOnvif && answer.Kind is PortAnswerKind.NotOnvif or PortAnswerKind.HttpStatus && OnvifPorts.SchemeFor(port) == Uri.UriSchemeHttp)
                {
                    // A port that speaks TLS answers plain HTTP with garbage or a 400.
                    PortAnswer secure = await check(OnvifPorts.On(typed, port, Uri.UriSchemeHttps), token).ConfigureAwait(false);
                    answer = secure.IsOnvif || secure.Kind == PortAnswerKind.UntrustedCertificate ? secure : answer;
                }

                if (answer.IsOnvif)
                {
                    onvif.Add(answer);
                }
                else if (answer.Kind == PortAnswerKind.UntrustedCertificate)
                {
                    untrusted.Add(port);
                    if (answer.OffersCertificate)
                    {
                        // HTTPS with a certificate the user may check and trust when adding it.
                        onvif.Add(answer);
                    }
                }

                scan.Advance();
            }
        }

        await WorkersAsync(OnvifParallel, CheckAsync, cancellation).ConfigureAwait(false);

        PortAnswer[] found = [.. onvif.OrderBy(answer => answer.Port)];
        foreach (PortAnswer answer in found)
        {
            await RememberAsync(scan, answer, byScan: true, cancellation).ConfigureAwait(false);
        }

        // HTTPS the box would not open is said as such: it may well be the camera's ONVIF.
        int[] secure = [.. untrusted.Order()];
        string tls = secure.Length == 0
            ? string.Empty
            : $" {(secure.Length == 1 ? "Port" : "Ports")} {Shorten(secure)} {(secure.Length == 1 ? "answers" : "answer")} HTTPS, but {(secure.Length == 1 ? "its certificate is" : "their certificates are")} not trusted (or TLS failed).";
        scan.Message = found.Length > 0
            ? $"Found ONVIF on port {string.Join(", ", found.Select(answer => answer.Port))}."
            : ports.Length == 0
                ? "No port is open on that address. Check that the camera is on and that this server can reach it."
                : $"{(ports.Length == 1 ? "Port" : "Ports")} {Shorten(ports)} {(ports.Length == 1 ? "is" : "are")} open, but none answers as ONVIF.{tls} Check that ONVIF is switched on in the camera.";
    }

    /// <summary>
    /// Runs <paramref name="count"/> workers until they end. The first that fails stops the others
    /// (they see their token cancelled) and its error is the one thrown.
    /// </summary>
    private static async Task WorkersAsync(int count, Func<CancellationToken, Task> work, CancellationToken cancellation)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        async Task OneAsync()
        {
            try
            {
                await work(stop.Token).ConfigureAwait(false);
            }
            catch
            {
                await stop.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }

        Task[] workers = [.. Enumerable.Range(0, count).Select(_ => Task.Run(OneAsync, CancellationToken.None))];
        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            // Cancelled because one worker failed: that worker's error is the scan's.
            Exception? failure = workers.Select(worker => worker.Exception?.InnerException).FirstOrDefault(error => error is not null and not OperationCanceledException);
            if (failure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }

            throw;
        }
    }

    private async Task RunNetworkAsync(Scan scan, IPAddress[] range, CancellationToken cancellation)
    {
        // The range was judged as a whole; each address is judged again, which costs nothing at 1024.
        IPAddress[] hosts = [.. range.Where(CameraNetwork.MayReach)];
        scan.AddTotal(hosts.Length - range.Length);
        HashSet<IPAddress> inRange = [.. hosts];
        var replied = new HashSet<IPAddress>();
        foreach (DiscoveredDevice device in await unicast(hosts, UnicastWait, cancellation).ConfigureAwait(false))
        {
            // A reply is a claim anyone on the network can make: it is judged like a multicast one.
            if (!DeviceServices.IsUsable(device.DeviceService) || !CameraNetwork.MayTry(device.DeviceService.Host))
            {
                continue;
            }

            if (IPAddress.TryParse(device.DeviceService.Host.Trim('[', ']'), out IPAddress? host) && inRange.Contains(host) && replied.Add(host))
            {
                scan.Advance();
            }

            if (!isAdopted(device.DeviceService) && scan.FoundCount < MaxFoundPerScan)
            {
                scan.Add(cache.Remember(device.DeviceService, device.Name, device.Hardware, byScan: true));
            }
        }

        // Cameras that do not answer a unicast probe: the known ONVIF ports, a TCP connect first,
        // then the ONVIF check of the open ones only.
        using var connects = new SemaphoreSlim(NetworkParallel);
        IPAddress[] rest = [.. hosts.Where(host => !replied.Contains(host))];
        int next = -1;
        async Task HostsAsync(CancellationToken token)
        {
            while (true)
            {
                int index = Interlocked.Increment(ref next);
                if (index >= rest.Length)
                {
                    return;
                }

                await HostAsync(scan, rest[index], connects, token).ConfigureAwait(false);
                scan.Advance();
            }
        }

        // Each host asks its known ports at once, so this many hosts fill the connections in flight.
        int workers = Math.Max(1, NetworkParallel / OnvifPorts.Known.Count) * 2;
        await WorkersAsync(workers, HostsAsync, cancellation).ConfigureAwait(false);
        int count = scan.FoundCount;
        scan.Message = count switch
        {
            0 => $"No ONVIF camera answered among {hosts.Length} addresses.",
            1 => "Found 1 camera.",
            _ => $"Found {count} cameras.",
        };
    }

    private async Task HostAsync(Scan scan, IPAddress host, SemaphoreSlim connects, CancellationToken cancellation)
    {
        Task<bool>[] attempts = [.. OnvifPorts.Known.Select(async known =>
        {
            await connects.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                return await open(host, known.Port, cancellation).ConfigureAwait(false);
            }
            finally
            {
                connects.Release();
            }
        })];
        bool[] opened = await Task.WhenAll(attempts).ConfigureAwait(false);
        Uri typed = new UriBuilder(Uri.UriSchemeHttp, host.ToString(), 80, DeviceServices.DefaultPath).Uri;
        Uri[] candidates = [.. OnvifPorts.Known.Where((_, index) => opened[index]).Select(known => OnvifPorts.On(typed, known.Port, known.Scheme))];
        if (candidates.Length == 0)
        {
            return;
        }

        PortSearch search = await OnvifPorts.FindAsync(candidates, check, cancellation).ConfigureAwait(false);
        // An HTTPS port with a certificate the box does not trust yet is listed too: adding it shows the certificate.
        if ((search.Found ?? search.Tried.FirstOrDefault(answer => answer.OffersCertificate)) is { } found && !isAdopted(found.DeviceService))
        {
            await RememberAsync(scan, found, byScan: true, cancellation).ConfigureAwait(false);
        }
    }

    private async Task RememberAsync(Scan scan, PortAnswer answer, bool byScan, CancellationToken cancellation)
    {
        // A flood of answers must not push the cameras multicast found out of the cache.
        if (isAdopted(answer.DeviceService) || scan.FoundCount >= MaxFoundPerScan)
        {
            return;
        }

        string? identity = answer.Kind == PortAnswerKind.Onvif ? await identify(answer.DeviceService, cancellation).ConfigureAwait(false) : null;
        scan.Add(cache.Remember(answer.DeviceService, identity, identity, byScan));
    }

    /// <summary>"22, 80, 554" or the first ten and how many more.</summary>
    private static string Shorten(int[] ports) =>
        ports.Length <= 10 ? string.Join(", ", ports) : $"{string.Join(", ", ports.Take(10))} and {ports.Length - 10} more";

    private sealed class Scan(ScanKind kind, long total)
    {
        private readonly Lock _gate = new();
        private readonly List<FoundCamera> _found = [];
        private long _done;
        private long _total = total;
        private int[] _openPorts = [];

        public ScanKind Kind { get; } = kind;

        public CancellationTokenSource Stop { get; } = new();

        public Task Task { get; set; } = Task.CompletedTask;

        public ScanState State { get; set; } = ScanState.Running;

        public DateTimeOffset EndedAt { get; set; }

        public string? Message { get; set; }

        public int FoundCount
        {
            get
            {
                lock (_gate)
                {
                    return _found.Count;
                }
            }
        }

        public void Advance() => Interlocked.Increment(ref _done);

        public void AddTotal(long more) => Interlocked.Add(ref _total, more);

        public void SetOpenPorts(int[] ports)
        {
            lock (_gate)
            {
                _openPorts = ports;
            }
        }

        public void Add(FoundCamera camera)
        {
            lock (_gate)
            {
                // The cap is kept here, under the lock: the checks before a remember are only a shortcut.
                if (_found.Count < MaxFoundPerScan && !_found.Any(known => DeviceServices.SameCamera(known.DeviceService, camera.DeviceService)))
                {
                    _found.Add(camera);
                }
            }
        }

        public ScanSnapshot Snapshot()
        {
            lock (_gate)
            {
                long total = Interlocked.Read(ref _total);
                return new ScanSnapshot(Kind, State, Math.Min(Interlocked.Read(ref _done), total), total, [.. _found], [.. _openPorts], Message);
            }
        }
    }
}
