using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Integration;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>
/// The clock and the bus as the event streams see them, so that a test knows when each of them has nothing to do but wait for its heartbeat.
/// A stream works out how long it may still be silent and then starts the timer for that: a clock that is moved between the two leaves it with
/// a timer that is due too late, and no heartbeat ever comes. A clock that is moved while a message is still on its way lets the program go as
/// too slow. Everything else is passed on as it is.
/// </summary>
internal sealed class StreamWaits(TimeProvider time, EventBus bus) : TimeProvider, IEventBus
{
    /// <summary>The name a stream listens to the bus by.</summary>
    private const string Listener = "integration stream";

    private readonly Lock _gate = new();
    private readonly List<Line> _open = [];

    // Which stream it is that starts a timer: set as it begins to listen, and it goes with all the stream does after that.
    private readonly AsyncLocal<Line?> _line = new();

    public override long TimestampFrequency => time.TimestampFrequency;

    public override DateTimeOffset GetUtcNow() => time.GetUtcNow();

    public override long GetTimestamp() => time.GetTimestamp();

    public void Publish(EventChange change) => bus.Publish(change);

    public IDisposable Subscribe(string name, Func<EventChange, CancellationToken, ValueTask> handler)
    {
        Assert.Equal(Listener, name);
        var line = new Line();
        _line.Value = line;
        lock (_gate)
        {
            _open.Add(line);
        }

        IDisposable listening = bus.Subscribe(name, (change, cancellation) =>
        {
            // Whatever wait there is ends by this, though perhaps a moment later: it counts no more. In one step, so that no wait begins between.
            lock (_gate)
            {
                line.Wait = null;
                return handler(change, cancellation);
            }
        });
        return new Ending(() =>
        {
            listening.Dispose();
            lock (_gate)
            {
                _open.Remove(line);
            }
        });
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ITimer timer = time.CreateTimer(callback, state, dueTime, period);
        if (_line.Value is not { } line)
        {
            return timer;
        }

        var kept = new Kept(timer, this, line);
        lock (_gate)
        {
            // A stream times two things: how long a message may be on its way, and its wait.
            line.Wait = dueTime == IntegrationStream.SendWithin ? null : kept;
        }

        return kept;
    }

    /// <summary>
    /// Waits until every stream that is open has been told of all that was published, has read it, and stands in its wait for the next
    /// heartbeat. Only then may the test move the clock.
    /// </summary>
    public async Task AllStandAsync()
    {
        await bus.SettledAsync(Listener).WaitAsync(TimeSpan.FromSeconds(30));
        for (long begun = Environment.TickCount64; !AllStand(); await Task.Yield())
        {
            Assert.True(Environment.TickCount64 - begun < 30_000, "A stream does not come to wait for its heartbeat.");
        }
    }

    private bool AllStand()
    {
        lock (_gate)
        {
            return _open.TrueForAll(line => line.Wait is not null);
        }
    }

    /// <summary>One open stream, and the timer of the wait it stands in; null while it does anything else.</summary>
    private sealed class Line
    {
        public Kept? Wait { get; set; }
    }

    private sealed class Ending(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    /// <summary>A timer whose end is noted.</summary>
    private sealed class Kept(ITimer timer, StreamWaits waits, Line line) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(dueTime, period);

        public void Dispose()
        {
            lock (waits._gate)
            {
                if (line.Wait == this)
                {
                    line.Wait = null;
                }
            }

            timer.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
