using System.Diagnostics.Metrics;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The API's own counters on the process's <c>Bullseye.Control</c> meter. Tags carry a fixed
/// reason only, never an address, a name or anything the client sent.
/// </summary>
public sealed class ApiMeasurements
{
    private readonly Counter<long> _refusals;

    public ApiMeasurements(Meter meter)
    {
        ArgumentNullException.ThrowIfNull(meter);
        _refusals = meter.CreateCounter<long>(
            "bullseye.control.api.refusals",
            "{request}",
            "API requests refused before their route did its work, by reason: unknown_host, cross_origin, session_required, forbidden, token, token_required, token_budget, event_reads, body_too_large, body_unreadable, body_not_json.");
    }

    public void Refused(string reason) => _refusals.Add(1, new KeyValuePair<string, object?>("reason", reason));
}
