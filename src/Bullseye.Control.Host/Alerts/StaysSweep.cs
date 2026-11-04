using Bullseye.Control.Host.Analysis;

namespace Bullseye.Control.Host.Alerts;

/// <summary>
/// The clock of the stays rules (1d Task 15c, question 10): every <see cref="Every"/>, the ingest's open objects that have been
/// inside a stays rule's zones N seconds become that visit's match (<see cref="AnalysisResultsIngest.SweepStays"/>). The detector is kept
/// awake meanwhile by the ingest itself, through the AI host's wake. A pass that fails is logged by the ingest; the next one tries again.
/// </summary>
public sealed class StaysSweep(AnalysisResultsIngest ingest, TimeProvider time) : BackgroundService
{
    /// <summary>How often the sweep runs: a constant of the plan, not a setting. A match lands at most this late.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                ingest.SweepStays();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
