using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Hosting;

/// <summary>A hosted service that stands for another one.</summary>
internal interface IHoldsAService
{
    /// <summary>The service it stands for; null when that one was never made.</summary>
    IHostedService? Held { get; }
}

/// <summary>
/// A hosted service built on <c>logs.sqlite</c>, made and started only while the logs database is in use. When it was refused at the
/// start (<see cref="LogDatabase.Problem"/>), the service is never made: nothing reads, writes or deletes by the logs' rows (a sweep
/// that would take every crop for one no row names, say), nothing fails at its start, and the host stays up with health saying why.
/// In use, the service is made when the host makes its hosted services, as it would be without this, and started in its place.
/// <para>
/// The container sees only this, so this disposes the service with it: a host disposed without a stop ends its background services
/// only by disposing them, and one left waiting on the wall clock would keep the whole host alive until its timer fired. A service
/// the container made itself is disposed twice, which <see cref="IDisposable"/> allows.
/// </para>
/// </summary>
/// <typeparam name="TService">The service it starts, named in the type so that a test can find its registration.</typeparam>
internal sealed class NeedsLogs<TService>(LogDatabase logs, Func<TService> make) : IHoldsAService, IHostedService, IAsyncDisposable, IDisposable
    where TService : class, IHostedService
{
    private readonly TService? _service = logs.Problem is null ? make() : null;

    IHostedService? IHoldsAService.Held => _service;

    public Task StartAsync(CancellationToken cancellationToken) => _service?.StartAsync(cancellationToken) ?? Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => _service?.StopAsync(cancellationToken) ?? Task.CompletedTask;

    public void Dispose() => (_service as IDisposable)?.Dispose();

    public ValueTask DisposeAsync()
    {
        if (_service is IAsyncDisposable asynchronous)
        {
            return asynchronous.DisposeAsync();
        }

        Dispose();
        return ValueTask.CompletedTask;
    }
}
