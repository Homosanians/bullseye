using System.Collections.Immutable;
using System.Diagnostics.Metrics;
using System.Threading.Channels;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Where the event log's changes are announced: the push and e-mail of later tasks, the event stream
/// of the browser and the timeline marks all listen here.
/// </summary>
public interface IEventBus
{
    /// <summary>Never blocks. Each subscriber has its own queue of 1,000; when it is full the oldest change is dropped, counted and logged at Warning.</summary>
    void Publish(EventChange change);

    /// <summary>
    /// Calls <paramref name="handler"/> for every change published from now on, one at a time and in order, on a task of
    /// its own. A handler that throws loses that change and is called again with the next. Dispose to stop.
    /// </summary>
    IDisposable Subscribe(string name, Func<EventChange, CancellationToken, ValueTask> handler);
}

/// <summary>
/// The bus: a bounded queue and a pump task per subscriber, so a slow listener costs the others and the
/// publisher nothing. A subscriber that cannot keep up loses its oldest changes, never the newest.
/// </summary>
public sealed class EventBus : IEventBus, IDisposable
{
    /// <summary>How many changes wait for one subscriber.</summary>
    public const int QueueLength = 1000;

    // A drop is logged for the first of a run and then once for each hundred, so a stuck listener does not fill the log.
    private const int LogEveryDrops = 100;

    private readonly ILogger _logger;
    private readonly Counter<long> _published;
    private readonly Counter<long> _dropped;
    private readonly Lock _gate = new();
    private ImmutableArray<Subscription> _subscriptions = [];
    private bool _disposed;

    public EventBus(ILoggerFactory loggers, Meter meter)
    {
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(meter);
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
        _published = meter.CreateCounter<long>("bullseye.control.events.published", "{change}", "Changes published on the event bus.");
        _dropped = meter.CreateCounter<long>("bullseye.control.events.dropped", "{change}", "Changes dropped from a subscriber's queue because it was full.");
    }

    /// <summary>How many changes were dropped from subscribers' queues, over all subscribers.</summary>
    public long Dropped => Interlocked.Read(ref _droppedTotal);

    private long _droppedTotal;

    public void Publish(EventChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        _published.Add(1);
        foreach (Subscription subscription in _subscriptions)
        {
            subscription.Offer(change);
        }
    }

    public IDisposable Subscribe(string name, Func<EventChange, CancellationToken, ValueTask> handler)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new Subscription(this, name, handler);
        lock (_gate)
        {
            if (_disposed)
            {
                subscription.Dispose();
                return subscription;
            }

            _subscriptions = _subscriptions.Add(subscription);
        }

        subscription.Start();
        return subscription;
    }

    public void Dispose()
    {
        ImmutableArray<Subscription> all;
        lock (_gate)
        {
            _disposed = true;
            all = _subscriptions;
            _subscriptions = [];
        }

        foreach (Subscription subscription in all)
        {
            subscription.Dispose();
        }
    }

    /// <summary>
    /// Waits until the subscriber <paramref name="name"/> has handled (or dropped) every change published to it so far: a test's way to know a change
    /// reached its listener, as <c>AutotrackRuleStarter.SettledAsync</c> knows a start came to its outcome.
    /// </summary>
    internal async Task SettledAsync(string name)
    {
        foreach (Subscription subscription in _subscriptions.Where(each => string.Equals(each.Name, name, StringComparison.Ordinal)))
        {
            await subscription.SettledAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Whether the subscriber <paramref name="name"/> has handled every change published to it so far.</summary>
    internal bool IsSettled(string name) =>
        _subscriptions.Where(each => string.Equals(each.Name, name, StringComparison.Ordinal)).All(each => each.IsSettled);

    private void Remove(Subscription subscription)
    {
        lock (_gate)
        {
            _subscriptions = _subscriptions.Remove(subscription);
        }
    }

    private void NoteDropped(string name, long inRun)
    {
        _dropped.Add(1);
        Interlocked.Increment(ref _droppedTotal);
        if (inRun % LogEveryDrops == 1)
        {
            ControlLog.EventSubscriberFull(_logger, name, inRun, QueueLength);
        }
    }

    private sealed class Subscription : IDisposable
    {
        private readonly EventBus _bus;
        private readonly string _name;
        private readonly Func<EventChange, CancellationToken, ValueTask> _handler;
        private readonly Channel<EventChange> _queue;
        private readonly CancellationTokenSource _stop = new();
        private long _inRun;
        private int _disposed;

        // Changes offered and changes handled or dropped, and a task completed at each handling: what SettledAsync waits on.
        private long _offered;
        private long _handled;
        private TaskCompletionSource _progress = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Subscription(EventBus bus, string name, Func<EventChange, CancellationToken, ValueTask> handler)
        {
            _bus = bus;
            _name = name;
            _handler = handler;
            _queue = Channel.CreateBounded<EventChange>(
                new BoundedChannelOptions(QueueLength)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false,
                },
                _ =>
                {
                    _bus.NoteDropped(_name, Interlocked.Increment(ref _inRun));
                    Handled();
                });
        }

        public string Name => _name;

        public bool IsSettled => Volatile.Read(ref _disposed) != 0 || Interlocked.Read(ref _handled) >= Interlocked.Read(ref _offered);

        public void Start() => _ = Task.Run(PumpAsync);

        public void Offer(EventChange change)
        {
            // Counted before it is written, so a wait begun after Publish returns waits for it.
            Interlocked.Increment(ref _offered);
            if (!_queue.Writer.TryWrite(change))
            {
                Handled();
            }
        }

        public async Task SettledAsync()
        {
            long target = Interlocked.Read(ref _offered);
            while (true)
            {
                // The task first, then the count: a handling between the two completes the task already taken.
                Task progress = Volatile.Read(ref _progress).Task;
                if (Volatile.Read(ref _disposed) != 0 || Interlocked.Read(ref _handled) >= target)
                {
                    return;
                }

                await progress.ConfigureAwait(false);
            }
        }

        private void Handled()
        {
            Interlocked.Increment(ref _handled);
            Interlocked.Exchange(ref _progress, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _bus.Remove(this);
            _queue.Writer.TryComplete();
            _stop.Cancel();
            Volatile.Read(ref _progress).TrySetResult();
        }

        private async Task PumpAsync()
        {
            try
            {
                while (await _queue.Reader.WaitToReadAsync(_stop.Token).ConfigureAwait(false))
                {
                    // The run of drops ends when the listener has caught up with the queue.
                    if (_queue.Reader.Count == 0)
                    {
                        Interlocked.Exchange(ref _inRun, 0);
                    }

                    while (_queue.Reader.TryRead(out EventChange? change))
                    {
                        try
                        {
                            await _handler(change, _stop.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                        {
                            return;
                        }
#pragma warning disable CA1031 // One listener's failure must not stop it listening, nor anyone else.
                        catch (Exception error)
#pragma warning restore CA1031
                        {
                            ControlLog.EventSubscriberFailed(_bus._logger, _name, error.GetType().Name);
                        }
                        finally
                        {
                            Handled();
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Disposed while it waited.
            }
        }
    }
}
