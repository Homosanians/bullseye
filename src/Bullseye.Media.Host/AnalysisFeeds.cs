using System.Diagnostics.Metrics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Media.Host;

/// <summary>What the feed finds for a stream of a camera.</summary>
internal enum FeedStreamState
{
    /// <summary>The camera is not configured.</summary>
    NoCamera,

    /// <summary>The camera is configured without this stream.</summary>
    NoStream,

    /// <summary>The stream is configured and does not run now (it is being started again, or its camera is away).</summary>
    NotRunning,

    /// <summary>The stream runs; its hub is there to subscribe to.</summary>
    Running,
}

/// <summary>A stream of a camera as the feed finds it: its state, and its hub when it runs.</summary>
internal readonly record struct FeedStream(FeedStreamState State, LiveHub? Hub = null);

/// <summary>A picture's size in pixels.</summary>
internal readonly record struct PictureSize(int Width, int Height);

/// <summary>
/// The analysis feed: the encoded sub streams of a set of cameras, sent to the AI host on one multiplexed
/// call. The AI host adds and removes cameras at any time, at most <see cref="MaxCameras"/>; one call runs at a time, and
/// a second ends the first. Only a camera's sub stream is ever fed.
/// <para>
/// Recording comes first, and nothing here can make it wait. Each camera is a <see cref="LiveSubscriptionKind.Feed"/>
/// subscription of its stream's hub, which hands it frames as it hands them to a viewer, without waiting and under the
/// same cap: a camera that falls behind is cut by the hub (or, before any viewer, by the shared live budget), is told
/// <c>slow</c>, and the others go on. The one writer reads each subscription's channel without any hub lock. When the
/// stream itself stalls (the AI host stops reading), the pending write is the only thing that waits: every camera's
/// subscription fills and is cut by the same rule, so no hub, no recorder and no other subscriber waits.
/// </para>
/// <para>
/// Packets are batched (<see cref="FeedBatcher"/>): every <see cref="FlushInterval"/> or at 256 KiB. A packet's bytes are
/// the frame's own, wrapped without a copy where their lifetime is the managed array's (every frame the RTSP ingest makes,
/// and so the GOP cache's backlog too: the cache holds references, never pooled memory); anything else is copied and
/// counted (<c>bullseye.media.feed.copied_bytes</c>). A frame is taken (<see cref="LiveSubscription.Taken"/>) only once
/// the batch that holds it has been written, so the hub counts it against the camera until then.
/// </para>
/// <para>
/// When the call ends (the client cancels, the AI host dies, the host stops, a second call comes) every subscription is
/// disposed at once, from the cancellation itself, without waiting for a write that may never return.
/// </para>
/// </summary>
public sealed class AnalysisFeeds
{
    /// <summary>The most cameras one call is fed.</summary>
    public const int MaxCameras = 1024;

    /// <summary>How often the writer looks at the cameras for what they have.</summary>
    internal static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(5);

    /// <summary>How long the last batch, which tells every camera "stopping", may take when the host stops.</summary>
    internal static readonly TimeSpan StoppingWrite = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long one batch may take to be written before the call is ended: an AI host that is connected and reads nothing
    /// (paused, starved, stuck) is let go of, with everything the call holds, instead of being kept for as long as it lives.
    /// Hundreds of flush intervals; a live AI host reconnects at once.
    /// </summary>
    public static readonly TimeSpan DefaultWriteDeadline = TimeSpan.FromSeconds(5);

    /// <summary>How many of the AI host's control messages may wait for the writer; more wait in the client's stream.</summary>
    internal const int MaxQueuedControls = 64;

    /// <summary>How often a camera whose stream does not run, or has nothing to start from yet, is looked for again.</summary>
    internal static readonly TimeSpan RetrySubscribe = TimeSpan.FromMilliseconds(100);

