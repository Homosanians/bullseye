using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// A hosted service built on <c>logs.sqlite</c>, made and started only while the logs database is in use. When it was refused at the
/// start (<see cref="LogDatabase.Problem"/>), the service is never made: nothing reads, writes or deletes by the logs' rows (a sweep
/// that would take every crop for one no row names, say), nothing fails at its start, and the host stays up with health saying why.
/// In use, the service is made when the host makes its hosted services, as it would be without this, and started in its place.
/// </summary>
/// <typeparam name="TService">The service it starts, named in the type so that a test can find its registration.</typeparam>
internal sealed class NeedsLogs<TService>(LogDatabase logs, Func<TService> make) : IHostedService
    where TService : class, IHostedService
{
    private readonly TService? _service = logs.Problem is null ? make() : null;

    public Task StartAsync(CancellationToken cancellationToken) => _service?.StartAsync(cancellationToken) ?? Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => _service?.StopAsync(cancellationToken) ?? Task.CompletedTask;
}
