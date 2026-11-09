using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Tracking;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// The camera runner's whole output over 40 s of one camera, compared with what it gave before its decode gating and its
/// commands moved into <c>CameraPipelineDriver</c>: the results it queued, in order, the units it decoded and its status. The
/// fixture was captured on the code before the move. Set <c>BULLSEYE_CAPTURE_RUNNER_BASELINE=1</c> to capture it again, which
/// only a deliberate change of live behaviour should need.
/// </summary>
public class RunnerBaselineTests
{
    private const string FixtureName = "runner-baseline.json";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    [Fact]
    public async Task CameraRunner_output_is_unchanged_by_the_extraction()
    {
        string actual = await RunAsync();

        if (Environment.GetEnvironmentVariable("BULLSEYE_CAPTURE_RUNNER_BASELINE") == "1")
        {
            await File.WriteAllTextAsync(SourceFixture(), actual);
            Assert.Fail("baseline recaptured: " + SourceFixture());
        }

        string path = Path.Combine(AppContext.BaseDirectory, "AiHost", "Fixtures", FixtureName);
        Assert.True(File.Exists(path), "the baseline fixture is missing: " + path);
        string expected = (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
        Assert.Equal(expected, actual);
    }

    /// <summary>Analysis replay: the same runner with a trace observer on every camera sends exactly what it sends without one.</summary>
    [Fact]
    public async Task CameraRunner_output_is_unchanged_by_a_trace_observer()
    {
        var trace = new CountingTrace();
        string actual = await RunAsync(trace);

        string path = Path.Combine(AppContext.BaseDirectory, "AiHost", "Fixtures", FixtureName);
        string expected = (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
        Assert.Equal(expected, actual);
        Assert.True(trace.Calls > 0);
    }

    // A camera whose own motion is its gate, with PTZ: idle, woken by a camera event in the middle of a group of pictures, a
    // PTZ move, someone who stays in view after a second event ends, then its settings changed to server motion.
    private static async Task<string> RunAsync(IPipelineTrace? trace = null)
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var rig = new RuntimeRig(time);
        rig.Runtime.PipelineTrace = trace;
        CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 2, motionSource: "camera");
        camera.Ptz = true;
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", camera));
        rig.Scenes["gate"] = Scene;

        // Idle: read, never decoded.
        rig.PumpSettled("gate", 0, 3.4, time);

        // A camera event 0.35 s past the keyframe at 3 s: the decoder seeks back to it.
        time.Advance(TimeSpan.FromSeconds(0.05));
        rig.Runtime.Trigger(Trigger(8));
        rig.PumpSettled("gate", 3.4, 13, time);

        // A PTZ move away from home with someone in view, then its end.
        rig.Runtime.SetPtzState(new PtzStateRequest { CameraId = "gate", AtHome = false, Moving = true });
        rig.PumpSettled("gate", 13, 15, time);
        rig.Runtime.SetPtzState(new PtzStateRequest { CameraId = "gate", AtHome = false, Moving = false });
        rig.PumpSettled("gate", 15, 20.1, time);

        // A second event; the one standing in view outlives it, on the 1 fps floor, for the tracker's remove-after time.
        rig.Runtime.SetPtzState(new PtzStateRequest { CameraId = "gate", AtHome = true, Moving = false });
        time.Advance(TimeSpan.FromSeconds(0.02));
        rig.Runtime.Trigger(Trigger(22));
        rig.PumpSettled("gate", 20.1, 28, time);

        // New settings: server motion at 5 a second.
        CameraAnalysis server = RuntimeRig.Camera("gate", rateFps: 5, motionSource: "server");
        server.Ptz = true;
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-a", server));
        rig.PumpSettled("gate", 28, 40, time);
        rig.SettleResults();

        CameraRunner runner = rig.Runtime.Runner("gate")!;
        CameraAnalysisStatus status = runner.Status();
        List<AnalysisResult> received;
        lock (rig.Received)
        {
            received = [.. rig.Received];
        }

        var capture = new Dictionary<string, object>
        {
            ["results"] = received.Select(r => r.ToString()).ToList(),
            ["decoded"] = rig.Feeds.DecodedUnits("gate").Select(u => u.Sequence).ToList(),
            ["unitsRead"] = runner.UnitsRead,
            ["status"] = new Dictionary<string, object>
            {
                ["decodedFps"] = Math.Round(status.DecodedFps, 6).ToString(CultureInfo.InvariantCulture),
                ["rateInForce"] = status.RateInForce,
                ["shedFramesHour"] = status.ShedFramesHour,
                ["shedFramesTotal"] = status.ShedFramesTotal,
                ["feed"] = status.Feed,
                ["motion"] = status.Motion,
                ["ptzAway"] = status.PtzAway,
                ["tooSmall"] = runner.TooSmall,
            },
        };
        return JsonSerializer.Serialize(capture, Indented).ReplaceLineEndings("\n") + "\n";
    }

    private static Box[] Scene(double s) => s switch
    {
        >= 3 and < 7 => [PipelineRig.Walker(0.05 + ((s - 3) * 0.1))],
        >= 13 and < 15 => [PipelineRig.Walker(0.3 + ((s - 13) * 0.05))],
        >= 20 and < 28 => [PipelineRig.Walker(0.6)],
        >= 30 and < 34 => [PipelineRig.Walker(0.1 + ((s - 30) * 0.1))],
        _ => [],
    };

    private static TriggerRequest Trigger(double untilSeconds) =>
        new() { CameraId = "gate", UntilUnixMs = RuntimeRig.Start.AddSeconds(untilSeconds).ToUnixTimeMilliseconds(), Source = "camera", Kind = "motion" };

    private static string SourceFixture([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "Fixtures", FixtureName);

    /// <summary>Counts the verdicts it hears, from the runner's thread.</summary>
    private sealed class CountingTrace : IPipelineTrace
    {
        private long _calls;

        public long Calls => Interlocked.Read(ref _calls);

        public void Decode(DateTimeOffset at, bool decoded) => Interlocked.Increment(ref _calls);

        public void Motion(DateTimeOffset at, in MotionSample sample) => Interlocked.Increment(ref _calls);

        public void Gate(DateTimeOffset at, GateCause cause, bool due) => Interlocked.Increment(ref _calls);

        public void Detected(DateTimeOffset at, ReadOnlySpan<Detection> raw) => Interlocked.Increment(ref _calls);

        public void Dropped(DateTimeOffset at, in Detection detection, DropReason reason) => Interlocked.Increment(ref _calls);

        public void Associated(DateTimeOffset at, in Detection detection, Association outcome, long track, bool weak) => Interlocked.Increment(ref _calls);

        public void Track(DateTimeOffset at, long track, TrackEvent change, TrackHold hold, bool weak) => Interlocked.Increment(ref _calls);

        public void Zone(DateTimeOffset at, long track, string zoneId, bool entered) => Interlocked.Increment(ref _calls);
    }
}
