using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Tells a journal that was put back from a copy.
/// </summary>
public sealed class EventJournalMark(ControlDatabase control, LogDatabase logs, EventStore events, TimeProvider time, ILoggerFactory loggers) : IHostedService, IDisposable
{
    /// <summary>How often the mark is raised while the box runs.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    public void Settle()
    {
        _ = (control, logs, events, time, loggers);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose()
    {
    }
}
