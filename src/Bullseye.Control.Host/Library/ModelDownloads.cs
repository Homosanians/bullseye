using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Bullseye.Control.Host.Audit;

namespace Bullseye.Control.Host.Library;

/// <summary>How a download stands: the bytes so far of the catalogue's size.</summary>
public sealed record DownloadProgress(long Done, long Total);

/// <summary>What became of a request to download.</summary>
public enum DownloadStart
{
    Started,
    Running,
    NotFound,
    BuiltIn,
    NoSource,
    Present,
    NoSpace,
}

/// <summary>
/// The downloads of the model library (1d Task 18b). One runs only when an admin asks (<see cref="Start"/>): nothing here
/// runs at start, on a setting change or on a schedule. The address is the catalogue's, never the request's; it is https, and a redirect
/// is followed only to https. The file is written aside and checked by <see cref="ModelLibrary.InstallAsync"/> before it is kept; one that
/// differs is deleted. The outcome is audited with the admin who asked. One download per model at a time.
/// </summary>
public sealed class ModelDownloads : IDisposable
{
    /// <summary>How long one download may take in all before it is given up.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);

    /// <summary>How long the source may send nothing before the download is given up.</summary>
    public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    private readonly ModelLibrary _library;
    private readonly HttpClient _http;
    private readonly IAuditLog? _audit;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, Running> _running = new(StringComparer.Ordinal);

