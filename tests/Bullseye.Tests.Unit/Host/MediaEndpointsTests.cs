using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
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

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The video endpoints over the test server: a real WebSocket and real HTTP, no TLS and no port (the transport is in
/// <see cref="ServeHostTests"/>). The camera is a stand-in whose sessions the test begins and ends; the clock is one only
/// the test moves, so tickets expire and pictures go stale when the test says.
/// </summary>
public sealed class MediaEndpointsTests : IAsyncLifetime, IAsyncDisposable
{
    private static readonly byte[] TicketKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _directory = new();
    private readonly FaultInjectingSegmentStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
    private readonly Lock _gate = new();
    private readonly List<CameraSession> _sessions = [];
    private MediaTicketSigner _tickets = null!;
    private SegmentIndex _index = null!;
    private MediaCore _core = null!;
    private PreviewStreams _previews = null!;
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        _tickets = new MediaTicketSigner(TicketKey, _time);
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, _time, out _, fill: false, verify: false);
        var gate = new CoreCamera("gate", null, null, [new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.1/sub"), TimeSpan.FromSeconds(20), Recorded: true)], CoreConfiguration.DefaultRetention);
        _core = new MediaCore(
            "volume",
            CoreConfiguration.Empty with { Version = 1, Cameras = [gate] },
            _store,
            new RecordedLogFactory(_log),
            _time,
            static () => 0,
            new MediaCoreOptions { Index = _index, Sessions = Session });
        _previews = new PreviewStreams(_core.Services, _time, new RecordedLogFactory(_log).CreateLogger("test"));

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ILoggerFactory>(new RecordedLogFactory(_log));
        builder.Services.AddSingleton(_core).AddSingleton(_previews).AddSingleton<ISegmentStore>(_store).AddSingleton(_tickets).AddSingleton(new VideoMetrics(_core.Meter));
        _app = builder.Build();
        _app.UseWebSockets();
        MediaEndpoints.Map(_app);
        await _app.StartAsync();
        _core.Start();
        UntilSessions(1);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _previews.DisposeAsync();
        await _core.DisposeAsync();
        _directory.Dispose();
    }

    ValueTask IAsyncDisposable.DisposeAsync() => new(DisposeAsync());

    private sealed record CameraSession(RtspStreamOptions Options, RtspStreamCallbacks Callbacks, TaskCompletionSource<RtspSessionEnd> End);

    private RtspSessionRunner Session(RtspStreamOptions options, RtspStreamCallbacks callbacks) => async cancellation =>
    {
        var session = new CameraSession(options, callbacks, new TaskCompletionSource<RtspSessionEnd>(TaskCreationOptions.RunContinuationsAsynchronously));
        callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
        lock (_gate)
        {
            _sessions.Add(session);
        }

        using CancellationTokenRegistration stop = cancellation.Register(() => session.End.TrySetResult(new RtspSessionEnd(RtspEndReason.Canceled, 0, "stopped")));
        return await session.End.Task;
    };

    private CameraSession Camera(int number = 0)
    {
        lock (_gate)
        {
            return _sessions[number];
        }
    }

    private void UntilSessions(int count) => Assert.True(SpinWait.SpinUntil(() => { lock (_gate) { return _sessions.Count >= count; } }, Soon), $"fewer than {count} sessions began");

    private void Send(params AccessUnit[] units) => Send(Camera(), units);

    private static void Send(CameraSession session, params AccessUnit[] units)
    {
        foreach (AccessUnit unit in units)
        {
            session.Callbacks.Video(unit);
        }
    }

    /// <summary>Frames at 25 fps from <paramref name="first"/> on, a keyframe every second.</summary>
    private static AccessUnit[] Seconds(int frames, int first = 0) =>
        [.. Enumerable.Range(first, frames).Select(frame => frame % 25 == 0 ? Key(frame * F) : Delta(frame * F))];

    private string Ticket(string camera = "gate", string stream = "sub", string use = MediaTicket.UseLive) =>
        _tickets.Issue(camera, stream, use, TimeSpan.FromSeconds(60));

    private async Task<WebSocket> ConnectAsync(string path, string? ticket)
    {
        WebSocketClient client = _app.GetTestServer().CreateWebSocketClient();
        if (ticket is not null)
        {
            client.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + ticket;
        }

        return await client.ConnectAsync(new Uri("ws://media.test" + path), CancellationToken.None).WaitAsync(Soon);
    }

    private static async Task<(WebSocketMessageType Type, byte[] Payload, WebSocketCloseStatus? Close)> ReceiveAsync(WebSocket socket)
    {
        using var timeout = new CancellationTokenSource(Soon);
        using var message = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        while (true)
        {
            WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, timeout.Token);
            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage || result.MessageType == WebSocketMessageType.Close)
            {
                return (result.MessageType, message.ToArray(), result.CloseStatus);
            }
        }
    }

    /// <summary>Reads until the server closes and gives its code; frames still in flight before the close are skipped.</summary>
    private static async Task<WebSocketCloseStatus?> ClosedAsync(WebSocket socket)
    {
        while (true)
        {
            (WebSocketMessageType type, _, WebSocketCloseStatus? close) = await ReceiveAsync(socket);
            if (type == WebSocketMessageType.Close)
            {
                return close;
            }
        }
    }

    private static HttpRequestMessage Recording(long startMs, string? ticket, string stream = "sub", string camera = "gate")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/recordings/{camera}/{stream}/{startMs}");
        if (ticket is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket);
        }

        return request;
    }

    private static readonly SegmentId First = new("gate", StreamRole.Sub, StartUtc);

    private void UntilIndexed(Func<IndexedSegment, bool> condition) =>
        Assert.True(SpinWait.SpinUntil(() => _index.Find(First) is { } segment && condition(segment), Soon), "the segment never got there");

    [Fact]
    public async Task A_viewer_gets_the_description_the_init_segment_and_then_a_fragment_per_frame()
    {
        Send(Key(0), Delta(F), Delta(2 * F));
        using WebSocket socket = await ConnectAsync("/live/gate/sub", Ticket());

        var description = await ReceiveAsync(socket);
        var init = await ReceiveAsync(socket);
        var first = await ReceiveAsync(socket);
        var second = await ReceiveAsync(socket);
        Send(Delta(3 * F));
        var third = await ReceiveAsync(socket);

        Assert.Equal(WebSocketMessageType.Text, description.Type);
        // With where the viewer's time zero is on the server's clock (Task 41).
        Assert.Equal(Delivery.LiveFragmenterTests.Description(0, backlogTicks: 2 * F), Encoding.UTF8.GetString(description.Payload));
        Assert.Equal("ftyp", Encoding.ASCII.GetString(init.Payload, 4, 4));
        using var file = new MemoryStream([.. init.Payload, .. first.Payload, .. second.Payload, .. third.Payload]);
        FragmentScan scan = FragmentReader.Read(file);
        Assert.Equal([0L, F, 2 * F], scan.Fragments.Select(fragment => fragment.BaseDecodeTime));
        Assert.False(scan.Truncated);
    }

    [Fact]
    public async Task A_video_sender_report_of_the_camera_reaches_the_viewers_description_and_an_audio_one_does_not()
    {
        Send(Key(0), Delta(F), Delta(2 * F));

        // The camera's clock says 08:00:00.250 for the video frame at 08:00:00.040 on the timeline.
        Camera().Callbacks.SenderReport(new RtcpSenderReport(RtspTrackKind.Audio, StartUtc.AddSeconds(5), 777, At(F)));
        using WebSocket before = await ConnectAsync("/live/gate/sub", Ticket());
        string beforeText = Encoding.UTF8.GetString((await ReceiveAsync(before)).Payload);
        Camera().Callbacks.SenderReport(new RtcpSenderReport(RtspTrackKind.Video, StartUtc.AddMilliseconds(250), 1000, At(F)));
        Camera().Callbacks.SenderReport(new RtcpSenderReport(RtspTrackKind.Video, StartUtc.AddMilliseconds(260), 1000, null));
        using WebSocket after = await ConnectAsync("/live/gate/sub", Ticket());
        string afterText = Encoding.UTF8.GetString((await ReceiveAsync(after)).Payload);

        Assert.Equal(Delivery.LiveFragmenterTests.Description(0, backlogTicks: 2 * F), beforeText);
        Assert.EndsWith($",\"startMs\":{Delivery.LiveFragmenterTests.StartMs(0)}{Delivery.LiveFragmenterTests.Backlog(2 * F)},\"cameraOffsetMs\":210}}", afterText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_the_camera_starts_a_new_session_the_viewer_is_told_to_connect_again()
    {
        Send(Key(0), Delta(F));
        using WebSocket socket = await ConnectAsync("/live/gate/sub", Ticket());
        await ReceiveAsync(socket);

        Camera().Callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));

        Assert.Equal((WebSocketCloseStatus)4001, await ClosedAsync(socket));
    }

    [Fact]
    public async Task When_the_ingest_session_ends_the_viewer_is_told_at_once_and_nobody_is_given_the_old_picture()
    {
        Send(Key(0), Delta(F));
        using WebSocket socket = await ConnectAsync("/live/gate/sub", Ticket());
        await ReceiveAsync(socket);

        Camera().End.TrySetResult(new RtspSessionEnd(RtspEndReason.Timeout, 2, "the stand-in went silent"));

        Assert.Equal((WebSocketCloseStatus)4001, await ClosedAsync(socket));
        using WebSocket late = await ConnectAsync("/live/gate/sub", Ticket());
        Assert.Equal((WebSocketCloseStatus)4004, await ClosedAsync(late));
    }

    [Fact]
    public async Task A_stream_without_a_keyframe_yet_and_a_camera_that_does_not_exist_close_with_no_stream()
    {
        using WebSocket early = await ConnectAsync("/live/gate/sub", Ticket());
        Assert.Equal((WebSocketCloseStatus)4004, await ClosedAsync(early));

        Send(Delta(0));
        using WebSocket noKeyframe = await ConnectAsync("/live/gate/sub", Ticket());
        Assert.Equal((WebSocketCloseStatus)4004, await ClosedAsync(noKeyframe));

        using WebSocket unknown = await ConnectAsync("/live/yard/sub", Ticket(camera: "yard"));
        Assert.Equal((WebSocketCloseStatus)4004, await ClosedAsync(unknown));

        using WebSocket otherStream = await ConnectAsync("/live/gate/main", Ticket(stream: "main"));
        Assert.Equal((WebSocketCloseStatus)4004, await ClosedAsync(otherStream));
    }

    [Fact]
    public async Task A_picture_that_stopped_moving_is_not_given_to_a_new_viewer_as_live()
    {
        Send(Seconds(26));
        _time.Advance(TimeSpan.FromSeconds(6));

        using WebSocket stale = await ConnectAsync("/live/gate/sub", Ticket());
        Assert.Equal((WebSocketCloseStatus)4004, await ClosedAsync(stale));

        Send(Delta(26 * F));
        using WebSocket fresh = await ConnectAsync("/live/gate/sub", Ticket());
        Assert.Equal(WebSocketMessageType.Text, (await ReceiveAsync(fresh)).Type);
    }

    [Fact]
    public async Task A_camera_of_one_frame_in_ten_seconds_is_not_stale_between_its_frames()
    {
        for (int i = 0; i < 4; i++)
        {
            Send(i == 0 ? Key(0) : Delta(i * 10 * S));
            _time.Advance(TimeSpan.FromSeconds(i == 3 ? 8 : 10));
        }

        using WebSocket socket = await ConnectAsync("/live/gate/sub", Ticket());

        Assert.Equal(WebSocketMessageType.Text, (await ReceiveAsync(socket)).Type);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-ticket")]
    public async Task Without_a_ticket_nothing_is_served(string? ticket)
    {
        using HttpClient http = _app.GetTestClient();
        using HttpRequestMessage request = Recording(0, ticket);

        using HttpResponseMessage response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("/live/gate/sub", ticket));
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("/preview/gate/sub", ticket));
    }

    [Theory]
    [InlineData("yard", "sub", MediaTicket.UseLive)]
    [InlineData("gate", "main", MediaTicket.UseLive)]
    [InlineData("gate", "sub", MediaTicket.UseRecordings)]
    [InlineData("gate", "sub", MediaTicket.UsePreview)]
    public async Task A_ticket_for_another_camera_stream_or_use_opens_no_live_stream(string camera, string stream, string use)
    {
        Send(Key(0), Delta(F));

        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("/live/gate/sub", Ticket(camera, stream, use)));
    }

    [Fact]
    public async Task A_ticket_is_good_for_its_minute_only()
    {
        Send(Key(0), Delta(F));
        string ticket = Ticket();

        _time.Advance(TimeSpan.FromSeconds(61));

        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("/live/gate/sub", ticket));
    }

    [Fact]
    public async Task A_preview_with_the_id_of_a_camera_is_reached_only_by_its_own_route_and_ticket()
    {
        Send(Key(0), Delta(F));
        var preview = new CoreCamera("gate", null, null, [new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.50/sub"), TimeSpan.FromSeconds(20), Recorded: true)], CoreConfiguration.DefaultRetention);
        Task<IReadOnlyList<StreamPipeline>> starting = _previews.StartAsync("gate", preview, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5), CancellationToken.None);
        UntilSessions(2);
        Send(Camera(1), Key(500 * S), Delta((500 * S) + F), Key(501 * S), Delta((501 * S) + F));
        await starting.WaitAsync(Soon);

        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("/preview/gate/sub", Ticket()));
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("/live/gate/sub", Ticket(use: MediaTicket.UsePreview)));
        using WebSocket ofPreview = await ConnectAsync("/preview/gate/sub", Ticket(use: MediaTicket.UsePreview));
        using WebSocket ofCamera = await ConnectAsync("/live/gate/sub", Ticket());

        // The preview's backlog starts at its newest keyframe, the camera's at its own: each sees only its own frames.
        Assert.Equal(WebSocketMessageType.Text, (await ReceiveAsync(ofPreview)).Type);
        Assert.Equal(WebSocketMessageType.Text, (await ReceiveAsync(ofCamera)).Type);
        Assert.False(_previews.Find("gate", StreamRole.Sub)!.Recorded);
        Assert.Equal(4, _previews.Find("gate", StreamRole.Sub)!.FramesReceived);
        Assert.Equal(2, _core.Streams.Single().FramesReceived);
    }

    [Fact]
    public async Task A_running_preview_is_never_reached_by_a_cameras_route_when_no_camera_has_its_id()
    {
        var preview = new CoreCamera("porch", null, null, [new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.50/sub"), TimeSpan.FromSeconds(20), Recorded: true)], CoreConfiguration.DefaultRetention);
        Task<IReadOnlyList<StreamPipeline>> starting = _previews.StartAsync("porch", preview, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5), CancellationToken.None);
        UntilSessions(2);
        Send(Camera(1), Key(500 * S), Delta((500 * S) + F), Key(501 * S), Delta((501 * S) + F));
        await starting.WaitAsync(Soon);

        using WebSocket socket = await ConnectAsync("/live/porch/sub", Ticket(camera: "porch"));
        (WebSocketMessageType type, _, WebSocketCloseStatus? close) = await ReceiveAsync(socket);

        // The first thing it is sent is the close: no description, no picture of the preview.
        Assert.Equal((WebSocketMessageType.Close, (WebSocketCloseStatus)4004), (type, close));
        Assert.Equal(0, _previews.Find("porch", StreamRole.Sub)!.Hub.Viewers);
    }

    [Fact]
    public async Task A_running_camera_is_never_reached_by_the_preview_route_when_no_preview_has_its_id()
    {
        Send(Key(0), Delta(F));

        using WebSocket socket = await ConnectAsync("/preview/gate/sub", Ticket(use: MediaTicket.UsePreview));
        (WebSocketMessageType type, _, WebSocketCloseStatus? close) = await ReceiveAsync(socket);

        Assert.Equal((WebSocketMessageType.Close, (WebSocketCloseStatus)4004), (type, close));
        Assert.Equal(0, _core.Streams.Single().Hub.Viewers);
    }

    [Fact]
    public async Task A_plain_request_to_a_live_route_is_400()
    {
        using HttpClient http = _app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/live/gate/sub");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Ticket());

        Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("/recordings/gate/third/0")]
    [InlineData("/recordings/Gate/sub/0")]
    [InlineData("/recordings/gate/sub/-5")]
    [InlineData("/recordings/gate/sub/soon")]
    public async Task A_route_that_names_no_segment_is_404(string path)
    {
        using HttpClient http = _app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Ticket(use: MediaTicket.UseRecordings));

        Assert.Equal(HttpStatusCode.NotFound, (await http.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task The_open_segment_is_served_up_to_its_last_whole_fragment_and_not_kept()
    {
        // Three groups of pictures: two are written (each when the next keyframe came), the third is in memory.
        Send(Seconds(75));
        UntilIndexed(segment => segment.Open && segment.DurationTicks == 2 * S);
        using HttpClient http = _app.GetTestClient();
        long startMs = StartUtc.ToUnixTimeMilliseconds();

        using HttpResponseMessage response = await http.SendAsync(Recording(startMs, Ticket(use: MediaTicket.UseRecordings)));
        byte[] body = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("video/mp4", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("bytes", response.Headers.AcceptRanges.Single());
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal(body.Length, response.Content.Headers.ContentLength);
        using var file = new MemoryStream(body);
        FragmentScan scan = FragmentReader.Read(file);
        Assert.Equal(2, scan.Fragments.Count);
        Assert.False(scan.Truncated);
        Assert.Equal(_index.Find(First)!.SizeBytes, body.Length);
    }

    [Fact]
    public async Task The_rest_of_a_growing_segment_is_served_by_range_and_416_says_nothing_new_yet()
    {
        Send(Seconds(51));
        UntilIndexed(segment => segment.DurationTicks == 2 * S);
        long size = _index.Find(First)!.SizeBytes;
        using HttpClient http = _app.GetTestClient();
        long startMs = StartUtc.ToUnixTimeMilliseconds();
        string ticket = Ticket(use: MediaTicket.UseRecordings);

        using HttpRequestMessage atEnd = Recording(startMs, ticket);
        atEnd.Headers.Range = new RangeHeaderValue(size, null);
        using HttpResponseMessage nothingYet = await http.SendAsync(atEnd);
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, nothingYet.StatusCode);
        Assert.Equal($"bytes */{size}", nothingYet.Content.Headers.GetValues("Content-Range").Single());

        Send(Seconds(25, first: 51));
        UntilIndexed(segment => segment.DurationTicks == 3 * S);
        long grown = _index.Find(First)!.SizeBytes;
        using HttpRequestMessage rest = Recording(startMs, ticket);
        rest.Headers.Range = new RangeHeaderValue(size, null);
        using HttpResponseMessage part = await http.SendAsync(rest);
        byte[] more = await part.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal($"bytes {size}-{grown - 1}/{grown}", part.Content.Headers.GetValues("Content-Range").Single());
        Assert.Equal(grown - size, more.Length);
        Assert.Equal("moof", Encoding.ASCII.GetString(more, 4, 4));

        using HttpRequestMessage ranged = Recording(startMs, ticket);
        ranged.Headers.Range = new RangeHeaderValue(4, 7);
        using HttpResponseMessage head = await http.SendAsync(ranged);
        Assert.Equal("ftyp", Encoding.ASCII.GetString(await head.Content.ReadAsByteArrayAsync()));
    }

    [Fact]
    public async Task A_segment_closed_at_the_end_of_its_session_may_be_kept_and_its_listing_says_closed()
    {
        Send(Seconds(51));
        UntilIndexed(segment => segment.DurationTicks == 2 * S);

        Camera().End.TrySetResult(new RtspSessionEnd(RtspEndReason.Timeout, 51, "the stand-in went silent"));
        UntilIndexed(segment => !segment.Open);
        using HttpClient http = _app.GetTestClient();
        using HttpResponseMessage response = await http.SendAsync(Recording(StartUtc.ToUnixTimeMilliseconds(), Ticket(use: MediaTicket.UseRecordings)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((true, false, TimeSpan.FromHours(1)), (response.Headers.CacheControl!.Private, response.Headers.CacheControl.NoStore, response.Headers.CacheControl.MaxAge));
        Assert.Equal(_index.Find(First)!.SizeBytes, (await response.Content.ReadAsByteArrayAsync()).Length);
    }

    [Fact]
    public async Task A_file_removed_behind_the_index_is_404_and_its_row_is_kept()
    {
        Send(Seconds(51));
        Camera().End.TrySetResult(new RtspSessionEnd(RtspEndReason.Timeout, 51, "the stand-in went silent"));
        UntilIndexed(segment => !segment.Open);
        _store.Inner.Delete(_index.Find(First)!.Id);
        using HttpClient http = _app.GetTestClient();

        using HttpResponseMessage response = await http.SendAsync(Recording(StartUtc.ToUnixTimeMilliseconds(), Ticket(use: MediaTicket.UseRecordings)));
        using HttpResponseMessage unknown = await http.SendAsync(Recording(12_345, Ticket(use: MediaTicket.UseRecordings)));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.NotNull(_index.Find(First));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task A_recordings_location_that_does_not_answer_is_503()
    {
        Send(Seconds(51));
        UntilIndexed(segment => segment.DurationTicks == 2 * S);
        _store.FailWhen = operation => operation == "read";
        using HttpClient http = _app.GetTestClient();

        using HttpResponseMessage response = await http.SendAsync(Recording(StartUtc.ToUnixTimeMilliseconds(), Ticket(use: MediaTicket.UseRecordings)));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(_log.At(LogLevel.Warning), line => line.Message.Contains("could not be served", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("gate", "main", MediaTicket.UseRecordings)]
    [InlineData("yard", "sub", MediaTicket.UseRecordings)]
    [InlineData("gate", "sub", MediaTicket.UseLive)]
    public async Task A_ticket_for_another_camera_stream_or_use_opens_no_recording(string camera, string stream, string use)
    {
        using HttpClient http = _app.GetTestClient();

        using HttpResponseMessage response = await http.SendAsync(Recording(StartUtc.ToUnixTimeMilliseconds(), Ticket(camera, stream, use)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
