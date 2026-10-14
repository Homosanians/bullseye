using System.Diagnostics.Metrics;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Everything one meter's instruments measured, for a test to add up.</summary>
internal sealed class MeterReadings : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<(string Instrument, double Value, KeyValuePair<string, object?>[] Tags)> _measured = [];

    public MeterReadings(Meter meter)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, meter))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument.Name, value, tags.ToArray()));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument.Name, value, tags.ToArray()));
        _listener.Start();
    }

    /// <summary>Every tag of every measurement so far.</summary>
    public IReadOnlyList<KeyValuePair<string, object?>> Tags
    {
        get
        {
            lock (_measured)
            {
                return [.. _measured.SelectMany(entry => entry.Tags)];
            }
        }
    }

    /// <summary>The sum of an instrument's measurements, of all of them or of those with one tag value.</summary>
    public long Sum(string instrument, string? tag = null, string? value = null)
    {
        lock (_measured)
        {
            return (long)Matching(instrument, tag, value).Sum(entry => entry.Value);
        }
    }

    /// <summary>How many measurements an instrument made.</summary>
    public int Count(string instrument)
    {
        lock (_measured)
        {
            return Matching(instrument, null, null).Count();
        }
    }

    /// <summary>Has every observable instrument report now.</summary>
    public void Collect() => _listener.RecordObservableInstruments();

    /// <summary>The last value an instrument reported, or null when it reported none.</summary>
    public double? Last(string instrument)
    {
        lock (_measured)
        {
            return Matching(instrument, null, null).Select(entry => (double?)entry.Value).LastOrDefault();
        }
    }

    public void Dispose() => _listener.Dispose();

    private IEnumerable<(string Instrument, double Value, KeyValuePair<string, object?>[] Tags)> Matching(string instrument, string? tag, string? value) =>
        _measured
            .Where(entry => entry.Instrument == instrument)
            .Where(entry => tag is null || entry.Tags.Any(pair => pair.Key == tag && Equals(pair.Value, value)));

    private void Add(string instrument, double value, KeyValuePair<string, object?>[] tags)
    {
        lock (_measured)
        {
            _measured.Add((instrument, value, tags));
        }
    }
}
