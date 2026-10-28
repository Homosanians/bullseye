using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Sharing;

/// <summary>
/// Once a day, the first time <see cref="FirstRunAfter"/> after the start, deletes the share links that expired or were revoked more
/// than <see cref="ShareLinkStore.KeptAfterEnd"/> ago, with their devices. Run by <see cref="Events.LogServices"/> with the other daily purges.
/// </summary>
public sealed class ShareLinkPurge(ShareLinkStore links, TimeProvider time, ILoggerFactory loggers) : IHostedService, IDisposable
{
    public static readonly TimeSpan FirstRunAfter = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.HostCategory);
    private ITimer? _timer;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _timer = time.CreateTimer(_ => PurgeNow(), null, FirstRunAfter, Every);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Dispose();
        return Task.CompletedTask;
    }

    public void Dispose() => _timer?.Dispose();

    /// <summary>The purge the timer runs; a test runs it without waiting.</summary>
    internal void PurgeNow()
    {
        try
        {
            int removed = links.Purge(time.GetUtcNow());
            ControlLog.SharesPurged(_logger, removed);
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.SharesPurgeFailed(_logger, error.GetType().Name);
        }
    }
}
