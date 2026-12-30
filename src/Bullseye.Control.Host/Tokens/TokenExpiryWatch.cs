using Bullseye.Control.Host.Events;

namespace Bullseye.Control.Host.Tokens;

public sealed class TokenExpiryWatch(AccessTokens tokens, OpenEvents events, Func<TimeZoneInfo> zone, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
    public void Pass() => _ = (tokens, events, zone, time, loggers);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}
