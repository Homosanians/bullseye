using System.Collections.Concurrent;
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

    /// <summary>The handler the host uses: redirects followed at most a few times, and the client refuses one from https to http.</summary>
    public static HttpMessageHandler PlatformHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
        ConnectTimeout = TimeSpan.FromSeconds(30),
    };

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
                await using Stream content = await response.Content.ReadAsStreamAsync(running.Stop.Token).ConfigureAwait(false);
                var progress = new Reporter(running);
                outcome = await _library.InstallAsync(name, content, progress, running.Stop.Token).ConfigureAwait(false) switch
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
            outcome = "stopped";
        }
        catch (HttpRequestException error)
        {
            outcome = "failed: " + (error.HttpRequestError == HttpRequestError.Unknown ? "the source could not be reached" : error.HttpRequestError.ToString());
        }
        catch (IOException error)
        {
            outcome = "failed: " + error.GetType().Name;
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

    private sealed class Reporter(Running running) : IProgress<long>
    {
        public void Report(long value) => Interlocked.Exchange(ref running.Done, value);
    }
}
