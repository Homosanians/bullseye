namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// Three failed mails in a row raise the <c>mail-failing</c> alert; the next mail that goes, or a change of the mail
/// server, ends it. Only the kind of the last failure is kept.
/// </summary>
public sealed class MailFailureAlerts
{
    /// <summary>How many failures in a row raise the alert.</summary>
    public const int Threshold = 3;

    private readonly Lock _gate = new();
    private int _failures;
    private MailFailure _last;
    private DateTimeOffset? _since;
    private bool _sent;

    /// <summary>True once a mail went, or the mail server was changed, since the box started: what the alert says is measured again.</summary>
    public bool SentSinceStart
    {
        get
        {
            lock (_gate)
            {
                return _sent;
            }
        }
    }

    /// <summary>Counts a failure. True when this one raised the alert.</summary>
    public bool Failed(MailFailure failure, DateTimeOffset now)
    {
        lock (_gate)
        {
            _failures++;
            _last = failure;
            if (_failures >= Threshold && _since is null)
            {
                _since = now;
                return true;
            }

            return false;
        }
    }

    /// <summary>A mail went (or the mail server was changed). True when that ended the alert.</summary>
    public bool Succeeded()
    {
        lock (_gate)
        {
            bool raised = _since is not null;
            _sent = true;
            _failures = 0;
            _since = null;
            return raised;
        }
    }

    /// <summary>The alert as it is now: when it was raised and the last failure; null when it is not raised.</summary>
    public (DateTimeOffset Since, MailFailure Last)? Current()
    {
        lock (_gate)
        {
            return _since is { } since ? (since, _last) : null;
        }
    }
}
