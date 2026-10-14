using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// The streams of cameras that are being adopted (decision D20): received and measured, for live view, never recorded
/// and not part of the core's configuration or status. A preview stops when it is told to, when one with its id is
/// started again, or by itself after its lifetime, so a wizard that was walked away from does not hold a camera
/// connection for ever.
/// <para>Threading: every member is safe from any thread.</para>
/// </summary>
public sealed class PreviewStreams(Func<StreamPipelineServices> services, TimeProvider time, ILogger logger) : IAsyncDisposable
{
    /// <summary>How long a stopped preview's receivers are waited for; one that does not end is left behind and records nothing.</summary>
    internal static readonly TimeSpan ReceiverStopTimeout = TimeSpan.FromSeconds(3);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Preview> _previews = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>
    /// Starts the camera's streams and returns once each has shown two keyframes (so its GOP is measured) or has ended
    /// for good, or <paramref name="wait"/> is over, by <c>time</c>. The pipelines keep running for <paramref name="lifetime"/>.
    /// Starting an id that runs replaces it.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The previews were disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> was cancelled during the wait; the preview runs on.</exception>
    public async Task<IReadOnlyList<StreamPipeline>> StartAsync(string previewId, CoreCamera camera, TimeSpan wait, TimeSpan lifetime, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrEmpty(previewId);
        ArgumentNullException.ThrowIfNull(camera);

        StreamPipelineServices shared = services();
        StreamPipeline[] pipelines = [.. camera.Streams.Select(stream => new StreamPipeline(camera, stream with { Recorded = false }, shared))];
        var preview = new Preview(pipelines);
        while (true)
        {
            Preview? replaced;
            lock (_gate)
            {
                if (_disposed)
                {
                    foreach (StreamPipeline pipeline in pipelines)
                    {
                        pipeline.Close();
                    }

                    throw new ObjectDisposedException(nameof(PreviewStreams));
                }

                // The one it replaces ends first: many cameras take only one or two connections to a stream.
                if (!_previews.Remove(previewId, out replaced))
                {
                    _previews[previewId] = preview;

                    // Under the lock: a stop of this id that comes at once finds the preview whole, with its runs and its expiry.
                    preview.Run();
                    preview.Expiry = time.CreateTimer(_ => _ = StopAsync(previewId, preview), null, lifetime, Timeout.InfiniteTimeSpan);
                    break;
                }
            }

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

        return pipelines;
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