    private readonly Func<string, StreamRole, FeedStream> _streams;
    private readonly Func<string, PictureSize?>? _mainPicture;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly CancellationToken _stopping;
    private readonly UpDownCounter<long> _cameras;
    private readonly Counter<long> _bytes;
    private readonly Counter<long> _batches;
    private readonly Counter<long> _cut;
    private readonly Counter<long> _copiedBytes;
    private readonly Lock _gate = new();
    private Call? _current;

    /// <param name="streams">Where a camera's stream is found: its state and its hub. Asked for the sub stream only.</param>
    /// <param name="meter">The core's meter.</param>
    /// <param name="time">The clock of the batches.</param>
    /// <param name="logger">Lines per call and per camera, never per packet.</param>
    /// <param name="stopping">Fires when the host stops: every camera is told <c>stopping</c> and the call ends.</param>
    /// <param name="writeDeadline">How long one batch may take to be written before the call is ended; <see cref="DefaultWriteDeadline"/> when null.</param>
    /// <param name="mainPicture">A camera's main stream picture size, null before its first keyframe: the shape its sub stream is analysed in.
    /// Never subscribes to the main stream.</param>
    internal AnalysisFeeds(Func<string, StreamRole, FeedStream> streams, Meter meter, TimeProvider time, ILogger logger, CancellationToken stopping, TimeSpan? writeDeadline = null, Func<string, PictureSize?>? mainPicture = null)
    {
        ArgumentNullException.ThrowIfNull(streams);
        ArgumentNullException.ThrowIfNull(meter);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _streams = streams;
        _mainPicture = mainPicture;
        _time = time;
        _logger = logger;
        _stopping = stopping;
        WriteDeadline = writeDeadline ?? DefaultWriteDeadline;
        _cameras = meter.CreateUpDownCounter<long>("bullseye.media.feed.cameras", unit: "{camera}", description: "Cameras the analysis feed is feeding now.");
        _bytes = meter.CreateCounter<long>("bullseye.media.feed.bytes", unit: "By", description: "Packet bytes the analysis feed wrote, by camera.");
        _batches = meter.CreateCounter<long>("bullseye.media.feed.batches", unit: "{batch}", description: "Batches the analysis feed wrote.");
        _cut = meter.CreateCounter<long>("bullseye.media.feed.cut", unit: "{cut}", description: "Cameras cut from the analysis feed because they fell behind, by camera.");
        _copiedBytes = meter.CreateCounter<long>("bullseye.media.feed.copied_bytes", unit: "By", description: "Packet bytes the analysis feed had to copy because their buffer's lifetime was not the managed array's.");
    }

    /// <summary>How long a batch waits at most before it is sent.</summary>
    public static TimeSpan FlushInterval => FeedBatcher.FlushInterval;

    /// <summary>How long one batch may take to be written before the call is ended.</summary>
    internal TimeSpan WriteDeadline { get; }

