using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Audit;

namespace Bullseye.Control.Host.Library;

/// <summary>How a download stands: the bytes so far of the catalogue's size.</summary>
public sealed record DownloadProgress(long Done, long Total);

/// <summary>How what a module still needs installed stands: its models as one download.</summary>
/// <param name="Size">The bytes of those left to ask for; while it runs, of all that were asked for together, those that arrived included.</param>
/// <param name="Done">The bytes so far; 0 while it does not run.</param>
/// <param name="Models">How many models it is.</param>
/// <param name="Failed">Why the last download of one of them failed: one of <see cref="LinkEnds"/> or a <see cref="LibraryOutcome"/>; null while it runs, when the admin stopped it, and when none did.</param>
public sealed record GroupProgress(long Size, long Done, int Models, bool Running, string? Failed);

/// <summary>How the download of a link stands.</summary>
/// <param name="Done">The bytes so far.</param>
/// <param name="Total">The file's size, when the source says it.</param>
/// <param name="Ended">Null while it runs; then one of <see cref="LinkEnds"/>, or the <see cref="LibraryOutcome"/> that refused the file.</param>
public sealed record LinkProgress(long Done, long? Total, string? Ended);

/// <summary>How long a download may take.</summary>
/// <param name="Whole">In all, from the request to the last byte.</param>
/// <param name="Silence">With nothing coming: the answer itself, or the next bytes of the file.</param>
public sealed record ModelDownloadLimits(TimeSpan Whole, TimeSpan Silence);

/// <summary>How the download of a link can end, beside what the library itself refuses. Codes, never prose.</summary>
public static class LinkEnds
{
    public const string Done = "Done";

    /// <summary>The admin stopped it.</summary>
    public const string Stopped = "Stopped";

    /// <summary>The link could not be reached, or answered an error.</summary>
    public const string NoAnswer = "NoAnswer";

    /// <summary>The link answered a web page, or an empty file.</summary>
    public const string NotAFile = "NotAFile";

    /// <summary>The source is on the server's own network, or at another address nothing is fetched from.</summary>
    public const string NotPublic = "NotPublic";

    /// <summary>The file stopped coming.</summary>
    public const string CutOff = "CutOff";
}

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

    /// <summary>What a module needs is not the size the admin was shown.</summary>
    SizeChanged,
}

/// <summary>
/// The downloads of the model library. One runs only when an admin asks (<see cref="Start"/>): nothing here
/// runs at start, on a setting change or on a schedule; a module's models come together (<see cref="StartGroup"/>), asked for as one. A catalogue model's address is the catalogue's, never the request's; a custom model's
/// is the link its admin gave (<see cref="StartLink"/>). Either is https, reaches public addresses only, and a redirect is followed only to https. The file is written aside and checked by <see cref="ModelLibrary.InstallAsync"/> before it is kept; one that
/// differs is deleted. The outcome is audited with the admin who asked. One download per model at a time.
/// </summary>
public sealed class ModelDownloads : IDisposable
{
    /// <summary>The largest file of the catalogue comes within the whole at about 75 KB a second, so a slow line is not cut off.</summary>
    private static readonly ModelDownloadLimits DefaultLimits = new(Whole: TimeSpan.FromHours(2), Silence: TimeSpan.FromSeconds(60));

    /// <summary>How many links are remembered, those that run included, before the ended ones are forgotten.</summary>
    private const int LinksKept = 32;

    private readonly ModelLibrary _library;
    private readonly HttpClient _http;
    private readonly IAuditLog? _audit;
    private readonly ILogger _logger;
    private readonly ModelDownloadLimits _limits;
    private readonly Func<long, bool> _hasRoom;
    private readonly ConcurrentDictionary<string, Running> _running = new(StringComparer.Ordinal);

    /// <summary>Why the last download of a catalogue model failed, until it is asked for again: a code, never prose.</summary>
    private readonly ConcurrentDictionary<string, string> _failed = new(StringComparer.Ordinal);

    /// <summary>The models each module's last download was asked for, by module: what its progress is counted over.</summary>
    private readonly ConcurrentDictionary<string, IReadOnlyList<CatalogueModel>> _groups = new(StringComparer.Ordinal);

    /// <summary>The links asked for, by the custom model's name: those that run, and how the last ones ended. Locked on itself.</summary>
    private readonly Dictionary<string, Running> _links = new(StringComparer.Ordinal);

