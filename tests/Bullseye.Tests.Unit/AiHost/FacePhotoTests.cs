using System.Text.Json;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Media;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// 1h Q6 on the AI host: <c>ReadFacePhoto</c> runs the faces module's own detector and embedder on one uploaded picture (its BGR rows,
/// never a file). Every face the detector finds is counted, whatever its size, so a photo with a second, small face is not one face; with
/// exactly one, its crop, value and unit vector come back. Synthetic faces only: a face's id is its patch's red.
/// </summary>
public sealed class FacePhotoTests : IDisposable
{
    private const int Width = 320, Height = 240;
    private static readonly PixelRect Large = new(100, 40, 120, 120);
    private static readonly PixelRect Small = new(10, 10, 24, 24);

    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));
    private readonly List<Tier2ModelPool> _pools = [];

    private AnalysisConfiguration _configuration = new()
    {
        HwDecode = "software",
        Cameras = { new CameraAnalysis { CameraId = "gate", Modules = { FaceModule.Id } } },
    };

    public void Dispose()
    {
        foreach (Tier2ModelPool pool in _pools)
        {
            pool.Dispose();
        }
    }

    private Tier2Executor Executor(params FakeFace[] faces)
    {
        var pool = new Tier2ModelPool([new FakeFaceFamily { Faces = faces }], new Tier2Limits(), _time, NullLogger.Instance, residentBytes: () => 0);
        _pools.Add(pool);
        return new Tier2Executor(pool, null, null, new Tier2ExecutorTests.FakeJpeg(), () => _configuration, new Tier2Limits(), _time, NullLogger.Instance);
    }

    private static FacePhotoRequest Photo(int width = Width, int height = Height, int? rows = null)
    {
        byte[] bgr = new byte[rows ?? (width * height * 3)];
        if (rows is null)
        {
            FakeFaceFamily.Paint(bgr, width, Large, 10, 40);
            FakeFaceFamily.Paint(bgr, width, Small, 20, 40);
        }

        return new FacePhotoRequest { Module = FaceModule.Id, Width = width, Height = height, Bgr = ByteString.CopyFrom(bgr) };
    }

    [Fact]
    public async Task One_face_comes_back_with_its_crop_value_and_unit_vector()
    {
        FacePhotoReply reply = await Executor(new FakeFace(Large, 0.9)).ReadFacePhotoAsync(Photo(), default);

        Assert.Equal(string.Empty, reply.Refused);
        Assert.Equal(1, reply.Faces);
        Assert.False(reply.CropJpeg.IsEmpty);
        Assert.Equal(FakeFaceFamily.EmbedModel, reply.Model);
        Assert.Equal(1.0, Math.Sqrt(reply.Vector.Sum(value => (double)value * value)), 4);
        Assert.Equal(1.0, reply.Vector.Zip(FakeFaceFamily.VectorOf(10)).Sum(pair => (double)pair.First * pair.Second), 4);
        JsonElement value = JsonDocument.Parse(reply.ValueJson).RootElement;
        Assert.Equal(Large.Height, value.GetProperty("size_px").GetInt32());
        Assert.True(value.GetProperty("quality").GetDouble() > 0);
    }

    [Fact]
    public async Task A_second_face_counts_whatever_its_size_and_no_face_is_embedded()
    {
        FacePhotoReply two = await Executor(new FakeFace(Large, 0.9), new FakeFace(Small, 0.6)).ReadFacePhotoAsync(Photo(), default);
        FacePhotoReply none = await Executor().ReadFacePhotoAsync(Photo(), default);

        Assert.Equal(string.Empty, two.Refused);
        Assert.Equal(2, two.Faces);
        Assert.Empty(two.Vector);
        Assert.True(two.CropJpeg.IsEmpty);
        Assert.Equal(0, none.Faces);
        Assert.Empty(none.Vector);
    }

    [Fact]
    public async Task A_face_too_small_for_the_detector_s_canvas_is_counted_on_the_photo_s_larger_one()
    {
        // PR 512 review: a 40 px face in a 1280 px photo is about 10 px on the 320 px canvas and is missed there; the photo is counted
        // again at FaceModule.PhotoCountInput.
        var pool = new Tier2ModelPool([new FakeFaceFamily { Faces = [new FakeFace(Large, 0.9)], OnLargerCanvas = [new FakeFace(Small, 0.6)] }], new Tier2Limits(),
            _time, NullLogger.Instance, residentBytes: () => 0);
        _pools.Add(pool);
        var executor = new Tier2Executor(pool, null, null, new Tier2ExecutorTests.FakeJpeg(), () => _configuration, new Tier2Limits(), _time, NullLogger.Instance);

        FacePhotoReply reply = await executor.ReadFacePhotoAsync(Photo(), default);

        Assert.True(FaceModule.PhotoCountInput > FaceModule.DetectorInput);
        Assert.Equal(0, FaceModule.PhotoCountInput % FaceCanvas.Multiple);
        Assert.Equal(2, reply.Faces);
        Assert.Empty(reply.Vector);
    }

    [Fact]
    public void A_detector_of_one_fixed_size_says_at_load_that_the_photo_recount_is_off()
    {
        using var logs = new ControlHost.CapturedLogs();
        ILogger logger = logs.CreateLogger("Bullseye.Ai.Faces");

        Bullseye.Ai.Inference.Faces.FaceModelFiles.NoteFixedSize(new SizedDetector(anySize: true), logger);
        Assert.Empty(logs.Lines);
        Bullseye.Ai.Inference.Faces.FaceModelFiles.NoteFixedSize(new SizedDetector(anySize: false), logger);

        ControlHost.CapturedLogs.Line line = Assert.Single(logs.Lines);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.Contains("fixed-size", line.Message, StringComparison.Ordinal);
    }

    private sealed class SizedDetector(bool anySize) : IFaceDetector
    {
        public string Model => "fixed-scrfd";

        public string ModelVersion => "1";

        public string Device => "fake";

        public bool TakesAnySize => anySize;

        public IReadOnlyList<FaceBox> Detect(Bullseye.Ai.Domain.Decode.DecodedFrame frame, PixelRect region, CancellationToken cancellation) => [];

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task A_picture_over_the_test_size_or_with_rows_not_its_size_is_refused_before_the_models_load()
    {
        Tier2Executor executor = Executor(new FakeFace(Large, 0.9));

        FacePhotoReply wide = await executor.ReadFacePhotoAsync(Photo(width: ModelLimits.MaxTestSide + 1, height: 10, rows: (ModelLimits.MaxTestSide + 1) * 10 * 3), default);
        FacePhotoReply cut = await executor.ReadFacePhotoAsync(Photo(rows: (Width * Height * 3) - 1), default);
        FacePhotoRequest noModule = Photo();
        noModule.Module = string.Empty;
        FacePhotoReply nameless = await executor.ReadFacePhotoAsync(noModule, default);

        Assert.Equal(Tier2Reasons.Invalid, wide.Refused);
        Assert.Equal(Tier2Reasons.Invalid, cut.Refused);
        Assert.Equal(Tier2Reasons.Invalid, nameless.Refused);
        Assert.Equal(0, executor.Pool.Status().Single().JobsDoneTotal);
    }

    [Fact]
    public async Task A_photo_is_refused_while_faces_is_on_for_no_camera()
    {
        _configuration = new AnalysisConfiguration { HwDecode = "software", Cameras = { new CameraAnalysis { CameraId = "gate" } } };

        FacePhotoReply reply = await Executor(new FakeFace(Large, 0.9)).ReadFacePhotoAsync(Photo(), default);

        Assert.Equal(Tier2Reasons.ModuleOff, reply.Refused);
        Assert.Empty(reply.Vector);
    }
}
