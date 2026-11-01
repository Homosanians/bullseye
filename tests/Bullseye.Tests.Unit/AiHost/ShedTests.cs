using System.Diagnostics.Metrics;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.AiHost;

public class ShedTests
{
    private static TriggerRequest Trigger(string camera, double untilSeconds) =>
        new() { CameraId = camera, UntilUnixMs = RuntimeRig.Start.AddSeconds(untilSeconds).ToUnixTimeMilliseconds(), Source = "camera", Kind = "motion" };

    /// <summary>
    /// The worker is held on the camera's first due frame; the camera then sends 2 s of units under a trigger, 9 more frames due
    /// at its 5 fps cap, each replacing the one before it in the slot.
    /// </summary>
    private static async Task<CameraRunner> HoldTheWorkerAndShed(RuntimeRig rig)
    {
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")));
        rig.Runtime.Trigger(Trigger("gate", 60));
        rig.PumpUnits("gate", 0, 0.1, waitForWorker: false);
        RuntimeRig.Until(() => rig.Factory.Built.Count == 1, "the worker to take the first frame");
        rig.PumpUnits("gate", 0.1, 2, waitForWorker: false);
        return rig.Runtime.Runner("gate")!;
    }

    [Fact]
    public async Task A_frame_replaced_in_the_slot_is_counted_as_shed_for_its_camera()
    {
        using var held = new ManualResetEventSlim(false);
        await using var rig = new RuntimeRig(factory: new FakeDetectorFactory { DetectGate = held });
        try
        {
            CameraRunner runner = await HoldTheWorkerAndShed(rig);

            // Nine frames went into the slot behind the held one: the last waits, eight were shed.
            Assert.Equal(8, runner.Slot.Shed);
            CameraAnalysisStatus gate = rig.Runtime.GetStatus().Cameras.Single(c => c.CameraId == "gate");
            Assert.Equal(8, gate.ShedFramesHour);
            Assert.True(gate.HasShedFramesTotal);
            Assert.Equal(8, gate.ShedFramesTotal);

            var observed = new Dictionary<string, long>();
            using var listener = new MeterListener
            {
                InstrumentPublished = (instrument, meterListener) =>
                {
                    if (instrument.Meter == rig.Meter && instrument.Name == "bullseye.ai.detect.shed")
                    {
                        meterListener.EnableMeasurementEvents(instrument);
                    }
                },
            };
            listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            {
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    if (tag.Key == "camera" && tag.Value is string camera)
                    {
                        observed[camera] = value;
                    }
                }
            });
            listener.Start();
            listener.RecordObservableInstruments();

            Assert.Equal(new Dictionary<string, long> { ["gate"] = 8 }, observed);
        }
        finally
        {
            held.Set();
        }
    }

    [Fact]
    public async Task Shed_changes_no_rate()
    {
        using var held = new ManualResetEventSlim(false);
        await using var rig = new RuntimeRig(factory: new FakeDetectorFactory { DetectGate = held });
        try
        {
            CameraRunner runner = await HoldTheWorkerAndShed(rig);

            // Shedding is shown, not acted on: every frame due at the cap still goes to the slot, and the cap stays as configured.
            Assert.True(runner.Slot.Shed > 0);
            Assert.Equal(10, runner.Slot.Copies);
            Assert.Equal(5, runner.Settings.RateFps);
            Assert.Equal(5, rig.Runtime.GetStatus().Cameras.Single(c => c.CameraId == "gate").RateInForce);
        }
        finally
        {
            held.Set();
        }
    }

    [Fact]
    public void The_hourly_figure_leaves_out_frames_shed_more_than_an_hour_ago()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        var hour = new HourlyCount(time);

        // Five shed at once, then none for an hour, then two more.
        Assert.Equal(5, hour.Over(5));
        for (int minute = 1; minute <= 60; minute++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(5, hour.Over(5));
        }

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(2, hour.Over(7));
    }
}