    /// <param name="handler">How the address is fetched: the platform's own in the host, a stand-in in a test.</param>
    /// <param name="limits">How long a download may take; the usual limits when null.</param>
    /// <param name="hasRoom">Whether the disk has room for so many bytes; the library's own look at it (<see cref="ModelLibrary.HasRoomFor"/>) when null.</param>
    public ModelDownloads(ModelLibrary library, HttpMessageHandler handler, IAuditLog? audit, ILogger logger, ModelDownloadLimits? limits = null, Func<long, bool>? hasRoom = null)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(logger);
        _library = library;
        _audit = audit;
        _logger = logger;
        _limits = limits ?? DefaultLimits;
        _hasRoom = hasRoom ?? library.HasRoomFor;
        // Bounded by the limits, which hold for the file as well as for the answer.
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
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
        // Through a proxy the address checked below would be the proxy's, not the source's.
        UseProxy = false,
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
            byte[] six = address.GetAddressBytes();
            // An IPv4 address carried in it is the one reached: 64:ff9b::/96 (NAT64) at its end, 2002::/16 (6to4) after its prefix.
            if (six is [0x00, 0x64, 0xFF, 0x9B, ..])
            {
                return six.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0 && IsPublic(new IPAddress(six.AsSpan(12, 4)));
            }

            if (six is [0x20, 0x02, ..])
            {
                return IsPublic(new IPAddress(six.AsSpan(2, 4)));
            }

            byte first = six[0];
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
            throw new NotPublicException();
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

    /// <summary>The source is at an address nothing is fetched from.</summary>
    private sealed class NotPublicException() : HttpRequestException(HttpRequestError.ConnectionError, "The source resolves to an address that is not public.");

    /// <summary>The bytes the running downloads still have to write, as far as their sizes are known: the disk is to hold them all.</summary>
    private long StillToCome()
    {
        lock (_links)
        {
            return _running.Values.Concat(_links.Values.Where(link => link.Ended is null)).Sum(one => Math.Max(0, one.Total - Interlocked.Read(ref one.Done)));
        }
    }

    /// <summary>The downloads that run, by model.</summary>
    public IReadOnlyDictionary<string, DownloadProgress> Progress() =>
        _running.ToDictionary(pair => pair.Key, pair => new DownloadProgress(Interlocked.Read(ref pair.Value.Done), pair.Value.Total), StringComparer.Ordinal);

    /// <summary>Whether a catalogue model, by its name, is being downloaded now.</summary>
    public bool Runs(string name) => _running.ContainsKey(name);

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

        if (!_hasRoom(entry.Model.Size + StillToCome()))
        {
            return DownloadStart.NoSpace;
        }

        var running = new Running(entry.Model.Size);
        if (!_running.TryAdd(name, running))
        {
            return DownloadStart.Running;
        }