    /// <param name="handler">How the address is fetched: the platform's own in the host, a stand-in in a test.</param>
    public ModelDownloads(ModelLibrary library, HttpMessageHandler handler, IAuditLog? audit, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(logger);
        _library = library;
        _audit = audit;
        _logger = logger;
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout };
    }

    /// <summary>
    /// The handler the host uses: redirects followed at most a few times, the client refuses one from https to http, and every connection,
    /// a redirect's included, goes only to a public address (<see cref="IsPublic"/>): never this box, its network or a link-local one.
    /// </summary>
    public static HttpMessageHandler PlatformHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
        ConnectTimeout = TimeSpan.FromSeconds(30),
        ConnectCallback = ConnectPublicAsync,
    };

    /// <summary>Whether an address is one a model may be fetched from: not loopback, private, link-local, shared, multicast or unspecified.</summary>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6None))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte first = address.GetAddressBytes()[0];
            return !(address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || (first & 0xFE) == 0xFC);
        }

        byte[] b = address.GetAddressBytes();
        return !(b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 192 && b[1] == 0 && b[2] == 0)
            || (b[0] == 198 && (b[1] == 18 || b[1] == 19)));
    }

    /// <summary>Resolves the host and connects to its first public address; a host with none is refused.</summary>
    private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken cancellation)
    {
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellation).ConfigureAwait(false);
        IPAddress? target = addresses.FirstOrDefault(IsPublic);
        if (target is null || addresses.Any(address => !IsPublic(address)))
        {
            throw new HttpRequestException(HttpRequestError.ConnectionError, "The source resolves to an address that is not public.");
        }

        var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(target, context.DnsEndPoint.Port), cancellation).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>The downloads that run, by model.</summary>
    public IReadOnlyDictionary<string, DownloadProgress> Progress() =>
        _running.ToDictionary(pair => pair.Key, pair => new DownloadProgress(Interlocked.Read(ref pair.Value.Done), pair.Value.Total), StringComparer.Ordinal);

    /// <summary>The download of one model, which ends by itself (null when none runs).</summary>
    internal Task? Work(string name) => _running.TryGetValue(name, out Running? running) ? running.Work : null;

    /// <summary>Starts the download of a catalogue model, for the admin <paramref name="audit"/> names.</summary>
    /// <param name="audit">The entry of the admin's request; its outcome is written when the download ends.</param>
    public DownloadStart Start(string name, AuditEntry audit)
    {
        ArgumentNullException.ThrowIfNull(audit);
        if (_library.Find(name) is not { Custom: false } entry)
        {
            return DownloadStart.NotFound;
        }

        if (entry.Model.BuiltIn)
        {
            return DownloadStart.BuiltIn;
        }

        if (entry.Model.Source is not { } source)
        {
            return DownloadStart.NoSource;
        }

        if (entry.Present)
        {
            return DownloadStart.Present;
        }

        if (!_library.HasRoomFor(entry.Model.Size))
        {
            return DownloadStart.NoSpace;
        }

        var running = new Running(entry.Model.Size);
        if (!_running.TryAdd(name, running))
        {
            return DownloadStart.Running;
        }

        running.Work = System.Threading.Tasks.Task.Run(() => RunAsync(name, source, running, audit));
        return DownloadStart.Started;
    }

    /// <summary>Stops a running download; its partial file is deleted.</summary>
    public bool Cancel(string name)
    {
        if (!_running.TryGetValue(name, out Running? running))
        {
            return false;
        }

        try
        {
            running.Stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It ended meanwhile.
        }

        return true;
    }

    public void Dispose()
    {
        foreach (string name in _running.Keys)
        {
            Cancel(name);
        }

        _http.Dispose();
    }

    private async Task RunAsync(string name, Uri source, Running running, AuditEntry audit)
    {
        string outcome;
        using var stall = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(running.Stop.Token, stall.Token);
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, running.Stop.Token).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri is { } final && final.Scheme != Uri.UriSchemeHttps)
            {
                outcome = "refused: it was sent somewhere that is not https";
            }
            else if (!response.IsSuccessStatusCode)
            {
                outcome = $"failed: the source answered {(int)response.StatusCode}";
            }
            else
            {
                await using Stream body = await response.Content.ReadAsStreamAsync(running.Stop.Token).ConfigureAwait(false);
                await using var content = new StallGuard(body, stall, StallTimeout);
                var progress = new Reporter(running);
                outcome = await _library.InstallAsync(name, content, progress, linked.Token).ConfigureAwait(false) switch
                {
                    LibraryOutcome.Done => "done",
                    LibraryOutcome.HashDiffers => "refused: the file differs from the catalogue's and was deleted",
                    LibraryOutcome.TooLarge => "refused: the file is larger than the catalogue's and was deleted",
                    LibraryOutcome other => "refused: " + other,
                };
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by the admin, or no answer in time: the whole download's limit, or the source sending nothing.
            outcome = running.Stop.IsCancellationRequested ? "stopped" : "timed out";
        }
        catch (HttpRequestException error)
        {
            outcome = "failed: " + (error.HttpRequestError == HttpRequestError.Unknown ? "the source could not be reached" : error.HttpRequestError.ToString());
        }
        catch (IOException error)
        {
            outcome = "failed: " + error.GetType().Name;
        }
#pragma warning disable CA1031 // Whatever goes wrong, the admin's action gets its outcome in the audit and the log.
        catch (Exception error)
#pragma warning restore CA1031
        {
            outcome = "failed: " + error.GetType().Name;
            LibraryLog.DownloadFailed(_logger, name, error.ToString());
        }
        finally
        {
            _running.TryRemove(name, out _);
            running.Stop.Dispose();
        }

        LibraryLog.Downloaded(_logger, name, outcome);
        _audit?.Write(audit with
        {
            Outcome = outcome == "done" ? "done" : "refused",
            Description = $"{audit.ActorName ?? "An admin"} downloaded the model {name}: {outcome}.",
        });
    }

    private sealed class Running(long total)
    {
        public long Done;

        public long Total { get; } = total;

        public CancellationTokenSource Stop { get; } = new();

        public Task? Work { get; set; }
    }

    /// <summary>A body that gives up when nothing comes for <paramref name="limit"/>: each read restarts the clock.</summary>
    private sealed class StallGuard(Stream inner, CancellationTokenSource stall, TimeSpan limit) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            stall.CancelAfter(limit);
            int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            stall.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Reporter(Running running) : IProgress<long>
    {
        public void Report(long value) => Interlocked.Exchange(ref running.Done, value);
    }
}
