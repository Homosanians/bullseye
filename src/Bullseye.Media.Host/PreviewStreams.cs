using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>As many previews run as may: a new one is refused, and none that runs is stopped for it.</summary>
public sealed class PreviewLimitException(string message) : Exception(message);

/// <summary>
/// The streams of cameras that are being adopted (decision D20): received and measured, for live view, never recorded
/// and not part of the core's configuration or status. A preview stops when it is told to, when one with its id is
/// started again, or by itself after its lifetime, so a wizard that was walked away from does not hold a camera
/// connection for ever. At most <see cref="MaxPreviews"/> run at once, for each holds camera connections and a GOP cache
/// per stream beside the recording; one more is refused, never made room for by stopping another.
/// <para>Threading: every member is safe from any thread.</para>
/// </summary>
public sealed class PreviewStreams(Func<StreamPipelineServices> services, TimeProvider time, ILogger logger) : IAsyncDisposable
{
    /// <summary>How long a stopped preview's receivers are waited for; one that does not end is left behind and records nothing.</summary>
    internal static readonly TimeSpan ReceiverStopTimeout = TimeSpan.FromSeconds(3);

    /// <summary>How many previews may run at once. Starting an id that runs replaces it and does not count again.</summary>
    public const int MaxPreviews = 4;

    /// <summary>What a preview past <see cref="MaxPreviews"/> is refused with, in plain words for the person at the wizard.</summary>
    public const string LimitMessage = "Too many cameras are being previewed; close another wizard and try again.";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Preview> _previews = new(StringComparer.Ordinal);

    // Ids whose replacement waits for the preview it replaces to end, with how many replacements wait: each holds the id's place.
    private readonly Dictionary<string, int> _reserved = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>
    /// Starts the camera's streams and returns once each has shown two keyframes (so its GOP is measured) or has ended
    /// for good, or <paramref name="wait"/> is over, by <c>time</c>. The pipelines keep running for <paramref name="lifetime"/>.
    /// Starting an id that runs replaces it.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The previews were disposed.</exception>
    /// <exception cref="PreviewLimitException"><see cref="MaxPreviews"/> others run; nothing was started.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> was cancelled before the answer: the preview is stopped, since nobody waits for it.</exception>
    public async Task<IReadOnlyList<StreamPipeline>> StartAsync(string previewId, CoreCamera camera, TimeSpan wait, TimeSpan lifetime, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrEmpty(previewId);
        ArgumentNullException.ThrowIfNull(camera);
        lock (_gate)
        {
            // Before anything is made; checked again where the preview is put in place.
            ThrowWhenFull(previewId);
        }

        StreamPipelineServices shared = services();
        StreamPipeline[] pipelines = [.. camera.Streams.Select(stream => new StreamPipeline(camera, stream with { Recorded = false }, shared))];
        var preview = new Preview(pipelines);
        bool replacing = false;
        while (true)
        {
            Preview? replaced;
            lock (_gate)
            {
                if (_disposed)
                {
                    Unreserve(previewId, replacing);
                    foreach (StreamPipeline pipeline in pipelines)
                    {
                        pipeline.Close();
                    }

                    throw new ObjectDisposedException(nameof(PreviewStreams));
                }

                // The one it replaces ends first: many cameras take only one or two connections to a stream. Its place
                // stays reserved for this id meanwhile, so a new id that comes during the wait cannot take it.
                if (!_previews.Remove(previewId, out replaced))
                {
                    if (!replacing && Running() >= MaxPreviews && !_reserved.ContainsKey(previewId))
                    {
                        foreach (StreamPipeline pipeline in pipelines)
                        {
                            pipeline.Close();
                        }

                        throw new PreviewLimitException(LimitMessage);
                    }

                    Unreserve(previewId, replacing);
                    _previews[previewId] = preview;

                    // Under the lock: a stop of this id that comes at once finds the preview whole, with its runs and its expiry.
                    preview.Run();
                    preview.Expiry = time.CreateTimer(_ => _ = StopAsync(previewId, preview), null, lifetime, Timeout.InfiniteTimeSpan);
                    break;
                }

                // Its place is this one's, held in the same step as the old one leaves: the count is not checked again for it.
                if (!replacing)
                {
                    _reserved[previewId] = _reserved.GetValueOrDefault(previewId) + 1;
                }
            }

            replacing = true;
            await EndAsync(previewId, replaced).ConfigureAwait(false);
        }

        HostLog.PreviewStarted(logger, previewId, pipelines.Length);

        try
        {
            await Task.WhenAll(pipelines.Select(pipeline => pipeline.Measured)).WaitAsync(wait, time, cancellation).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Answered with what there is: a stream that showed no picture in time is told as such.
        }
        catch (OperationCanceledException)
        {
            // The caller gave up: nobody will open its picture, so it does not hold the camera for its lifetime.
            await StopAsync(previewId, preview).ConfigureAwait(false);
            throw;
        }

        return pipelines;
    }