        _failed.TryRemove(name, out _);
        running.Work = System.Threading.Tasks.Task.Run(() => RunAsync(name, source, running, audit));
        return DownloadStart.Started;
    }

    /// <summary>
    /// Starts the download of the models a module still needs (<see cref="ModelUsage.ToInstall"/>) that do not come already, for the admin who
    /// asked. None is begun when they are not the size the admin was shown, when one of them has no address, or when the disk has no room for all
    /// of them.
    /// </summary>
    /// <param name="shownSize">The size the admin agreed to (<see cref="GroupProgress.Size"/>): never another one is downloaded.</param>
    /// <param name="audit">The entry for each model, by its name.</param>
    /// <param name="started">The names of the models begun.</param>
    public DownloadStart StartGroup(
        string module, IReadOnlyList<CatalogueModel> needed, long shownSize, Func<string, AuditEntry> audit, out IReadOnlyList<string> started)
    {
        ArgumentNullException.ThrowIfNull(needed);
        ArgumentNullException.ThrowIfNull(audit);
        started = [];
        CatalogueModel[] toStart = [.. needed.Where(model => !_running.ContainsKey(model.Name))];
        if (toStart.Length == 0)
        {
            return needed.Count == 0 ? DownloadStart.Present : DownloadStart.Running;
        }

        if (toStart.Any(model => model.Source is null))
        {
            return DownloadStart.NoSource;
        }

        long size = toStart.Sum(model => model.Size);
        if (size != shownSize)
        {
            return DownloadStart.SizeChanged;
        }

        if (!_hasRoom(size + StillToCome()))
        {
            foreach (CatalogueModel model in toStart)
            {
                _failed[model.Name] = nameof(LibraryOutcome.NoSpace);
            }

            return DownloadStart.NoSpace;
        }

        _groups[module] = needed;
        var begun = new List<string>();
        DownloadStart last = DownloadStart.Running;
        foreach (CatalogueModel model in toStart)
        {
            DownloadStart one = Start(model.Name, audit(model.Name));
            if (one == DownloadStart.Started)
            {
                begun.Add(model.Name);
            }
            else
            {
                last = one;
            }
        }

        started = begun;
        return begun.Count > 0 ? DownloadStart.Started : last;
    }

    /// <summary>
    /// How what a module still needs stands: running only while all of it comes, however each was asked for; otherwise what is left to ask for,
    /// so a model that comes alone hides no other. Null when it needs nothing, or what is left can only be uploaded.
    /// </summary>
    /// <param name="toInstall">What it still needs (<see cref="ModelUsage.ToInstall"/>), given which models come now.</param>
    public GroupProgress? Group(string module, Func<Func<string, bool>, IReadOnlyList<CatalogueModel>> toInstall)
    {
        ArgumentNullException.ThrowIfNull(toInstall);
        // Read before the library: a model that is done in between is installed there, never missing from both.
        IReadOnlyDictionary<string, DownloadProgress> coming = Progress();
        IReadOnlyList<CatalogueModel> needed = toInstall(coming.ContainsKey);
        CatalogueModel[] left = [.. needed.Where(model => !coming.ContainsKey(model.Name))];
        if (left.Length > 0)
        {
            return left.Any(model => model.Source is null)
                ? null
                : new GroupProgress(left.Sum(model => model.Size), 0, left.Length, false,
                    left.Select(model => _failed.GetValueOrDefault(model.Name)).FirstOrDefault(reason => reason is not null));
        }

        if (needed.Count == 0)
        {
            return null;
        }

        // Counted over what was asked for together, so the share done does not go back when one of them is installed.
        IReadOnlyList<CatalogueModel> models = _groups.TryGetValue(module, out IReadOnlyList<CatalogueModel>? group)
            && needed.All(model => group.Any(one => one.Name == model.Name)) ? group : needed;
        return new GroupProgress(
            models.Sum(model => model.Size),
            models.Sum(model => coming.TryGetValue(model.Name, out DownloadProgress? now) ? now.Done : model.Size),
            models.Count, true, null);
    }

    /// <summary>Stops the downloads of what a module needs that run; false when none does. The models that arrived stay.</summary>
    public bool CancelGroup(IReadOnlyList<CatalogueModel> needed)
    {
        ArgumentNullException.ThrowIfNull(needed);
        bool any = false;
        foreach (CatalogueModel model in needed)
        {
            any |= Cancel(model.Name);
        }

        return any;
    }

    /// <summary>Stops the downloads of what a module needs that run; false when none does. The models that arrived stay.</summary>
    public bool CancelGroup(string module, IReadOnlyList<CatalogueModel> needed)
    {
        ArgumentNullException.ThrowIfNull(needed);
        bool any = false;
        foreach (CatalogueModel model in Members(module, needed))
        {
            any |= Cancel(model.Name);
        }

        return any;
    }

    /// <summary>The models its download is counted over: those asked for together while one of them still comes, else what it needs now.</summary>
    private IReadOnlyList<CatalogueModel> Members(string module, IReadOnlyList<CatalogueModel> needed) =>
        _groups.TryGetValue(module, out IReadOnlyList<CatalogueModel>? group) && group.Any(model => _running.ContainsKey(model.Name)) ? group : needed;

    /// <summary>Stops a running download; its partial file is deleted.</summary>
    public bool Cancel(string name)
    {
        if (!_running.TryGetValue(name, out Running? running))
        {
            return false;
        }

        Stop(running);
        return true;
    }

    public void Dispose()
    {
        foreach (string name in _running.Keys)
        {
            Cancel(name);
        }

        Running[] links;
        lock (_links)
        {
            links = [.. _links.Values];
        }

        foreach (Running link in links)
        {
            Stop(link);
        }

        _http.Dispose();
    }

    /// <summary>
    /// Fetches a custom model from a link the admin gave, as an upload of the file would add it: with its own hash, waiting for its test. It is
    /// refused at once when its name or format cannot be used; how it goes on is <see cref="Link"/>'s.
    /// </summary>
    /// <param name="source">The file's address (<see cref="ModelLink.Read"/>).</param>
    /// <param name="inForce">The model <c>detection.model</c> names now: its name is taken.</param>
    /// <param name="audit">The entry of the admin's request; its outcome is written when the download ends.</param>
    /// <returns><see cref="LibraryOutcome.Done"/> once it runs, else why it does not.</returns>
    public LibraryOutcome StartLink(string name, string family, Uri source, string? inForce, AuditEntry audit)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(audit);
        LibraryOutcome may = _library.MayAdd(name, family, inForce);
        if (may != LibraryOutcome.Done)
        {
            return may;
        }

        if (!_hasRoom(StillToCome()))
        {
            return LibraryOutcome.NoSpace;
        }

        var running = new Running(0);
        lock (_links)
        {
            if (_links.TryGetValue(name, out Running? before) && before.Ended is null)
            {
                return LibraryOutcome.Taken;
            }

            // How an earlier one ended may not have been read yet, so it is kept; many of them have been.
            if (_links.Count >= LinksKept)
            {
                foreach (string ended in _links.Where(pair => pair.Value.Ended is not null).Select(pair => pair.Key).ToArray())
                {
                    _links.Remove(ended);
                }
            }

            _links[name] = running;
        }

        running.Work = System.Threading.Tasks.Task.Run(() => RunLinkAsync(name, family, source, inForce, running, audit));
        return LibraryOutcome.Done;
    }

    /// <summary>How the download of a link stands, or how it ended; null when none was asked for under the name.</summary>
    public LinkProgress? Link(string name)
    {
        lock (_links)
        {
            return _links.TryGetValue(name, out Running? running)
                ? new LinkProgress(Interlocked.Read(ref running.Done), running.Total > 0 ? running.Total : null, running.Ended)
                : null;
        }
    }

    /// <summary>Stops the download of a link; its partial file is deleted.</summary>
    public bool CancelLink(string name)
    {
        Running? running;
        lock (_links)
        {
            if (!_links.TryGetValue(name, out running) || running.Ended is not null)
            {
                return false;
            }
        }

        Stop(running);
        return true;
    }

    private async Task RunAsync(string name, Uri source, Running running, AuditEntry audit)
    {
        Ended ended;
        try
        {
            ended = await FetchAsync(name, source, running, async (content, _, progress, cancellation) =>
                await _library.InstallAsync(name, content, progress, cancellation).ConfigureAwait(false) switch
                {
                    LibraryOutcome.Done => new Ended(LinkEnds.Done, "done"),
                    LibraryOutcome.HashDiffers => new Ended(nameof(LibraryOutcome.HashDiffers), "refused: the file differs from the catalogue's and was deleted"),
                    LibraryOutcome.TooLarge => new Ended(nameof(LibraryOutcome.TooLarge), "refused: the file is larger than the catalogue's and was deleted"),
                    LibraryOutcome other => new Ended(other.ToString(), "refused: " + other),
                }).ConfigureAwait(false);
            // Kept before it stops running, so nobody reads that it ended without reading why.
            if (ended.Code is not (LinkEnds.Done or LinkEnds.Stopped))
            {
                _failed[name] = ended.Code;
            }
        }
        finally
        {
            _running.TryRemove(name, out _);
            running.Stop.Dispose();
        }

        Record(name, $"downloaded the model {name}", ended, audit);
    }

    private async Task RunLinkAsync(string name, string family, Uri source, string? inForce, Running running, AuditEntry audit)
    {
        Ended ended = await FetchAsync(name, source, running, async (content, headers, progress, cancellation) =>
        {
            if (headers.ContentType?.MediaType is "text/html")
            {
                return new Ended(LinkEnds.NotAFile, "refused: the link answered a web page, not a file");
            }

            if (headers.ContentLength > ModelLimits.MaxFileBytes)
            {
                return new Ended(nameof(LibraryOutcome.TooLarge), "refused: " + LibraryOutcome.TooLarge);
            }

            running.Total = headers.ContentLength ?? 0;
            if (!_hasRoom(StillToCome()))
            {
                return new Ended(nameof(LibraryOutcome.NoSpace), "refused: " + LibraryOutcome.NoSpace);
            }

            (LibraryOutcome outcome, _) = await _library.AddCustomAsync(name, family, content, cancellation, inForce, progress).ConfigureAwait(false);
            return outcome switch
            {
                LibraryOutcome.Done => new Ended(LinkEnds.Done, "done"),
                // Nothing to differ from: the file was empty.
                LibraryOutcome.HashDiffers => new Ended(LinkEnds.NotAFile, "refused: the file was empty"),
                _ => new Ended(outcome.ToString(), "refused: " + outcome),
            };
        }).ConfigureAwait(false);

        // On record before anyone reads that it ended.
        Record(name, $"downloaded the custom model {name} from {source.Host}", ended, audit);
        lock (_links)
        {
            running.Ended = ended.Code;
        }

        running.Stop.Dispose();
    }

    /// <summary>Fetches an address and gives its body to <paramref name="take"/>; whatever goes wrong is an ending of its own, never an exception.</summary>
    private async Task<Ended> FetchAsync(string name, Uri source, Running running, Func<Stream, HttpContentHeaders, IProgress<long>, CancellationToken, Task<Ended>> take)
    {
        using var stall = new CancellationTokenSource();
        using var whole = new CancellationTokenSource(_limits.Whole);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(running.Stop.Token, stall.Token, whole.Token);
        bool answered = false;
        try
        {
            stall.CancelAfter(_limits.Silence);
            using HttpResponseMessage response = await _http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            answered = true;
            stall.CancelAfter(Timeout.InfiniteTimeSpan);
            if (response.RequestMessage?.RequestUri is { } final && final.Scheme != Uri.UriSchemeHttps)
            {
                return new Ended(LinkEnds.NoAnswer, "refused: it was sent somewhere that is not https");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new Ended(LinkEnds.NoAnswer, $"failed: the source answered {(int)response.StatusCode}");
            }

            await using Stream body = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            await using var content = new StallGuard(body, stall, _limits.Silence);
            return await take(content, response.Content.Headers, new Reporter(running), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped by the admin, or no answer in time: the whole download's limit, or the source sending nothing.
            return running.Stop.IsCancellationRequested ? new Ended(LinkEnds.Stopped, "stopped") : new Ended(answered ? LinkEnds.CutOff : LinkEnds.NoAnswer, "timed out");
        }
        catch (HttpRequestException error) when (error is NotPublicException || error.InnerException is NotPublicException)
        {
            return new Ended(LinkEnds.NotPublic, "refused: the source is not at a public address");
        }
        catch (HttpRequestException error)
        {
            return new Ended(LinkEnds.NoAnswer, "failed: " + (error.HttpRequestError == HttpRequestError.Unknown ? "the source could not be reached" : error.HttpRequestError.ToString()));
        }
        catch (IOException error)
        {
            return new Ended(LinkEnds.CutOff, "failed: " + error.GetType().Name);
        }
#pragma warning disable CA1031 // Whatever goes wrong, the admin's action gets its outcome in the audit and the log.
        catch (Exception error)
#pragma warning restore CA1031
        {
            LibraryLog.DownloadFailed(_logger, name, error.ToString());
            return new Ended(LinkEnds.CutOff, "failed: " + error.GetType().Name);
        }
    }

    private void Record(string name, string what, Ended ended, AuditEntry audit)
    {
        LibraryLog.Downloaded(_logger, name, ended.Said);
        _audit?.Write(audit with
        {
            Outcome = ended.Code == LinkEnds.Done ? "done" : "refused",
            Description = $"{audit.ActorName ?? "An admin"} {what}: {ended.Said}.",
        });
    }

    private static void Stop(Running running)
    {
        try
        {
            running.Stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It ended meanwhile.
        }
    }

    /// <summary>How a download ended: its code, and the words for the audit and the log.</summary>
    private sealed record Ended(string Code, string Said);

    private sealed class Running(long total)
    {
        public long Done;

        /// <summary>The size to come; 0 while it is not known.</summary>
        public long Total { get; set; } = total;

        /// <summary>For a link: how it ended (<see cref="LinkProgress.Ended"/>); null while it runs.</summary>
        public string? Ended { get; set; }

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
            stall.CancelAfter(Timeout.InfiniteTimeSpan);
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
