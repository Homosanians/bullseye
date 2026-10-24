using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A channel that records what it was asked to send and answers as the test says. Register it as <see cref="INotificationChannel"/>.</summary>
internal sealed class FakeNotificationChannel(string name) : INotificationChannel
{
    private readonly Lock _gate = new();
    private readonly List<Call> _calls = [];

    public string Name { get; } = name;

    /// <summary>What <see cref="UnavailableReason"/> answers; null (the default) is "this user can get the channel".</summary>
    public string? Unavailable { get; set; }

    /// <summary>How each send ends; every send is <see cref="DeliveryOutcome.Sent"/> unless the test says.</summary>
    public Func<int, DeliveryOutcome> Outcome { get; set; } = _ => DeliveryOutcome.Sent;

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

    public string? UnavailableReason(UserRecord user) => Unavailable;

    public Task<DeliveryResult> DeliverAsync(UserRecord user, Notice notice, CancellationToken cancellation)
    {
        int number;
        lock (_gate)
        {
            _calls.Add(new Call(user.Id, notice));
            number = _calls.Count;
        }

        if (Throws is { } error)
        {
            throw error;
        }

        DeliveryOutcome outcome = Outcome(number);
        return Task.FromResult(new DeliveryResult(outcome, outcome == DeliveryOutcome.Sent ? null : "The service did not answer."));
    }

    internal sealed record Call(string UserId, Notice Notice);
}
