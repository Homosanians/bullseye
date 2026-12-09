using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Feed;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Ai.Host;

/// <summary>How the feed client behaves; the defaults are the design's.</summary>
public sealed record FeedClientOptions
{
    /// <summary>Packets waiting for a camera's reader. Past this, the camera's packets are dropped until its next keyframe.</summary>
    public int ChannelCapacity { get; init; } = 256;

    /// <summary>The first wait before a camera is added again, or the call is opened again; it doubles up to <see cref="MaxBackoff"/>.</summary>
    public TimeSpan MinBackoff { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>A camera that flowed this long before it ended starts its backoff again from <see cref="MinBackoff"/>.</summary>
    public TimeSpan SettledAfter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often the control side looks for cameras due to be added again.</summary>
    public TimeSpan ControlTick { get; init; } = TimeSpan.FromMilliseconds(250);
}

/// <summary>
/// The AI host's side of the analysis feed: one <c>OpenAnalysisFeed</c> call over the media core's Unix socket, with the AI
/// host's token, split into one <see cref="IAnalysisFeed"/> per camera.
/// </summary>
/// <remarks>
/// <para>
/// The read loop does no work but the split. Each packet is copied once into the camera's <see cref="PacketBuffer"/>, and the
/// copy goes on into the camera's channel without waiting. A camera whose channel holds <see cref="FeedClientOptions.ChannelCapacity"/>
/// packets drops its packets, and starts again at its next keyframe with the timeline-broke flag. So a slow camera in the AI host
/// never holds back the others, and the loop never stops reading. The media core ends a call whose reader stops for 5 s.
/// </para>
/// <para>
/// After <c>FeedEnded</c> a camera is added again with a backoff of 1 s to 30 s, except after <c>refused</c> and <c>removed</c>.
/// A call that ends is opened again with the same backoff. After <c>stopping</c> no camera is added on its own; the call that
/// ends with it is opened again with the backoff, because the supervisor brings the media core back.
/// </para>
/// </remarks>
public sealed class FeedClient : IAsyncDisposable, IFeedSource
{
    private readonly Wire.MediaCoreControl.MediaCoreControlClient _client;
    private readonly string _token;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly FeedClientOptions _options;
    private readonly ConcurrentDictionary<string, CameraFeed> _cameras = new(StringComparer.Ordinal);
    private readonly HashSet<string> _desired = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _adds = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Counter<long> _bytes;
    private readonly Counter<long> _restarts;
    private readonly Counter<long> _dropped;
    private TaskCompletionSource _kick = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _loop;
    private int _calls;
    private long _reopenDelayTicks;
    private bool _disposed;

    /// <param name="client">The client of the media core's feed socket (<see cref="UnixSocketChannel"/>). Every call goes over its one channel, which reconnects by itself; the caller owns the channel and disposes of it after this client.</param>
    /// <param name="token">The AI host's token (<c>ai-host.key</c>), presented as a bearer token.</param>
    /// <param name="meter">The AI host's meter, <c>Bullseye.Ai</c>.</param>
    public FeedClient(Wire.MediaCoreControl.MediaCoreControlClient client, string token, TimeProvider time, ILogger logger, Meter meter, FeedClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrEmpty(token);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(meter);
        _client = client;
        _token = token;
        _time = time;
        _logger = logger;
        _options = options ?? new FeedClientOptions();
        _bytes = meter.CreateCounter<long>("bullseye.ai.feed.bytes", unit: "By", description: "Packet bytes received on the analysis feed.");
        _restarts = meter.CreateCounter<long>("bullseye.ai.feed.restarts", unit: "{restart}", description: "Cameras added again after their feed ended (tagged camera), and feed calls opened again (no tag).");
        _dropped = meter.CreateCounter<long>("bullseye.ai.feed.dropped", unit: "{packet}", description: "Packets dropped because the camera's reader in the AI host fell behind.");
    }

    /// <summary>Feed calls opened so far.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>The wait before the call is opened again, while the client waits; zero otherwise.</summary>
    internal TimeSpan ReopenDelay => TimeSpan.FromTicks(Volatile.Read(ref _reopenDelayTicks));

