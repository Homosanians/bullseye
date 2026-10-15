using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The segment being written, served from a real <see cref="FileSegmentStore"/> on disk through the video routes, asked
/// for as the web player asks: the start from the segments listing, the whole file first, then <c>bytes=N-</c> for what
/// was added. The volume is a temporary folder, or the folder <see cref="VolumeVariable"/> names. To check the file
/// system on which a file moved while open could not be reached by its new name until it closed (which made the open
/// segment 404), run these tests inside a Linux container on Docker Desktop, with a Windows folder bind-mounted into it
/// and the variable set to the mount point inside the container. Run on the Windows host, that folder is plain NTFS and
/// shows nothing.
/// </summary>
public sealed class OpenSegmentOnDiskTests : IAsyncLifetime, IAsyncDisposable
{
    /// <summary>A folder to put the volume in instead of a temporary one.</summary>
    public const string VolumeVariable = "BULLSEYE_TEST_VOLUME";

    private static readonly byte[] TicketKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private static readonly SegmentId First = new("gate", StreamRole.Sub, StartUtc);

    private readonly TempDirectory _directory = new();
    private readonly string _volume;
    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
    private readonly Lock _gate = new();
    private readonly List<(RtspStreamCallbacks Callbacks, TaskCompletionSource<RtspSessionEnd> End)> _sessions = [];
    private MediaTicketSigner _tickets = null!;
    private SegmentIndex _index = null!;
    private MediaCore _core = null!;
    private PreviewStreams _previews = null!;
    private MediaControl _control = null!;
    private WebApplication _app = null!;

    public OpenSegmentOnDiskTests()
    {
        string? chosen = Environment.GetEnvironmentVariable(VolumeVariable);
        _volume = string.IsNullOrEmpty(chosen) ? Path.Combine(_directory.Path, "volume") : Path.Combine(chosen, Guid.NewGuid().ToString("N"));
    }

