namespace Bullseye.Control.Host.Hosting;

/// <summary>A hosted service that runs others, and can say which of them took how long to stop.</summary>
internal interface IStopsInParts
{
    /// <summary>The parts stopped so far, in the order they were stopped.</summary>
    IReadOnlyList<(string Name, TimeSpan Took)> Stopped { get; }
}

/// <summary>Stops the parts of a hosted service one after another and notes how long each took, also one whose stop failed.</summary>
internal sealed class PartsInTurn(TimeProvider time) : IStopsInParts
{
    private readonly List<(string Name, TimeSpan Took)> _stopped = [];

    public IReadOnlyList<(string Name, TimeSpan Took)> Stopped => _stopped;

    /// <summary>Stops the parts in the order given. A stop that fails ends the row, as awaiting them one by one would.</summary>
    public async Task StopAsync(IReadOnlyList<IHostedService> parts, CancellationToken cancellationToken)
    {
        foreach (IHostedService part in parts)
        {
            long from = time.GetTimestamp();
            try
            {
                await part.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _stopped.Add((part.GetType().Name, time.GetElapsedTime(from)));
            }
        }
    }
}
