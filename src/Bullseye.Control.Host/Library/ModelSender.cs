using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Analysis;

namespace Bullseye.Control.Host.Library;

/// <summary>
/// Sends the AI host the library's models it needs (1d Task 18b). The control host owns the library's files and sends each
/// one over the AI host's link, so the AI host reads no folder of this host's and never downloads: it may run in another container or on
/// another machine. The image's own model is never sent.
/// <para>
/// Only what the AI host needs goes, so its cache stays small: the model <c>detection.model</c> names, the models of the modules that are
/// on (a task other than <c>detect</c>, <see cref="TaskNeeded"/>), and a model about to be tested. A model the AI host keeps that the library no longer has is taken out. One
/// sync at a time: <see cref="ModelSync"/> and a model's test share this one sender, so two sends never run at once. A model the AI host
/// did not take is not sent again before its backoff (<see cref="FirstBackoff"/>, doubling to <see cref="LongestBackoff"/>), and
/// <see cref="NotTaken"/> names it for the page.
/// </para>
/// </summary>
public sealed class ModelSender : IDisposable
{
    /// <summary>The first wait before a model the AI host did not take is sent again.</summary>
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(1);

    /// <summary>The longest wait before a model the AI host did not take is sent again.</summary>
    public static readonly TimeSpan LongestBackoff = TimeSpan.FromHours(1);

    private readonly ModelLibrary _library;
    private readonly IAiHost _ai;
    private readonly Func<string?> _inForce;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Dictionary<string, (string Sha256, DateTimeOffset RetryAt, TimeSpan Backoff)> _notTaken = new(StringComparer.Ordinal);

    /// <param name="inForce">The model <c>detection.model</c> names now.</param>
    public ModelSender(ModelLibrary library, IAiHost ai, Func<string?> inForce, TimeProvider time, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(ai);
        ArgumentNullException.ThrowIfNull(inForce);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _library = library;
        _ai = ai;
        _inForce = inForce;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Whether a module's task is needed now (1g Task 17, off costs nothing): its models go to the AI host only while a module whose
    /// manifest names the task is on for some camera, and go when one is switched on (<see cref="ModelSync"/> wakes on the settings).
    /// Without it, every module task is needed.
    /// </summary>
    public Func<string, bool>? TaskNeeded { get; init; }

    /// <summary>
    /// The present models of a module task that no module uses now (<see cref="ModelUsage.NotUsedByModules"/>): they are
    /// not sent, and the AI host loses those it keeps, because it takes the model of a task sent last. Without it, every model is sent.
    /// </summary>
    public Func<IReadOnlySet<string>>? NotUsed { get; init; }

    /// <summary>The models the AI host did not take at their last send, by name.</summary>
    public IReadOnlySet<string> NotTaken
    {
        get
        {
            lock (_notTaken)
            {
                return _notTaken.Keys.ToHashSet(StringComparer.Ordinal);
            }
        }
    }

    /// <summary>How long until a model the AI host did not take may be sent again; null when none waits.</summary>
    public TimeSpan? NextRetry
    {
        get
        {
            lock (_notTaken)
            {
                if (_notTaken.Count == 0)
                {
                    return null;
                }

                TimeSpan wait = _notTaken.Values.Min(item => item.RetryAt) - _time.GetUtcNow();
                return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
            }
        }
    }

    public void Dispose() => _one.Dispose();

    /// <summary>Sends what the AI host needs and lacks, and takes out what the library no longer has. Nothing when the AI host is not reached.</summary>
    /// <param name="alsoNeeded">A model about to be tested: sent even when nothing names it, and even within its backoff.</param>
    /// <returns>Whether the AI host's cache changed.</returns>
    /// <exception cref="AiHostUnavailableException">The AI host went away meanwhile.</exception>
    public async Task<bool> SyncAsync(string? alsoNeeded, CancellationToken cancellation)
    {
        await _one.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            return await SyncOnceAsync(alsoNeeded, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task<bool> SyncOnceAsync(string? alsoNeeded, CancellationToken cancellation)
    {
        AiStatusReply? status = await _ai.StatusAsync(cancellation).ConfigureAwait(false);
        if (status is null)
        {
            return false;
        }

        Dictionary<string, string> kept = new(StringComparer.Ordinal);
        foreach (SentModel model in status.SentModels)
        {
            kept[model.Name] = model.Sha256;
        }

        bool changed = false;
        string? inForce = _inForce();
        IReadOnlyList<SendItem> present = _library.ToSend();
        IReadOnlySet<string> notUsed = NotUsed?.Invoke() ?? new HashSet<string>(StringComparer.Ordinal);
        foreach (SendItem item in present.Where(item => item.Name == inForce || item.Name == alsoNeeded
            || (item.Task != ModelCatalogue.DetectTask && !notUsed.Contains(item.Name) && (TaskNeeded?.Invoke(item.Task) ?? true))))
        {
            if (kept.TryGetValue(item.Name, out string? sha256) && sha256 == item.Sha256)
            {
                Forget(item.Name);
                continue;
            }

            if (item.Name != alsoNeeded && Waiting(item))
            {
                continue;
            }

            PutModelReply reply;
            try
            {
                // The size is the file's own: an entry put in the library by hand before it (D2) names none.
                await using FileStream? file = item.Path is null ? null : File.OpenRead(item.Path);
                var first = new ModelPart { EntryJson = item.Entry.ToJsonString(), Size = file?.Length ?? 0 };
                reply = await _ai.PutModelAsync(first, file, cancellation).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Removed meanwhile: the next pass sends what the library has then.
                continue;
            }

            if (reply.Accepted)
            {
                LibraryLog.Sent(_logger, item.Name);
                Forget(item.Name);
                changed = true;
            }
            else
            {
                LibraryLog.NotTaken(_logger, item.Name, reply.Refused);
                BackOff(item);
            }
        }

        // What the library lost goes, and a module's model no module uses now (another of its role was chosen), so the AI host loads the one used.
        var names = new HashSet<string>(present.Where(item => !notUsed.Contains(item.Name) || item.Name == alsoNeeded).Select(item => item.Name), StringComparer.Ordinal);
        foreach (string name in kept.Keys.Where(name => !names.Contains(name)))
        {
            if (await _ai.RemoveModelAsync(name, cancellation).ConfigureAwait(false))
            {
                LibraryLog.Taken(_logger, name);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Whether the model's file waits for its backoff after the AI host did not take it. Another file of that name does not wait.</summary>
    private bool Waiting(SendItem item)
    {
        lock (_notTaken)
        {
            return _notTaken.TryGetValue(item.Name, out (string Sha256, DateTimeOffset RetryAt, TimeSpan Backoff) refused)
                && refused.Sha256 == item.Sha256
                && _time.GetUtcNow() < refused.RetryAt;
        }
    }

    private void BackOff(SendItem item)
    {
        lock (_notTaken)
        {
            TimeSpan backoff = _notTaken.TryGetValue(item.Name, out (string Sha256, DateTimeOffset RetryAt, TimeSpan Backoff) before) && before.Sha256 == item.Sha256
                ? (before.Backoff * 2 < LongestBackoff ? before.Backoff * 2 : LongestBackoff)
                : FirstBackoff;
            _notTaken[item.Name] = (item.Sha256, _time.GetUtcNow() + backoff, backoff);
        }
    }

    private void Forget(string name)
    {
        lock (_notTaken)
        {
            _notTaken.Remove(name);
        }
    }
}
