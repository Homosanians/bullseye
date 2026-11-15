using System.Diagnostics.Metrics;
using System.Net;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Stills;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The still service and the sweep, over a fake media core and a fake encoder: no ffmpeg and no socket.</summary>
public sealed class StillServiceTests : IDisposable
{
    private const long Moment = 1_791_878_403_500;
    private const long Keyframe = 1_791_878_402_000;

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 25, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeMediaCore _media = new();
    private readonly FakeStillEncoder _encoder = new();
    private readonly Meter _meter = new("StillServiceTests");
    private readonly StillCache _cache;
    private readonly StillService _service;

    public StillServiceTests()
    {
        _cache = new StillCache(_directory.Path, _time, NullLogger.Instance);
        var tickets = new MediaTickets(Path.Combine(_directory.Path, "media-ticket.key"), _time, NullLogger.Instance);
        _service = new StillService(_media, tickets, _encoder, _cache, new StillMeasurements(_meter, () => _cache.Bytes), _time, NullLogger.Instance);
        _media.Still = StillAnswers.KeyframeAt(Keyframe);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _directory.Dispose();
    }

    private Task<StillResult> AskAsync(string camera = "gate", string stream = "sub", long at = Moment) =>
        _service.GetAsync("amy", camera, stream, at, StillWidths.Default, CancellationToken.None);

    private string CachedFile(long keyframe = Keyframe) => Path.Combine(_directory.Path, "stills", "gate", "sub", $"{keyframe}.jpg");

    [Fact]
    public async Task A_still_is_the_place_then_the_slice_then_a_picture_that_is_cached()
    {
        StillResult result = await AskAsync();

        StillResult.Picture picture = Assert.IsType<StillResult.Picture>(result);
        Assert.Equal(FakeStillEncoder.Picture, picture.Jpeg);
        Assert.Equal(Keyframe, picture.KeyframeMs);
        Assert.Equal([(Moment, true), (Moment, false)], _media.StillRequests);
        Assert.Equal(StillAnswers.Slice, Assert.Single(_encoder.Slices));
        Assert.Equal(FakeStillEncoder.Picture, await File.ReadAllBytesAsync(CachedFile()));
    }