    /// <summary>Whether a call runs now.</summary>
    internal bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return _current is not null;
            }
        }
    }

    /// <summary>
    /// Serves one call: reads the AI host's changes to its cameras from <paramref name="controls"/> and writes batches with
    /// <paramref name="write"/> until <paramref name="callEnded"/> fires, a second call comes, or the host stops. Ends a call
    /// that runs. Returns when the call is over and every subscription of it is disposed. A batch that is not written within
    /// <see cref="WriteDeadline"/> ends the call; <paramref name="abort"/> then breaks off the transport's stream, so that
    /// what the pending write holds is let go of too.
    /// </summary>
    public async Task RunAsync(IAsyncStreamReader<Wire.FeedControl> controls, Func<Wire.FeedBatch, CancellationToken, Task> write, CancellationToken callEnded, Action? abort = null)
    {
        ArgumentNullException.ThrowIfNull(controls);
        ArgumentNullException.ThrowIfNull(write);
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(callEnded, _stopping);
        var call = new Call(this, ending);
        Call? previous;
        lock (_gate)
        {
            previous = _current;
            _current = call;
        }

        if (previous is not null)
        {
            HostLog.FeedReplaced(_logger);
            previous.End();
        }

        HostLog.FeedOpened(_logger);

        // Disposed from the cancellation itself: a write that never returns does not keep a subscription alive.
        using CancellationTokenRegistration disposeAll = ending.Token.UnsafeRegister(static state => ((Call)state!).DisposeAll(), call);
        Task reading = ReadAsync(controls, call, ending.Token);
        try
        {
            await call.RunAsync(write).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ending.IsCancellationRequested)
        {
            if (_stopping.IsCancellationRequested && !callEnded.IsCancellationRequested && !call.Replaced)
            {
                await call.SayStoppingAsync(write).ConfigureAwait(false);
            }
        }
        catch (TimeoutException)
        {
            // The AI host is there and reads nothing: the call ends, and the stream under it is broken off.
            HostLog.FeedStalled(_logger, (long)WriteDeadline.TotalMilliseconds);
            call.DisposeAll();
            abort?.Invoke();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or RpcException)
        {
            // The client went while a batch was being written: the call is over.
            HostLog.FeedWriteFailed(_logger, error);
        }
        finally
        {
            call.DisposeAll();
            await ending.CancelAsync().ConfigureAwait(false);
            lock (_gate)
            {
                if (_current == call)
                {
                    _current = null;
                }
            }

            await reading.ConfigureAwait(false);
            call.Forget();
            HostLog.FeedClosed(_logger, call.Replaced ? "replaced" : _stopping.IsCancellationRequested ? "stopping" : "the call ended");
        }
    }

    /// <summary>
    /// A camera's cut is said once per <see cref="CutLinesEvery"/> at most, across calls; the cuts not said are summed and
    /// said as one line when the interval is over. An AI host that does not keep up and adds its cameras again at once
    /// would otherwise write a line per camera per cut, for as long as it does so.
    /// </summary>
    internal void SayCut(string camera)
    {
        long now = _time.GetTimestamp();
        long interval = (long)(CutLinesEvery.TotalSeconds * _time.TimestampFrequency);
        bool say;
        (int Cameras, long Cuts)? summary = null;
        lock (_cutGate)
        {
            if (_unsaidCuts > 0 && now - _unsaidSince >= interval)
            {
                summary = (_unsaidCameras.Count, _unsaidCuts);
                _unsaidCuts = 0;
                _unsaidCameras.Clear();
            }

            say = !_cutSaidAt.TryGetValue(camera, out long at) || now - at >= interval;
            if (say)
            {
                _cutSaidAt[camera] = now;
            }
            else
            {
                if (_unsaidCuts == 0)
                {
                    _unsaidSince = now;
                }

                _unsaidCuts++;
                _unsaidCameras.Add(camera);
            }
        }

        if (summary is { } said)
        {
            HostLog.FeedCutsSummary(_logger, (int)CutLinesEvery.TotalMinutes, said.Cameras, said.Cuts);
        }

        if (say)
        {
            HostLog.FeedCameraCut(_logger, camera, "sub");
        }
    }

    /// <summary>How often a camera's cut is said at most.</summary>
    internal static readonly TimeSpan CutLinesEvery = TimeSpan.FromMinutes(5);

    private readonly Lock _cutGate = new();
    private readonly Dictionary<string, long> _cutSaidAt = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unsaidCameras = new(StringComparer.Ordinal);
    private long _unsaidCuts;
    private long _unsaidSince;

    private static async Task ReadAsync(IAsyncStreamReader<Wire.FeedControl> controls, Call call, CancellationToken ending)
    {
        try
        {
            while (await controls.MoveNext(ending).ConfigureAwait(false))
            {
                // Bounded: while the writer is behind, the client's own messages wait in its stream, not in this process.
                await call.Controls.Writer.WriteAsync(controls.Current, ending).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // The client's side of the call: a client that went or cancelled ends its reading, never the feed's writer by an exception here.
        catch (Exception)
#pragma warning restore CA1031
        {
            // The client finished sending, cancelled, or went: the writer's own token says whether the call is over.
        }
    }

    /// <summary>One call: the cameras it feeds, their subscriptions, the batches.</summary>
    private sealed class Call(AnalysisFeeds feeds, CancellationTokenSource ending)
    {
        private readonly List<CameraLane> _lanes = [];
        private readonly Dictionary<string, CameraLane> _byCamera = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ulong> _sequences = new(StringComparer.Ordinal);
        private readonly FeedBatcher _batcher = new(feeds._time);
        private readonly Lock _subscriptionsGate = new();
        private readonly HashSet<LiveSubscription> _subscriptions = [];
        private bool _disposedAll;
        private Wire.FeedControl? _control;
        private int _removeAt;
        private int _addAt;
        private int _refused;
        private (string Camera, string Reason)? _firstRefused;
        private int _replaced;

        public Channel<Wire.FeedControl> Controls { get; } = Channel.CreateBounded<Wire.FeedControl>(new BoundedChannelOptions(MaxQueuedControls) { SingleReader = true, SingleWriter = true });

        public bool Replaced => Volatile.Read(ref _replaced) == 1;

        public AnalysisFeeds Feeds => feeds;

        /// <summary>A second call came: this one ends.</summary>
        public void End()
        {
            Volatile.Write(ref _replaced, 1);
            try
            {
                ending.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Over already.
            }
        }

        public async Task RunAsync(Func<Wire.FeedBatch, CancellationToken, Task> write)
        {
            CancellationToken token = ending.Token;
            using var timer = new PeriodicTimer(Poll, feeds._time);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                Apply();
                _batcher.Fill(_lanes);
                Forget(done: true);
                if (_batcher.IsDue)
                {
                    bool full = _batcher.IsFull;
                    await WriteAsync(write, token).ConfigureAwait(false);
                    if (full)
                    {
                        // More may be waiting already: no pause before the next batch.
                        continue;
                    }
                }

                await timer.WaitForNextTickAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>The host stops: the last batch says so for every camera, within <see cref="StoppingWrite"/>.</summary>
        public async Task SayStoppingAsync(Func<Wire.FeedBatch, CancellationToken, Task> write)
        {
            var batch = new Wire.FeedBatch { SentUnixUs = UnixMicroseconds(feeds._time.GetUtcNow()) };
            batch.Ended.AddRange(_lanes.Where(lane => !lane.Done).Select(lane => new Wire.FeedEnded { CameraId = lane.CameraId, Reason = "stopping" }));
            if (batch.Ended.Count == 0)
            {
                return;
            }

            using var limit = new CancellationTokenSource(StoppingWrite, feeds._time);
            try
            {
                await write(batch, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A goodbye on a call that may be broken: whatever goes wrong, the stop goes on.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        /// <summary>A feed subscription to <paramref name="hub"/>, or null: none to be had now, or the call is over.</summary>
        public LiveSubscription? Subscribe(LiveHub hub)
        {
            lock (_subscriptionsGate)
            {
                if (_disposedAll)
                {
                    return null;
                }

                LiveSubscription? subscription = hub.Subscribe(LiveSubscriptionKind.Feed);
                if (subscription is not null)
                {
                    _subscriptions.Add(subscription);
                }

                return subscription;
            }
        }

        public void Drop(LiveSubscription subscription)
        {
            lock (_subscriptionsGate)
            {
                _subscriptions.Remove(subscription);
            }

            subscription.Dispose();
        }

        /// <summary>Disposes every subscription of the call, now and for good. Safe from any thread, more than once.</summary>
        public void DisposeAll()
        {
            LiveSubscription[] all;
            lock (_subscriptionsGate)
            {
                _disposedAll = true;
                all = [.. _subscriptions];
                _subscriptions.Clear();
            }

            foreach (LiveSubscription subscription in all)
            {
                subscription.Dispose();
            }
        }

        public ulong NextSequence(string camera) => _sequences[camera] = _sequences.GetValueOrDefault(camera) + 1;

        public ulong CurrentSequence(string camera) => _sequences.GetValueOrDefault(camera);

        public bool FedBefore(string camera) => _sequences.ContainsKey(camera);

        /// <summary>Takes the cameras out that are done (<paramref name="done"/>), or every camera at the end of the call.</summary>
        public void Forget(bool done = false)
        {
            for (int i = _lanes.Count - 1; i >= 0; i--)
            {
                CameraLane lane = _lanes[i];
                if (!done || lane.Done)
                {
                    _lanes.RemoveAt(i);
                    _byCamera.Remove(lane.CameraId);
                    feeds._cameras.Add(-1);
                }
            }
        }

        public void CountCut(string camera)
        {
            feeds._cut.Add(1, new KeyValuePair<string, object?>("camera", camera));
            feeds.SayCut(camera);
        }

        public ByteString Wrap(ReadOnlyMemory<byte> data)
        {
            // An array's lifetime is its references': the packet's own keeps it alive until the write is done. That holds
            // only because no array of the media path is pooled: a pooled array also passes TryGetArray, and would be
            // given back and written over while the packet still points at it. AnalysisFeedsTests pins that the media
            // projects use no pool; a change that pools frames must copy here (or wrap only what it can keep alive).
            if (MemoryMarshal.TryGetArray(data, out ArraySegment<byte> _))
            {
                return UnsafeByteOperations.UnsafeWrap(data);
            }

            feeds._copiedBytes.Add(data.Length);
            return ByteString.CopyFrom(data.Span);
        }

        public FeedStream Find(string camera) => feeds._streams(camera, StreamRole.Sub);

        public PictureSize? MainPicture(string camera) => feeds._mainPicture?.Invoke(camera);

        /// <summary>
        /// Applies the AI host's control messages, as far as the batch has room for the ends they cause: a message of very many
        /// ids is applied over several batches, each bounded, and what is left of it waits here. Refusals are said once per
        /// message, as a count with the first of them.
        /// </summary>
        private void Apply()
        {
            while (!_batcher.IsFull)
            {
                if (_control is null)
                {
                    if (!Controls.Reader.TryRead(out _control))
                    {
                        return;
                    }

                    _removeAt = 0;
                    _addAt = 0;
                    _refused = 0;
                    _firstRefused = null;
                }

                Wire.FeedControl control = _control;
                while (_removeAt < control.RemoveCameraIds.Count && !_batcher.IsFull)
                {
                    string camera = control.RemoveCameraIds[_removeAt++];
                    if (_byCamera.Remove(camera, out CameraLane? lane))
                    {
                        lane.Close();
                        _lanes.Remove(lane);
                        feeds._cameras.Add(-1);
                        _batcher.Add(new Wire.FeedEnded { CameraId = camera, Reason = "removed" });
                    }
                }

                while (_removeAt == control.RemoveCameraIds.Count && _addAt < control.AddCameraIds.Count && !_batcher.IsFull)
                {
                    string camera = control.AddCameraIds[_addAt++];
                    if (_byCamera.ContainsKey(camera))
                    {
                        continue;
                    }

                    // An id that is no camera's is answered without being named in a line or a tag.
                    bool valid = SegmentPath.IsValidCameraId(camera);
                    FeedStreamState state = valid ? Find(camera).State : FeedStreamState.NoCamera;
                    if (_lanes.Count >= MaxCameras || state is FeedStreamState.NoCamera or FeedStreamState.NoStream)
                    {
                        _refused++;
                        if (valid && _firstRefused is null)
                        {
                            _firstRefused = (camera, _lanes.Count >= MaxCameras ? "the call feeds the most cameras it may" : state == FeedStreamState.NoCamera ? "no such camera is configured" : "the camera has no sub stream");
                        }

                        _batcher.Add(new Wire.FeedEnded { CameraId = camera, Reason = "refused" });
                        continue;
                    }

                    var added = new CameraLane(this, camera);
                    _lanes.Add(added);
                    _byCamera.Add(camera, added);
                    feeds._cameras.Add(1);
                }

                if (_removeAt < control.RemoveCameraIds.Count || _addAt < control.AddCameraIds.Count)
                {
                    // The batch is full: the rest of this message waits for the next one.
                    return;
                }

                if (_refused > 0)
                {
                    HostLog.FeedCamerasRefused(feeds._logger, _refused, _firstRefused?.Camera ?? "(not a camera id)", _firstRefused?.Reason ?? "the id is not a camera id");
                }

                _control = null;
            }
        }


        private async Task WriteAsync(Func<Wire.FeedBatch, CancellationToken, Task> write, CancellationToken token)
        {
            Wire.FeedBatch? batch = _batcher.Take(out IReadOnlyList<(FeedLane Lane, FeedItem Item)> taken);
            if (batch is null)
            {
                return;
            }

            // A write that stalls is abandoned when the call ends; nothing else waits on it.
            await write(batch, token).WaitAsync(feeds.WriteDeadline, feeds._time, token).ConfigureAwait(false);
            feeds._batches.Add(1);
            foreach ((FeedLane _, FeedItem item) in taken)
            {
                if (item.Packet is { } packet)
                {
                    feeds._bytes.Add(packet.Data.Length, new KeyValuePair<string, object?>("camera", packet.CameraId));
                }

                // Written: the hub may count the frame as dealt with, and a sent backlog is let go of.
                if (item.From is { } from && item.Unit is { } unit)
                {
                    from.Taken(unit);
                }

                item.LastOfBacklog?.ReleaseBacklog();
            }
        }
    }

    /// <summary>One camera of a call: its subscription, which it makes again when the stream starts over, and its items.</summary>
    private sealed class CameraLane(Call call, string camera) : FeedLane
    {
        private LiveSubscription? _subscription;
        private IReadOnlyList<AccessUnit> _backlog = [];
        private int _backlogAt;
        private bool _codecDue;
        private bool _pictureMissing;
        private AccessUnit? _held;
        private bool _breakNext = call.FedBefore(camera);
        private bool _subscribedOnce;
        private string? _endReason;
        private FeedItem? _head;
        private long _retryAt;

        public override string CameraId => camera;

        /// <summary>Its end has gone into a batch: nothing more comes from it.</summary>
        public bool Done { get; private set; }

        public override bool TryPeek(out FeedItem item)
        {
            if (_head is null && !Done)
            {
                _head = Next();
            }

            item = _head!;
            return _head is not null;
        }

        public override void Advance()
        {
            FeedItem item = _head ?? throw new InvalidOperationException("Nothing was looked at.");
            _head = null;

            // Numbered as it is taken, not as it is looked at: a packet looked at and then dropped (the camera removed)
            // takes no number, so the numbers of what is sent have no gap.
            if (item.Packet is { } packet)
            {
                packet.Sequence = call.NextSequence(camera);
            }

            if (item.Ended is not null)
            {
                Close();
                Done = true;
            }
            else if (item.Codec is not null)
            {
                _codecDue = false;
            }
            else if (item.From is null)
            {
                _backlogAt++;
            }
        }

        /// <summary>The camera leaves the call: its subscription is disposed and nothing more comes from it.</summary>
        public void Close()
        {
            if (_subscription is { } subscription)
            {
                _subscription = null;
                call.Drop(subscription);
            }

            _held = null;
            _head = null;
            Done = true;
        }

        private FeedItem? Next()
        {
            // At most one new subscription per look: a stream that starts over at once is looked at again next time.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (_endReason is { } reason)
                {
                    return new FeedItem { Ended = new Wire.FeedEnded { CameraId = camera, Reason = reason } };
                }

                if (_subscription is null && !TrySubscribe())
                {
                    if (_endReason is not null)
                    {
                        continue;
                    }

                    return null;
                }

                LiveSubscription subscription = _subscription!;
                if (_codecDue)
                {
                    return new FeedItem { Codec = CodecOf(subscription.Configuration) };
                }

                if (_backlogAt < _backlog.Count)
                {
                    AccessUnit unit = _backlog[_backlogAt];
                    return new FeedItem { Packet = PacketOf(unit), Unit = unit, LastOfBacklog = _backlogAt == _backlog.Count - 1 ? subscription : null };
                }

                if (_held is { } held)
                {
                    _held = null;
                    return new FeedItem { Packet = PacketOf(held), Unit = held, From = subscription };
                }

                if (subscription.End == LiveEnd.TooSlow)
                {
                    // Cut by the hub's rule or the live budget: what it had not read is dropped, and the camera is told.
                    _subscription = null;
                    call.Drop(subscription);
                    call.CountCut(camera);
                    _endReason = "slow";
                    continue;
                }

                if (subscription.Frames.TryRead(out AccessUnit? live))
                {
                    // The main stream showed its picture after the codec went: a new codec says it, just before a keyframe, so
                    // the analysis opens again with the right shape without losing a group of pictures.
                    if (_pictureMissing && live.IsKeyframe && call.MainPicture(camera) is not null)
                    {
                        _held = live;
                        return new FeedItem { Codec = CodecOf(subscription.Configuration) };
                    }

                    return new FeedItem { Packet = PacketOf(live), Unit = live, From = subscription };
                }

                if (subscription.End == LiveEnd.None)
                {
                    return null;
                }

                // Restarted (a new session, a break) or closed (the stream was stopped or made again): what it had has
                // all been read; the camera subscribes again, with a new codec and the break said on its next packet.
                _subscription = null;
                call.Drop(subscription);
                _breakNext = true;
            }

            return null;
        }

        private bool TrySubscribe()
        {
            // A stream that is away is asked for again a few times a second, not at every look.
            TimeProvider time = call.Feeds._time;
            if (_retryAt != 0 && time.GetTimestamp() < _retryAt)
            {
                return false;
            }

            _retryAt = time.GetTimestamp() + (long)(RetrySubscribe.TotalSeconds * time.TimestampFrequency);
            FeedStream stream = call.Find(camera);
            switch (stream.State)
            {
                case FeedStreamState.NoCamera:
                case FeedStreamState.NoStream:
                    _endReason = _subscribedOnce ? "camera_gone" : "refused";
                    return false;
                case FeedStreamState.Running when stream.Hub is { } hub && call.Subscribe(hub) is { } subscription:
                    _subscription = subscription;
                    _backlog = subscription.Backlog;
                    _backlogAt = 0;
                    _codecDue = true;
                    _subscribedOnce = true;
                    return true;
                default:
                    // Not running now, or nothing to start from yet: asked again at the next look.
                    return false;
            }
        }

        private Wire.FeedPacket PacketOf(AccessUnit unit)
        {
            uint flags = (unit.IsKeyframe ? 1u : 0u) | (unit.TimelineBroke || _breakNext ? 2u : 0u);
            _breakNext = false;
            return new Wire.FeedPacket
            {
                CameraId = camera,
                UnixUs = UnixMicroseconds(unit.Time.ToUtc()),
                Flags = flags,
                Data = call.Wrap(unit.Data),
            };
        }

        private Wire.FeedCodec CodecOf(CodecConfiguration configuration)
        {
            var codec = new Wire.FeedCodec
            {
                CameraId = camera,
                Codec = configuration.Codec == VideoCodec.H264 ? "h264" : "h265",
                Width = configuration.Width,
                Height = configuration.Height,

                // The record is the configuration's own array, never changed after it was made.
                ConfigurationRecord = call.Wrap(configuration.ConfigurationRecord),
                FromSequence = call.CurrentSequence(camera) + 1,
            };
            foreach (ReadOnlyMemory<byte> set in configuration.AnnexBParameterSets)
            {
                codec.AnnexbParameterSets.Add(UnsafeByteOperations.UnsafeWrap(set));
            }

            // The shape the camera frames: the main stream's, read from its pipeline, never subscribed to.
            PictureSize? picture = call.MainPicture(camera);
            _pictureMissing = picture is null;
            if (picture is { } size)
            {
                codec.PictureWidth = size.Width;
                codec.PictureHeight = size.Height;
            }

            return codec;
        }
    }

    private static long UnixMicroseconds(DateTimeOffset at) => (at - DateTimeOffset.UnixEpoch).Ticks / TimeSpan.TicksPerMicrosecond;
}