    /// <summary>How many times <paramref name="camera"/> was asked for, on any call.</summary>
    internal int AddsOf(string camera)
    {
        lock (_gate)
        {
            return _adds.GetValueOrDefault(camera);
        }
    }

    /// <summary>
    /// The one channel to the media core's feed socket at <paramref name="socketPath"/>, over HTTP/2 without TLS (the kernel checks the
    /// peer). Make it once for the AI host's life; it connects again by itself after the media core restarts.
    /// </summary>
    public static GrpcChannel UnixSocketChannel(string socketPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(socketPath);
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellation) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellation).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        // Recorded reads send a keyframe whole in one batch: up to RecordedReadLimits.MaxMessageBytes, above gRPC's 4 MB default.
        return GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = true,
            MaxReceiveMessageSize = Wire.RecordedReadLimits.MaxMessageBytes,
        });
    }

    /// <summary>Starts the call. Cameras can be set before or after.</summary>
    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _loop ??= Task.Run(() => RunAsync(_stop.Token));
        }
    }

    /// <summary>The cameras to feed from now on, from the analysis configuration. A camera left out is removed. After the client is disposed it does nothing.</summary>
    public void SetCameras(IEnumerable<string> cameras)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var wanted = new HashSet<string>(cameras, StringComparer.Ordinal);
            _desired.Clear();
            _desired.UnionWith(wanted);
            foreach (string camera in wanted)
            {
                CameraFeed feed = _cameras.GetOrAdd(camera, id => new CameraFeed(id));
                feed.Refused = false;
            }

            foreach (CameraFeed feed in _cameras.Values)
            {
                if (!wanted.Contains(feed.CameraId) && !feed.Requested)
                {
                    // Not on the call: it ends here.
                    Finish(feed, "removed");
                }
            }
        }

        Kick();
    }

    /// <summary>The camera's feed, or null when the camera is not set.</summary>
    public IAnalysisFeed? Feed(string cameraId) => _cameras.TryGetValue(cameraId, out CameraFeed? feed) ? feed : null;

    /// <summary>The camera's packet buffer, for a trigger seek; null when the camera is not set.</summary>
    public PacketBuffer? Buffer(string cameraId) => _cameras.TryGetValue(cameraId, out CameraFeed? feed) ? feed.Buffer : null;

    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stop.Cancel();
            loop = _loop;
        }

        try
        {
            if (loop is not null)
            {
                await loop.ConfigureAwait(false);
            }
        }
        finally
        {
            // Every reader is told, whatever the loop did.
            lock (_gate)
            {
                foreach (CameraFeed feed in _cameras.Values)
                {
                    Finish(feed, "stopped");
                }
            }

            _stop.Dispose();
        }
    }

    /// <summary>A time on the wire; one outside what a date can hold is pinned to the nearest end rather than thrown.</summary>
    private static DateTimeOffset FromUnixMicroseconds(long microseconds)
    {
        long most = (DateTimeOffset.MaxValue.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10;
        long least = (DateTimeOffset.MinValue.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10;
        return DateTimeOffset.UnixEpoch.AddTicks(Math.Clamp(microseconds, least, most) * 10);
    }

    private static StreamFormat Format(Wire.FeedCodec codec) => new(
        codec.Codec,
        codec.Width,
        codec.Height,
        codec.ConfigurationRecord.ToByteArray(),
        [.. codec.AnnexbParameterSets.Select(set => (ReadOnlyMemory<byte>)set.ToByteArray())])
    {
        Picture = codec.PictureWidth > 0 && codec.PictureHeight > 0 ? new PictureShape(codec.PictureWidth, codec.PictureHeight) : null,
    };

    private void Finish(CameraFeed feed, string reason)
    {
        feed.Post(new FeedItem.Ended(reason));
        feed.Complete();
        _cameras.TryRemove(new KeyValuePair<string, CameraFeed>(feed.CameraId, feed));
    }

    private async Task RunAsync(CancellationToken stop)
    {
        TimeSpan backoff = _options.MinBackoff;
        while (!stop.IsCancellationRequested)
        {
            bool delivered = false;
            Interlocked.Increment(ref _calls);
            using var call = CancellationTokenSource.CreateLinkedTokenSource(stop);
            try
            {
                using AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> feed = _client.OpenAnalysisFeed(new Metadata { { "authorization", "Bearer " + _token } }, cancellationToken: call.Token);
                AiLog.FeedOpened(_logger);
                Task control = ControlAsync(feed.RequestStream, call.Token);
                try
                {
                    while (await feed.ResponseStream.MoveNext(call.Token).ConfigureAwait(false))
                    {
                        delivered = true;
                        Split(feed.ResponseStream.Current);
                    }
                }
                finally
                {
                    await call.CancelAsync().ConfigureAwait(false);
                    await control.ConfigureAwait(false);
                }
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                // Disposed. gRPC ends a cancelled call with its own RpcException (Cancelled), which is no failure to log.
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Whatever ended the call, a broken message included, the loop lives on: every camera depends on it.
                AiLog.FeedCallFailed(_logger, error is RpcException rpc ? rpc.StatusCode.ToString() : error.GetType().Name);
            }

            Disconnected();
            if (stop.IsCancellationRequested)
            {
                return;
            }

            backoff = delivered ? _options.MinBackoff : backoff;
            AiLog.FeedReopening(_logger, (long)backoff.TotalMilliseconds);
            _restarts.Add(1);
            try
            {
                Task wait = Task.Delay(backoff, _time, stop);
                Volatile.Write(ref _reopenDelayTicks, backoff.Ticks);
                await wait.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                Volatile.Write(ref _reopenDelayTicks, 0);
            }

            backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, _options.MaxBackoff.Ticks));
        }
    }

    /// <summary>The call's control side: adds and removes cameras as they are set, and adds an ended camera again when its backoff is over.</summary>
    private async Task ControlAsync(IClientStreamWriter<Wire.FeedControl> requests, CancellationToken call)
    {
        try
        {
            while (!call.IsCancellationRequested)
            {
                // The wake-ups are armed before the pass reads the clock, so a kick or a tick that falls during the pass makes
                // another pass rather than being missed.
                Task kicked = Kicked();
                Task tick = Task.Delay(_options.ControlTick, _time, call);
                Wire.FeedControl? control = Changes();
                if (control is not null)
                {
                    await requests.WriteAsync(control, call).ConfigureAwait(false);
                }

                await Task.WhenAny(kicked, tick).ConfigureAwait(false);
                call.ThrowIfCancellationRequested();
            }
        }
        catch (Exception error) when (error is OperationCanceledException or RpcException or InvalidOperationException or IOException or ObjectDisposedException)
        {
            // The call ended; the read side opens the next one.
        }
    }

    /// <summary>Completes at the next <see cref="Kick"/>.</summary>
    private Task Kicked()
    {
        TaskCompletionSource current = Volatile.Read(ref _kick);
        if (current.Task.IsCompleted)
        {
            _ = Interlocked.CompareExchange(ref _kick, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), current);
            current = Volatile.Read(ref _kick);
        }

        return current.Task;
    }

    /// <summary>Wakes the control side: the cameras changed, or one ended.</summary>
    private void Kick() => Volatile.Read(ref _kick).TrySetResult();

    private Wire.FeedControl? Changes()
    {
        var control = new Wire.FeedControl();
        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            foreach (CameraFeed feed in _cameras.Values)
            {
                bool wanted = _desired.Contains(feed.CameraId);
                if (wanted && !feed.Requested && !feed.Refused && feed.RetryAt <= now)
                {
                    if (feed.RetryAt != DateTimeOffset.MinValue)
                    {
                        _restarts.Add(1, new KeyValuePair<string, object?>("camera", feed.CameraId));
                    }

                    feed.Requested = true;
                    feed.RetryAt = DateTimeOffset.MinValue;
                    feed.AddedAt = now;
                    control.AddCameraIds.Add(feed.CameraId);
                    _adds[feed.CameraId] = _adds.GetValueOrDefault(feed.CameraId) + 1;
                }
                else if (!wanted && feed.Requested && !feed.Removing)
                {
                    feed.Removing = true;
                    control.RemoveCameraIds.Add(feed.CameraId);
                }
            }
        }

        return control.AddCameraIds.Count > 0 || control.RemoveCameraIds.Count > 0 ? control : null;
    }

    /// <summary>One batch into the cameras' channels. Nothing here waits.</summary>
    private void Split(Wire.FeedBatch batch)
    {
        // A codec applies from its own sequence: the packets of the batch before it still decode with the old configuration (the
        // end of a group of pictures, when the media core says the camera's picture just before the next keyframe).
        List<Wire.FeedCodec>? codecs = batch.Codecs.Count > 0 ? [.. batch.Codecs] : null;
        foreach (Wire.FeedPacket packet in batch.Packets)
        {
            if (!_cameras.TryGetValue(packet.CameraId, out CameraFeed? feed))
            {
                continue;
            }

            ApplyCodecs(codecs, packet.CameraId, packet.Sequence);

            ReadOnlyMemory<byte> data = packet.Data.Memory;
            _bytes.Add(data.Length, new KeyValuePair<string, object?>("camera", feed.CameraId));
            bool keyframe = (packet.Flags & 1u) != 0;
            var unit = new EncodedUnit(packet.Sequence, FromUnixMicroseconds(packet.UnixUs), keyframe, (packet.Flags & 2u) != 0, data);
            bool room = feed.Queued < _options.ChannelCapacity;
            bool deliver = room && (!feed.AwaitingKeyframe || keyframe);

            // The buffer indexes the unit with the media core's own flags: a local drop is the reader's gap, not the stream's.
            PacketBuffer.Held held = feed.Buffer.Hold(unit, handOn: deliver);
            if (deliver)
            {
                if (feed.Dropping)
                {
                    // The first packet after a drop: the reader's decoder starts again here.
                    held = held with { Unit = held.Unit with { TimelineBroke = true } };
                    feed.Dropping = false;
                }

                feed.AwaitingKeyframe = false;
                feed.PostUnit(held);
            }
            else
            {
                if (!room && !feed.Dropping)
                {
                    feed.Dropping = true;
                    AiLog.FeedCameraBehind(_logger, feed.CameraId, _options.ChannelCapacity);
                }

                if (feed.Dropping)
                {
                    feed.AwaitingKeyframe = true;
                    _dropped.Add(1, new KeyValuePair<string, object?>("camera", feed.CameraId));
                }
            }
        }

        // The codecs whose first packet comes in a later batch.
        ApplyCodecs(codecs, camera: null, before: ulong.MaxValue);

        if (batch.Ended.Count > 0)
        {
            DateTimeOffset now = _time.GetUtcNow();
            lock (_gate)
            {
                foreach (Wire.FeedEnded ended in batch.Ended)
                {
                    if (_cameras.TryGetValue(ended.CameraId, out CameraFeed? feed))
                    {
                        End(feed, ended.Reason, now);
                    }
                }
            }

            Kick();
        }
    }

    // Posts, in order, the batch's codecs of the camera (every camera when null) that apply at or before the packet numbered
    // before: a new configuration, so what the buffer holds decodes with the old one and the decoder waits for a keyframe.
    private void ApplyCodecs(List<Wire.FeedCodec>? codecs, string? camera, ulong before)
    {
        for (int at = 0; codecs is not null && at < codecs.Count;)
        {
            Wire.FeedCodec codec = codecs[at];
            if ((camera is not null && !string.Equals(codec.CameraId, camera, StringComparison.Ordinal)) || codec.FromSequence > before)
            {
                at++;
                continue;
            }

            codecs.RemoveAt(at);
            if (_cameras.TryGetValue(codec.CameraId, out CameraFeed? feed))
            {
                feed.Buffer.Clear();
                feed.AwaitingKeyframe = true;
                feed.Post(new FeedItem.Format(Format(codec)));
            }
        }
    }

    private void End(CameraFeed feed, string reason, DateTimeOffset now)
    {
        AiLog.FeedCameraEnded(_logger, feed.CameraId, reason);
        feed.Requested = false;
        feed.Removing = false;
        feed.Buffer.Clear();
        feed.AwaitingKeyframe = true;
        if (!_desired.Contains(feed.CameraId))
        {
            Finish(feed, reason);
            return;
        }

        switch (reason)
        {
            case "refused":
                feed.Refused = true;
                break;
            case "removed":
                // Removed and set again at once: added again now.
                feed.RetryAt = DateTimeOffset.MinValue;
                break;
            case "stopping":
                // The call ends with the media core; the next call adds it (Disconnected clears the wait).
                feed.RetryAt = DateTimeOffset.MaxValue;
                break;
            default:
                feed.Backoff = now - feed.AddedAt >= _options.SettledAfter || feed.Backoff == TimeSpan.Zero
                    ? _options.MinBackoff
                    : TimeSpan.FromTicks(Math.Min(feed.Backoff.Ticks * 2, _options.MaxBackoff.Ticks));
                feed.RetryAt = now + feed.Backoff;
                break;
        }

        // Told only once its wait is set, so that a reader who sees the end sees the camera's backoff too.
        feed.Post(new FeedItem.Ended(reason));
    }

    /// <summary>The call ended: every camera on it is told, and is added again on the next call.</summary>
    private void Disconnected()
    {
        lock (_gate)
        {
            foreach (CameraFeed feed in _cameras.Values)
            {
                bool was = feed.Requested;
                feed.Requested = false;
                feed.Removing = false;
                feed.RetryAt = DateTimeOffset.MinValue;
                feed.Buffer.Clear();
                feed.AwaitingKeyframe = true;
                if (!_desired.Contains(feed.CameraId))
                {
                    Finish(feed, "removed");
                }
                else if (was)
                {
                    feed.Post(new FeedItem.Ended("disconnected"));
                }
            }
        }
    }

    /// <summary>One camera's part of the call.</summary>
    private sealed class CameraFeed(string cameraId) : IAnalysisFeed
    {
        private readonly Channel<Entry> _channel = Channel.CreateUnbounded<Entry>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        private int _queued;
        private int _reading;

        public string CameraId { get; } = cameraId;

        public PacketBuffer Buffer { get; } = new();

        /// <summary>Packets waiting for the reader.</summary>
        public int Queued => Volatile.Read(ref _queued);

        // The read loop's own state of the camera.
        public bool AwaitingKeyframe { get; set; } = true;

        public bool Dropping { get; set; }

        // The control state, under the client's lock.
        public bool Requested { get; set; }

        public bool Removing { get; set; }

        public bool Refused { get; set; }

        public DateTimeOffset RetryAt { get; set; } = DateTimeOffset.MinValue;

        public DateTimeOffset AddedAt { get; set; }

        public TimeSpan Backoff { get; set; }

        public void Post(FeedItem item) => _channel.Writer.TryWrite(new Entry(item, null));

        public void PostUnit(in PacketBuffer.Held held)
        {
            Interlocked.Increment(ref _queued);
            if (!_channel.Writer.TryWrite(new Entry(new FeedItem.Unit(held.Unit), held)))
            {
                Interlocked.Decrement(ref _queued);
            }
        }

        public void Complete() => _channel.Writer.TryComplete();

        public async IAsyncEnumerable<FeedItem> ReadAsync([EnumeratorCancellation] CancellationToken cancellation)
        {
            if (Interlocked.Exchange(ref _reading, 1) == 1)
            {
                throw new InvalidOperationException($"The feed of {CameraId} already has a reader.");
            }

            try
            {
                while (await _channel.Reader.WaitToReadAsync(cancellation).ConfigureAwait(false))
                {
                    while (_channel.Reader.TryRead(out Entry entry))
                    {
                        if (entry.Held is { } held)
                        {
                            Interlocked.Decrement(ref _queued);
                            yield return entry.Item;

                            // The reader asked for the next item: it is done with this unit's bytes.
                            Buffer.Release(held);
                        }
                        else
                        {
                            yield return entry.Item;
                        }
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _reading, 0);
            }
        }

        private readonly record struct Entry(FeedItem Item, PacketBuffer.Held? Held);
    }
}
