using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// 1g Task 17: off costs nothing on the worker. While no camera of the pushed configuration has smart search, neither of its models is
/// loaded, whatever is asked of it (an object's job, a scene's, a sentence), and plates work on beside it. Switched on for a camera, the
/// same job loads its image tower: the control.
/// </summary>
public sealed class SmartSearchOffTests : IDisposable
{
    private const string Module = "smart_search";
    private static readonly DateTimeOffset T0 = new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0.AddHours(1));
    private readonly FakeTier2Family _plates = new("plates");
    private readonly FakeSmartSearchFamily _images = new();
    private readonly FakeTextFamily _texts = new(Module, "fake-embed");
    private readonly Tier2ModelPool _pool;
    private readonly Tier2Executor _executor;
    private AnalysisConfiguration _configuration = new()
    {
        HwDecode = "software",
        Cameras = { new CameraAnalysis { CameraId = "gate", Modules = { "plates" } }, new CameraAnalysis { CameraId = "yard" } },
    };

    public SmartSearchOffTests()
    {
        _pool = new Tier2ModelPool([_plates, _images], new Tier2Limits(), _time, NullLogger.Instance, residentBytes: () => 0, textFamilies: [_texts]);
        _executor = new Tier2Executor(_pool, new Tier2ExecutorTests.FakeRecording(), _ => new FakeDecoder(), new Tier2ExecutorTests.FakeJpeg(), () => _configuration,
            new Tier2Limits(), _time, NullLogger.Instance);
    }

    public void Dispose() => _pool.Dispose();

    [Fact]
    public async Task With_the_module_off_no_1g_model_is_loaded()
    {
        Tier2Reply track = await _executor.RunAsync(Job(Module, "gate", scene: false), default);
        Tier2Reply scene = await _executor.RunAsync(Job(Module, "yard", scene: true), default);
        TextEmbedReply sentence = await _executor.EmbedTextAsync(new TextEmbedRequest { Text = "a person in a red jacket", Model = "fake-embed" }, default);
        Tier2Reply plates = await _executor.RunAsync(Job("plates", "gate", scene: false), default);
        _time.Advance(TimeSpan.FromHours(1));

        Assert.Equal((Tier2States.Refused, Tier2Reasons.ModuleOff), (track.State, track.Reason));
        Assert.Equal((Tier2States.Refused, Tier2Reasons.ModuleOff), (scene.State, scene.Reason));
        Assert.Equal(Tier2Reasons.ModuleOff, sentence.Refused);
        Assert.Equal((0, 0), (_images.Loads, _texts.Loads));
        Assert.Empty(_images.Parts);
        Assert.Equal(Tier2States.Done, plates.State);
        Assert.Equal(1, _plates.Loads);

        // The control: on for the yard, its scene job loads the image tower (and no text model, which only a sentence loads).
        _configuration.Cameras[1].Modules.Add(Module);
        Tier2Reply on = await _executor.RunAsync(Job(Module, "yard", scene: true), default);
        Assert.Equal(Tier2States.Done, on.State);
        Assert.Equal((1, 0), (_images.Loads, _texts.Loads));
    }

    private static Tier2Job Job(string module, string camera, bool scene)
    {
        var job = new Tier2Job
        {
            JobId = $"{module}-{camera}-{scene}",
            Module = module,
            CameraId = camera,
            ObjectId = scene ? string.Empty : "obj-1",
            Klass = "detection",
            FromUnixMs = T0.AddSeconds(1).ToUnixTimeMilliseconds(),
            ToUnixMs = T0.AddSeconds(3).ToUnixTimeMilliseconds(),
            SubWidth = 640,
            SubHeight = 360,
            PathStartUnixMs = T0.ToUnixTimeMilliseconds(),
            BoxPath = scene ? ByteString.Empty : ByteString.CopyFrom(PathCodec.WriteBoxes([(0, new Box(0.4f, 0.4f, 0.6f, 0.6f))])),
        };
        job.MomentsUnixMs.Add(T0.AddSeconds(1).ToUnixTimeMilliseconds());
        return job;
    }
}