    /// <summary>Called under the lock.</summary>
    private void ThrowWhenFull(string previewId)
    {
        if (!_previews.ContainsKey(previewId) && !_reserved.ContainsKey(previewId) && Running() >= MaxPreviews)
        {
            throw new PreviewLimitException(LimitMessage);
        }
    }

    /// <summary>The ids that hold a place: those that run, and those whose replacement waits for the old one to end. Under the lock.</summary>
    private int Running() => _previews.Count + _reserved.Keys.Count(id => !_previews.ContainsKey(id));

    /// <summary>Gives back the place a replacement of this id held while the old one ended. Under the lock.</summary>
    private void Unreserve(string previewId, bool replacing)
    {
        if (!replacing || !_reserved.TryGetValue(previewId, out int held))
        {
            return;
        }

        if (held <= 1)
        {
            _reserved.Remove(previewId);
        }
        else
        {
            _reserved[previewId] = held - 1;
        }
    }

    /// <summary>The pipeline of one stream of a preview that runs; null when there is none.</summary>
    public StreamPipeline? Find(string previewId, StreamRole role)
    {
        lock (_gate)
        {
            return previewId is not null && _previews.TryGetValue(previewId, out Preview? preview) ? Array.Find(preview.Pipelines, pipeline => pipeline.Role == role) : null;
        }
    }

    /// <summary>How many previews run.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _previews.Count;
            }
        }
    }

    /// <summary>Stops a preview. One that does not run is not an error.</summary>
    public Task StopAsync(string previewId) => StopAsync(previewId, expected: null);

    public async ValueTask DisposeAsync()
    {
        List<KeyValuePair<string, Preview>> all;
        lock (_gate)
        {
            _disposed = true;
            all = [.. _previews];
            _previews.Clear();
        }

        await Task.WhenAll(all.Select(pair => EndAsync(pair.Key, pair.Value))).ConfigureAwait(false);
    }

    /// <summary>Stops the preview of this id, when it is <paramref name="expected"/> or any one when that is null: an expiry never stops the preview that replaced its own.</summary>
    private async Task StopAsync(string previewId, Preview? expected)
    {
        Preview? preview;
        lock (_gate)
        {
            if (previewId is null || !_previews.TryGetValue(previewId, out preview) || (expected is not null && !ReferenceEquals(preview, expected)))
            {
                return;
            }

            _previews.Remove(previewId);
        }

        await EndAsync(previewId, preview).ConfigureAwait(false);
    }

    private async Task EndAsync(string previewId, Preview preview)
    {
        if (preview.Expiry is { } expiry)
        {
            await expiry.DisposeAsync().ConfigureAwait(false);
        }

        await preview.Cancel.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(preview.Runs).WaitAsync(ReceiverStopTimeout, time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A receiver that does not end is left behind; it records nothing.
        }

        if (preview.Runs.All(run => run.IsCompleted))
        {
            preview.Cancel.Dispose();
        }

        foreach (StreamPipeline pipeline in preview.Pipelines)
        {
            pipeline.Close();
        }

        HostLog.PreviewStopped(logger, previewId);
    }

    private sealed class Preview(StreamPipeline[] pipelines)
    {
        public StreamPipeline[] Pipelines { get; } = pipelines;

        public CancellationTokenSource Cancel { get; } = new();

        public Task[] Runs { get; private set; } = [];

        public ITimer? Expiry { get; set; }

        public void Run()
        {
            CancellationToken token = Cancel.Token;
            Runs = [.. Pipelines.Select(pipeline => Task.Run(() => pipeline.RunAsync(token), CancellationToken.None))];
        }
    }
}