    [Fact]
    public async Task A_picture_kept_from_before_a_mask_goes_when_the_service_starts_even_if_the_mask_was_saved_before_it()
    {
        // A picture on disk from before the mask, and the cache that indexed it at the start.
        Directory.CreateDirectory(Path.GetDirectoryName(CachedFile())!);
        await File.WriteAllBytesAsync(CachedFile(), FakeStillEncoder.Picture);
        var cache = new StillCache(_directory.Path, _time, NullLogger.Instance);
        Assert.NotNull(cache.TryGet("gate", "sub", Keyframe));

        // The mask is saved before any still is asked for, so before the service exists to hear of it.
        using var database = Bullseye.Control.Host.Store.ControlDatabase.Open(Path.Combine(_directory.Path, Bullseye.Control.Host.Store.ControlDatabase.FileName));
        new Bullseye.Control.Host.Store.CameraStore(database, new Bullseye.Security.SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], Bullseye.Security.SecretPurposes.CameraCredential), _time)
            .Add(new Bullseye.Control.Host.Store.CameraRecord("gate", "Gate", "CameraSim", "H264", "192.0.2.10", null, null, null, _time.GetUtcNow()),
                new Bullseye.Control.Host.Store.CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10:554/main"), null));
        var zones = new Bullseye.Control.Host.Store.ZoneStore(database, _time, NullLogger.Instance);
        var masks = new PrivacyMasks(zones);
        Assert.True(zones.Replace("gate", [new Bullseye.Control.Domain.Analysis.Zone("p1", "Window", Bullseye.Control.Domain.Analysis.ZoneKind.PrivacyMask,
            [new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.5)], [], null, null, "series-2")]));
        var tickets = new MediaTickets(Path.Combine(_directory.Path, "media-ticket.key"), _time, NullLogger.Instance);
        var service = new StillService(_media, tickets, _encoder, cache, new StillMeasurements(_meter, () => cache.Bytes), _time, NullLogger.Instance, masks);

        StillResult result = await service.GetAsync("amy", "gate", "sub", Moment, StillWidths.Default, CancellationToken.None);

        Assert.IsType<StillResult.Picture>(result);
        Assert.StartsWith("data:image/png;base64,", Assert.Single(_encoder.Masks), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_picture_made_while_the_cameras_pictures_were_thrown_away_is_not_kept()
    {
        // The encoder runs; meanwhile a mask is saved and the camera's pictures go. What it made then is not kept.
        _encoder.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<StillResult> asked = AskAsync();
        while (_encoder.Active == 0)
        {
            await Task.Delay(5);
        }

        _cache.DeleteCamera("gate");
        _encoder.Hold.SetResult();
        await asked;

        Assert.False(File.Exists(CachedFile()));
        Assert.Null(_cache.TryGet("gate", "sub", Keyframe));
        Assert.False(_cache.Put("gate", "sub", Keyframe, FakeStillEncoder.Picture, StillWidths.Default, _cache.Generation("gate") - 1));
        Assert.True(_cache.Put("gate", "sub", Keyframe, FakeStillEncoder.Picture, StillWidths.Default, _cache.Generation("gate")));
    }

    [Fact]
    public async Task Two_asks_for_one_keyframe_at_once_share_one_run_of_the_encoder()
    {
        _encoder.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<StillResult> first = AskAsync(at: Moment);
        Task<StillResult> second = AskAsync(at: Moment + 300);
        while (_encoder.Active == 0)
        {
            await Task.Delay(5);
        }

        // Give the second ask the time to arrive at the run that is going on.
        await Task.Delay(100);
        _encoder.Hold.SetResult();

        Assert.Equal(Keyframe, Assert.IsType<StillResult.Picture>(await first).KeyframeMs);
        Assert.Equal(Keyframe, Assert.IsType<StillResult.Picture>(await second).KeyframeMs);
        Assert.Equal(1, _encoder.Calls);
    }

    [Fact]
    public async Task One_asker_giving_up_does_not_stop_the_run_the_others_wait_for()
    {
        _encoder.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gone = new CancellationTokenSource();
        Task<StillResult> leaving = _service.GetAsync("amy", "gate", "sub", Moment, StillWidths.Default, gone.Token);
        Task<StillResult> staying = AskAsync(at: Moment + 300);
        while (_encoder.Active == 0)
        {
            await Task.Delay(5);
        }

        await Task.Delay(100);
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
        _encoder.Hold.SetResult();

        Assert.IsType<StillResult.Picture>(await staying);
        Assert.Equal(1, _encoder.Calls);
    }

    [Fact]
    public async Task A_cached_still_is_served_without_a_run()
    {
        await AskAsync();

        StillResult second = await AskAsync(at: Moment + 200);

        Assert.Equal(Keyframe, Assert.IsType<StillResult.Picture>(second).KeyframeMs);
        Assert.Equal(1, _encoder.Calls);

        // The place is asked for each time, the slice only once.
        Assert.Equal(3, _media.StillRequests.Count);
        Assert.Equal(2, _media.StillRequests.Count(request => request.Head));
    }

    [Fact]
    public async Task A_cached_still_is_deleted_when_retention_deletes_its_segment()
    {
        await AskAsync();
        Assert.True(File.Exists(CachedFile()));
        _media.Still = (_, _, _, _) => StillAnswers.Status(HttpStatusCode.NotFound);

        StillResult result = await AskAsync();

        Assert.IsType<StillResult.NotFound>(result);
        Assert.False(File.Exists(CachedFile()));
        Assert.Equal(0, _cache.Count);
    }

    [Fact]
    public async Task No_still_is_made_or_cached_from_an_open_segment()
    {
        _media.Still = (_, _, _, _) => StillAnswers.Status(HttpStatusCode.Conflict);

        StillResult result = await AskAsync();

        Assert.IsType<StillResult.NotYet>(result);
        Assert.Equal(0, _encoder.Calls);
        Assert.Equal(0, _cache.Count);
        Assert.False(Directory.Exists(Path.Combine(_directory.Path, "stills")));
        Assert.Equal([(Moment, true)], _media.StillRequests);
    }

    [Fact]
    public async Task A_segment_that_opens_between_the_place_and_the_slice_makes_no_still()
    {
        _media.Still = (_, _, _, head) => head ? StillAnswers.Place(Keyframe) : StillAnswers.Status(HttpStatusCode.Conflict);

        StillResult result = await AskAsync();

        Assert.IsType<StillResult.NotYet>(result);
        Assert.Equal(0, _encoder.Calls);
        Assert.Equal(0, _cache.Count);
    }

    [Fact]
    public async Task A_cached_still_is_not_served_while_the_media_core_is_down()
    {
        await AskAsync();
        _media.Down = true;

        StillResult result = await AskAsync();

        Assert.IsType<StillResult.MediaDown>(result);
        Assert.True(File.Exists(CachedFile()));
        Assert.Equal(1, _cache.Count);
    }

    [Fact]
    public async Task A_failed_run_answers_unavailable_and_caches_nothing()
    {
        _encoder.Answer = new StillEncoding.Failed("exit");

        StillResult result = await AskAsync();

        Assert.IsType<StillResult.Unavailable>(result);
        Assert.Equal(0, _cache.Count);
        Assert.False(Directory.Exists(Path.Combine(_directory.Path, "stills")));
    }

    [Fact]
    public async Task A_busy_encoder_answers_busy_and_caches_nothing()
    {
        _encoder.Answer = new StillEncoding.Busy();

        StillResult result = await AskAsync();

        Assert.IsType<StillResult.Busy>(result);
        Assert.Equal(0, _cache.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(StillResult.Busy))]
    [InlineData(HttpStatusCode.UnprocessableEntity, typeof(StillResult.TooLarge))]
    [InlineData(HttpStatusCode.NotFound, typeof(StillResult.NotFound))]
    [InlineData(HttpStatusCode.Conflict, typeof(StillResult.NotYet))]
    [InlineData(HttpStatusCode.Unauthorized, typeof(StillResult.MediaDown))]
    [InlineData(HttpStatusCode.InternalServerError, typeof(StillResult.MediaDown))]
    public async Task The_media_cores_refusals_become_the_answers_of_the_route(HttpStatusCode status, Type expected)
    {
        _media.Still = (_, _, _, _) => StillAnswers.Status(status);

        StillResult result = await AskAsync();

        Assert.IsType(expected, result);
        Assert.Equal(0, _encoder.Calls);
    }

    [Fact]
    public async Task A_place_without_the_keyframes_time_is_unavailable()
    {
        _media.Still = (_, _, _, _) => StillAnswers.Status(HttpStatusCode.OK);

        Assert.IsType<StillResult.Unavailable>(await AskAsync());
    }

    [Fact]
    public async Task A_slice_that_claims_more_than_four_mebibytes_is_refused_before_it_is_read()
    {
        _media.Still = (_, _, _, head) => StillAnswers.Place(Keyframe, length: head ? 300 : 5 * 1024 * 1024);

        StillResult result = await AskAsync();

        Assert.IsType<StillResult.TooLarge>(result);
        Assert.Equal(0, _encoder.Calls);
    }

    [Fact]
    public async Task The_sweep_deletes_stills_older_than_the_streams_oldest_footage()
    {
        foreach (long ms in (long[])[1_000, 2_000, 3_000, 4_000])
        {
            _cache.Put("gate", "sub", ms, [0xFF, 0xD8, 1, 2]);
        }

        _cache.Put("gate", "main", 1_500, [0xFF, 0xD8, 1, 2]);
        _media.Extent = _ => new Wire.ExtentReply
        {
            Streams =
            {
                new Wire.StreamExtent { Role = Wire.StreamRole.Sub, Range = new Wire.TimeRange { StartUnixMs = 3_000, EndUnixMs = 9_000 } },
            },
        };
        var sweeper = new StillSweeper(_cache, _media, _time, NullLoggerFactory.Instance);

        int deleted = await sweeper.SweepAsync(CancellationToken.None);

        // Sub keeps 3,000 and 4,000; the main stream has no footage any more, so its picture goes too.
        Assert.Equal(3, deleted);
        Assert.Null(_cache.TryGet("gate", "sub", 2_000));
        Assert.NotNull(_cache.TryGet("gate", "sub", 3_000));
        Assert.NotNull(_cache.TryGet("gate", "sub", 4_000));
        Assert.Null(_cache.TryGet("gate", "main", 1_500));
    }

    [Fact]
    public async Task The_sweep_deletes_the_stills_of_a_camera_that_has_no_footage_any_more()
    {
        _cache.Put("gate", "sub", 1_000, [0xFF, 0xD8, 1, 2]);
        _media.Extent = _ => new Wire.ExtentReply();
        var sweeper = new StillSweeper(_cache, _media, _time, NullLoggerFactory.Instance);

        Assert.Equal(1, await sweeper.SweepAsync(CancellationToken.None));
        Assert.Equal(0, _cache.Count);
    }

    [Fact]
    public async Task The_sweep_deletes_nothing_while_the_media_core_is_down()
    {
        _cache.Put("gate", "sub", 1_000, [0xFF, 0xD8, 1, 2]);
        _media.Down = true;
        var sweeper = new StillSweeper(_cache, _media, _time, NullLoggerFactory.Instance);

        Assert.Equal(0, await sweeper.SweepAsync(CancellationToken.None));
        Assert.Equal(1, _cache.Count);
    }
}