    public async Task InitializeAsync()
    {
        var store = new FileSegmentStore(_volume);
        _tickets = new MediaTicketSigner(TicketKey, _time);
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), store, _time, out _, fill: false, verify: false);
        var gate = new CoreCamera("gate", null, null, [new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.1/sub"), TimeSpan.FromSeconds(20), Recorded: true)], CoreConfiguration.DefaultRetention);
        _core = new MediaCore(
            _volume,
            CoreConfiguration.Empty with { Version = 1, Cameras = [gate] },
            store,
            new RecordedLogFactory(_log),
            _time,
            static () => 0,
            new MediaCoreOptions { Index = _index, Sessions = Session });
        _previews = new PreviewStreams(_core.Services, _time, new RecordedLogFactory(_log).CreateLogger("test"));
        var saved = new AppliedConfigurationFile(Path.Combine(_directory.Path, AppliedConfigurationFile.FileName), new SecretBox(new byte[32], SecretPurposes.AppliedConfiguration));
        _control = new MediaControl(_core, saved, _previews, () => null, _log, _time, ServeStart.Clean);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ILoggerFactory>(new RecordedLogFactory(_log));
        builder.Services.AddSingleton(_core).AddSingleton(_previews).AddSingleton<ISegmentStore>(store).AddSingleton(_tickets).AddSingleton(new VideoMetrics(_core.Meter));
        _app = builder.Build();
        MediaEndpoints.Map(_app);
        await _app.StartAsync();
        _core.Start();
        Assert.True(SpinWait.SpinUntil(() => _index.IsComplete, Soon), "the index was never reconciled");
        Assert.True(SpinWait.SpinUntil(() => { lock (_gate) { return _sessions.Count > 0; } }, Soon), "the camera was never asked for");
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _previews.DisposeAsync();
        await _core.DisposeAsync();
        _index.Dispose();
        _directory.Dispose();
        if (_volume.StartsWith(_directory.Path, StringComparison.Ordinal) || !Directory.Exists(_volume))
        {
            return;
        }

        try
        {
            Directory.Delete(_volume, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A shared file system may let go of a handle late; what is left is in the folder the variable names.
        }
    }

    ValueTask IAsyncDisposable.DisposeAsync() => new(DisposeAsync());

    private RtspSessionRunner Session(RtspStreamOptions options, RtspStreamCallbacks callbacks) => async cancellation =>
    {
        var end = new TaskCompletionSource<RtspSessionEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
        lock (_gate)
        {
            _sessions.Add((callbacks, end));
        }

        using CancellationTokenRegistration stop = cancellation.Register(() => end.TrySetResult(new RtspSessionEnd(RtspEndReason.Canceled, 0, "stopped")));
        return await end.Task;
    };

    private (RtspStreamCallbacks Callbacks, TaskCompletionSource<RtspSessionEnd> End) Camera()
    {
        lock (_gate)
        {
            return _sessions[0];
        }
    }

    /// <summary>Frames at 25 fps from <paramref name="first"/> on, a keyframe every second.</summary>
    private void Send(int frames, int first = 0)
    {
        RtspStreamCallbacks callbacks = Camera().Callbacks;
        for (int frame = first; frame < first + frames; frame++)
        {
            callbacks.Video(frame % 25 == 0 ? Key(frame * F) : Delta(frame * F));
        }
    }

    private void UntilIndexed(Func<IndexedSegment, bool> condition) =>
        Assert.True(SpinWait.SpinUntil(() => _index.Find(First) is { } segment && condition(segment), Soon), "the segment never got there");

    /// <summary>The one segment of the stream, as the control plane lists it for the web.</summary>
    private Wire.Segment Listed() =>
        Assert.Single(_control.Segments(new Wire.SegmentsRequest { CameraId = "gate", Role = Wire.StreamRole.Sub, FromUnixMs = 0, ToUnixMs = 4_000_000_000_000 }).Segments);

    /// <summary>As the player asks (<c>fetchWhole</c>): no range for the start of the file, <c>bytes=N-</c> for the rest of it.</summary>
    private async Task<(HttpResponseMessage Response, byte[] Body)> FetchAsync(long startMs, long from = 0)
    {
        using HttpClient http = _app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/recordings/gate/sub/{startMs}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tickets.Issue("gate", "sub", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60)));
        request.Headers.Accept.ParseAdd("video/mp4");
        if (from > 0)
        {
            request.Headers.Range = new RangeHeaderValue(from, null);
        }

        HttpResponseMessage response = await http.SendAsync(request);
        return (response, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task The_segment_being_written_on_disk_is_served_as_the_player_asks_for_it_and_then_once_closed()
    {
        // Two groups of pictures are written (each when the next keyframe came); the third is in memory.
        Send(51);
        UntilIndexed(segment => segment.Open && segment.DurationTicks == 2 * S);
        Wire.Segment open = Listed();
        Assert.True(open.Open);

        (HttpResponseMessage whole, byte[] body) = await FetchAsync(open.StartUnixMs);
        using (whole)
        {
            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
            Assert.True(whole.Headers.CacheControl!.NoStore);
            Assert.Equal(open.SizeBytes, body.Length);
            using var file = new MemoryStream(body);
            FragmentScan scan = FragmentReader.Read(file);
            Assert.Equal((2, false), (scan.Fragments.Count, scan.Truncated));
        }

        // Following the newest footage: what was added since, from where the last answer ended.
        Send(25, first: 51);
        UntilIndexed(segment => segment.DurationTicks == 3 * S);
        Wire.Segment grown = Listed();
        (HttpResponseMessage rest, byte[] more) = await FetchAsync(grown.StartUnixMs, from: open.SizeBytes);
        using (rest)
        {
            Assert.Equal(HttpStatusCode.PartialContent, rest.StatusCode);
            Assert.True(rest.Headers.CacheControl!.NoStore);
            Assert.Equal($"bytes {open.SizeBytes}-{grown.SizeBytes - 1}/{grown.SizeBytes}", rest.Content.Headers.GetValues("Content-Range").Single());
            Assert.Equal("moof", Encoding.ASCII.GetString(more, 4, 4));
        }

        Camera().End.TrySetResult(new RtspSessionEnd(RtspEndReason.Timeout, 76, "the stand-in went silent"));
        UntilIndexed(segment => !segment.Open);
        Wire.Segment closed = Listed();
        (HttpResponseMessage after, byte[] all) = await FetchAsync(closed.StartUnixMs, from: grown.SizeBytes - 4);
        using (after)
        {
            Assert.False(closed.Open);
            Assert.Equal(HttpStatusCode.PartialContent, after.StatusCode);
            Assert.False(after.Headers.CacheControl!.NoStore);
            Assert.Equal(closed.SizeBytes - grown.SizeBytes + 4, all.Length);
        }
    }
}
