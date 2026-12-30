using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Notifications;

public sealed class TokenExpirySystemFilter(ControlDatabase database, TimeProvider time, ILogger logger, IAuditLog? audit = null) : IHostedService
{
    public const string DoneKey = "token_expiry_system_filter";

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public bool Run()
    {
        _ = (database, time, logger, audit);
        return false;
    }
}
