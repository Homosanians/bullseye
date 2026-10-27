using System.Diagnostics.Metrics;

namespace Bullseye.Control.Host.Stills;

/// <summary>What the stills did, on the process's one meter: no tag names a camera, a filter or a user.</summary>
public sealed class StillMeasurements
{
    private readonly Counter<long> _served;
    private readonly Counter<long> _cacheHits;
    private readonly Counter<long> _encoded;
    private readonly Histogram<double> _encodeDuration;
    private readonly Counter<long> _refused;
    private readonly Counter<long> _failed;

    public StillMeasurements(Meter meter, Func<long> cacheBytes)
    {
        ArgumentNullException.ThrowIfNull(meter);
        ArgumentNullException.ThrowIfNull(cacheBytes);
        _served = meter.CreateCounter<long>("bullseye.search.stills.served", "{still}", "Stills answered with a picture.");
        _cacheHits = meter.CreateCounter<long>("bullseye.search.stills.cache_hits", "{still}", "Stills served from the cache, with no ffmpeg run.");
        _encoded = meter.CreateCounter<long>("bullseye.search.stills.encoded", "{still}", "Pictures made by an ffmpeg run.");
        _encodeDuration = meter.CreateHistogram<double>("bullseye.search.stills.encode_duration", "ms", "How long an ffmpeg run took, from start to its picture.");
        _refused = meter.CreateCounter<long>("bullseye.search.stills.refused", "{request}", "Still requests turned away, by reason: too_many (one session's limit), busy (the encoder or the media core is full), not_yet (the segment is being written), too_large, not_found.");
        _failed = meter.CreateCounter<long>("bullseye.search.stills.failed", "{request}", "Still requests that failed, by reason: media_core, encoder.");
        meter.CreateObservableGauge("bullseye.search.stills.cache_bytes", cacheBytes, "By", "Bytes the stills cache holds.");
    }

    public void Served() => _served.Add(1);

    public void CacheHit() => _cacheHits.Add(1);

    public void Encoded(TimeSpan took)
    {
        _encoded.Add(1);
        _encodeDuration.Record(took.TotalMilliseconds);
    }

    public void Refused(string reason) => _refused.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void Failed(string reason) => _failed.Add(1, new KeyValuePair<string, object?>("reason", reason));
}
