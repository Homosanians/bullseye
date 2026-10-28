using Bullseye.Control.Host.Notifications;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A mail sender that records what it was asked to send and answers as the test says. Register it as <see cref="IMailSender"/>.</summary>
internal sealed class FakeMailSender : IMailSender
{
    private readonly Lock _gate = new();
    private readonly List<MailMessage> _sent = [];

    public bool IsConfigured { get; set; } = true;

    /// <summary>How each send ends (the number of the send, from 1); null is "it went".</summary>
    public Func<int, MailFailure?> Result { get; set; } = _ => null;

    public IReadOnlyList<MailMessage> Sent
    {
        get
        {
            lock (_gate)
            {
                return [.. _sent];
            }
        }
    }

    public Task<MailFailure?> SendAsync(MailMessage message, CancellationToken cancellation)
    {
        int number;
        lock (_gate)
        {
            _sent.Add(message);
            number = _sent.Count;
        }

        return Task.FromResult(Result(number));
    }
}
