using System.Diagnostics.Metrics;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;

namespace Bullseye.Tests.Unit.AiHost;

public sealed class AiMetricsTests
{
    [Fact]
    public void The_meter_is_bullseye_ai_and_has_the_four_instruments_of_this_task()
    {
        using var queue = new ResultQueue(capacity: 2, maxBytes: long.MaxValue);
        using var metrics = new AiMetrics(queue, TimeProvider.System);
        var names = new List<string>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter == metrics.Meter)
                {
                    names.Add(instrument.Name);
                }
            },
        };
        listener.Start();

        Assert.Equal("Bullseye.Ai", metrics.Meter.Name);
        Assert.Equal(
            ["bullseye.ai.process.cpu", "bullseye.ai.process.memory", "bullseye.ai.results.dropped", "bullseye.ai.results.queued"],
            names.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_queue_gauges_follow_the_queue()
    {
        using var queue = new ResultQueue(capacity: 2, maxBytes: long.MaxValue);
        using var metrics = new AiMetrics(queue, TimeProvider.System);
        long queued = -1;
        long dropped = -1;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter == metrics.Meter)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
        {
            if (instrument.Name == "bullseye.ai.results.queued")
            {
                queued = value;
            }
            else if (instrument.Name == "bullseye.ai.results.dropped")
            {
                dropped = value;
            }
        });
        listener.Start();
        for (int at = 0; at < 5; at++)
        {
            queue.Offer(new AnalysisResult { Motion = new MotionChange { CameraId = "gate", AtUnixMs = at } });
        }

        listener.RecordObservableInstruments();

        Assert.Equal(2, queued);
        Assert.Equal(3, dropped);
    }
}
