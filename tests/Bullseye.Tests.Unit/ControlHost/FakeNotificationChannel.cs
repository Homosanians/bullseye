using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A channel that records what it was asked to send and answers as the test says. Register it as <see cref="INotificationChannel"/>.</summary>
internal sealed class FakeNotificationChannel(string name) : INotificationChannel
{
    private static long s_sequence;

    private readonly Lock _gate = new();
    private readonly List<Call> _calls = [];
    private readonly List<(int Count, TaskCompletionSource Waiter)> _waiters = [];

    /// <summary>When set, a send waits until it is cancelled (then it is cancelled, as a real one would be).</summary>
    public bool Hang { get; set; }

    public string Name { get; } = name;

    /// <summary>What <see cref="UnavailableReason"/> answers; null (the default) is "this user can get the channel".</summary>
    public string? Unavailable { get; set; }

    /// <summary>How each send ends; every send is <see cref="DeliveryOutcome.Sent"/> unless the test says.</summary>
    public Func<int, DeliveryOutcome> Outcome { get; set; } = _ => DeliveryOutcome.Sent;

    /// <summary>The wait a retry asks for, as a push service's Retry-After does.</summary>
    public TimeSpan? RetryAfter { get; set; }

    /// <summary>When set, a send throws this.</summary>
    public Exception? Throws { get; set; }

    public IReadOnlyList<Call> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>Completes once the channel has been asked to send <paramref name="count"/> times (or more); fails after 30 s.</summary>
    public Task WaitForCallsAsync(int count)
    {
        lock (_gate)
        {
            if (_calls.Count >= count)
            {
                return Task.CompletedTask;
            }

            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((count, waiter));
            return waiter.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    public string? UnavailableReason(UserRecord user) => Unavailable;

    public Task<DeliveryResult> DeliverAsync(UserRecord user, Notice notice, CancellationToken cancellation)
    {
        int number;
        lock (_gate)
        {
            _calls.Add(new Call(user.Id, notice, Interlocked.Increment(ref s_sequence)));
            number = _calls.Count;
            foreach ((int count, TaskCompletionSource waiter) in _waiters.Where(w => w.Count <= number).ToList())
            {
                waiter.TrySetResult();
                _waiters.Remove((count, waiter));
            }
        }

        if (Hang)
        {
            return HangAsync(cancellation);
        }

        if (Throws is { } error)
        {
            throw error;
        }

        DeliveryOutcome outcome = Outcome(number);
        return Task.FromResult(new DeliveryResult(outcome, outcome == DeliveryOutcome.Sent ? null : "The service did not answer.") { RetryAfter = RetryAfter });
    }

    private static async Task<DeliveryResult> HangAsync(CancellationToken cancellation)
    {
        await Task.Delay(Timeout.Infinite, cancellation);
        return new DeliveryResult(DeliveryOutcome.Sent, null);
    }

    /// <param name="Sequence">The order of every send of every fake channel: notices across channels compare in one ordered list (the switchover's gate).</param>
    internal sealed record Call(string UserId, Notice Notice, long Sequence = 0);
}
