using System.Net;
using System.Net.Http.Headers;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The recording route's views (Phase 1e, Task 7, D19) over the test server, on segments the recorder wrote and the index
/// lists as the recorder reported them: <c>tracks</c>, <c>audio</c> and <c>after</c>, and what each answers.
/// </summary>
public sealed class RecordingViewsEndpointTests : IAsyncLifetime, IAsyncDisposable
{
    private static readonly byte[] TicketKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly DateTimeOffset Start = new(2026, 10, 14, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly InMemorySegmentStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
    private MediaTicketSigner _tickets = null!;
    private SegmentIndex _index = null!;
    private MediaCore _core = null!;
    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private int _next;

    public async Task InitializeAsync()
    {
        _tickets = new MediaTicketSigner(TicketKey, _time);
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, _time, out _, fill: false, verify: false);
        _core = new MediaCore("volume", CoreConfiguration.Empty with { Version = 1 }, _store, new RecordedLogFactory(_log), _time, static () => 0, new MediaCoreOptions { Index = _index });

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ILoggerFactory>(new RecordedLogFactory(_log));
        builder.Services.AddSingleton(_core).AddSingleton<ISegmentStore>(_store).AddSingleton(_tickets).AddSingleton(new VideoMetrics(_core.Meter));
        _app = builder.Build();
        _app.UseWebSockets();
        MediaEndpoints.Map(_app);
        await _app.StartAsync();
        _http = _app.GetTestClient();
    }

    ValueTask IAsyncDisposable.DisposeAsync() => new(DisposeAsync());

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
        await _core.DisposeAsync();
        _index.Dispose();
        _directory.Dispose();
    }

    /// <summary>
    /// Puts a recorded file in the store and the index, as the recorder would have: a segment of <c>gate</c>'s sub stream,
    /// open (written up to <paramref name="written"/> bytes) or closed, with its audio as a scan of the file reads it.
    /// </summary>
    private long Stored(byte[] file, bool open = false, long? written = null, DateTimeOffset? expired = null)
    {
        var id = new SegmentId("gate", StreamRole.Sub, Start.AddMinutes(_next++));
        using var stream = new MemoryStream(file);
        List<TopLevelBox> boxes = [.. TopLevelBoxes.Walk(stream)];
        int header = (int)boxes.First(box => box.Type == TopLevelBoxes.Moof).Offset;
        using (ISegmentWriter writer = _store.Begin(id, file.AsMemory(0, header)))
        {
            foreach (TopLevelBox box in boxes.Where(box => box.Offset >= header))
            {
                writer.Append(file.AsMemory((int)box.Offset, (int)box.Size));
            }

            writer.Complete();
        }

        stream.Position = 0;
        SegmentAudioInfo? audio = SegmentAudioInfo.Read(stream);
        if (audio is not null && expired is not null)
        {
            audio = audio with { ExpiredAt = expired };
        }

        _index.Opened(id, header);
        _index.Grown(id, written ?? file.Length, 10 * RecorderHarness.S, new KeyframeEntry(0, (uint)header), audio);
        if (!open)
        {
            _index.Closed(id);
        }

        return id.StartUtc.ToUnixTimeMilliseconds();
    }

    private async Task<HttpResponseMessage> GetAsync(long startMs, string query = "", RangeHeaderValue? range = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/recordings/gate/sub/{startMs}{query}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tickets.Issue("gate", "sub", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60)));
        request.Headers.Range = range;
        return await _http.SendAsync(request);
    }

    private static byte[] VideoOnly(byte[] file)
    {
        using var stream = new MemoryStream(file);
        using var view = new MemoryStream();
        SegmentViews.VideoOnly(stream).CopyTo(view);
        return view.ToArray();
    }

    private static int Fragments(byte[] file)
    {
        using var stream = new MemoryStream(file);
        return TopLevelBoxes.Walk(stream).Count(box => box.Type == TopLevelBoxes.Moof);
    }

    [Fact]
    public async Task A_segment_without_audio_is_served_byte_for_byte_as_before()
    {
        byte[] file = SegmentViewsTests.Record(audio: false).Bytes;
        long startMs = Stored(file);

        using HttpResponseMessage whole = await GetAsync(startMs);
        using HttpResponseMessage part = await GetAsync(startMs, range: new RangeHeaderValue(100, 199));
        using HttpResponseMessage pass = await GetAsync(startMs, "?tracks=all&audio=pass");
        using HttpResponseMessage video = await GetAsync(startMs, "?tracks=video");

        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(file, await whole.Content.ReadAsByteArrayAsync());
        Assert.Equal(file.Length, whole.Content.Headers.ContentLength);
        Assert.Equal((true, TimeSpan.FromHours(1)), (whole.Headers.CacheControl!.Private, whole.Headers.CacheControl.MaxAge));
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal($"bytes 100-199/{file.Length}", part.Content.Headers.GetValues("Content-Range").Single());
        Assert.Equal(file[100..200], await part.Content.ReadAsByteArrayAsync());
        Assert.Equal(file, await pass.Content.ReadAsByteArrayAsync());
        Assert.Equal(file, await video.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task A_muxed_segment_without_parameters_is_served_video_only()
    {
        byte[] file = SegmentViewsTests.Record(audio: true).Bytes;
        byte[] view = VideoOnly(file);
        Assert.NotEqual(file.Length, view.Length);
        long startMs = Stored(file);

        using HttpResponseMessage whole = await GetAsync(startMs);
        using HttpResponseMessage part = await GetAsync(startMs, range: new RangeHeaderValue(1000, null));
        using HttpResponseMessage past = await GetAsync(startMs, range: new RangeHeaderValue(view.Length, null));

        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(view, await whole.Content.ReadAsByteArrayAsync());
        Assert.Equal(view.Length, whole.Content.Headers.ContentLength);

        // Ranges are in the view's bytes, and its end is the view's.
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal($"bytes 1000-{view.Length - 1}/{view.Length}", part.Content.Headers.GetValues("Content-Range").Single());
        Assert.Equal(view[1000..], await part.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, past.StatusCode);
    }

    [Fact]
    public async Task An_open_muxed_segment_is_video_only_before_the_index_has_heard_of_its_audio()
    {
        // The init has track 2 from the start; the index learns of the audio with the first growth that carries some.
        SegmentViewsTests.Recorded muxed = SegmentViewsTests.Record(audio: true);
        byte[] file = muxed.Bytes;
        var id = new SegmentId("gate", StreamRole.Sub, Start.AddHours(1));
        using var stream = new MemoryStream(file);
        long header = TopLevelBoxes.Walk(stream).First(box => box.Type == TopLevelBoxes.Moof).Offset;
        using (ISegmentWriter writer = _store.Begin(id, file.AsMemory(0, (int)header)))
        {
            writer.Append(file.AsMemory((int)header));
        }

        _index.Opened(id, header);
        long size = muxed.Sizes[2];
        _index.Grown(id, size, RecorderHarness.S, new KeyframeEntry(0, (uint)header), audio: null);
        Assert.Null(_index.AudioOf(id));

        using HttpResponseMessage response = await GetAsync(id.StartUtc.ToUnixTimeMilliseconds());
        byte[] body = await response.Content.ReadAsByteArrayAsync();

        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.True(VideoOnly(file).AsSpan().StartsWith(body), "the open segment's answer is not the start of its video-only view");
        Assert.False(MuxedInitSegment.HasAudio(SegmentViews.ReadInit(new MemoryStream(body))!));
    }

    [Fact]
    public async Task Tracks_all_with_audio_pass_serves_the_file_as_it_is_with_range()
    {
        byte[] file = SegmentViewsTests.Record(audio: true).Bytes;
        long startMs = Stored(file);

        using HttpResponseMessage whole = await GetAsync(startMs, "?tracks=all&audio=pass");
        using HttpResponseMessage part = await GetAsync(startMs, "?tracks=all&audio=pass", new RangeHeaderValue(500, 1499));

        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(file, await whole.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal($"bytes 500-1499/{file.Length}", part.Content.Headers.GetValues("Content-Range").Single());
        Assert.Equal(file[500..1500], await part.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Every_segment_of_a_run_with_sound_brings_an_audio_track_in_the_format_view_and_not_as_pass()
    {
        // The owner's report: an older recording with the speaker on, "The browser could not decode the video." The run
        // asked pass, and a segment recorded before its sound was came video-only into a both-tracks SourceBuffer, which
        // Chrome refuses ("Initialization segment misses expected aac track"). The player now asks the run's format.
        byte[] heard = SegmentViewsTests.Record(audio: true).Bytes;
        long older = Stored(SegmentViewsTests.Record(audio: false).Bytes);
        long expired = Stored(SegmentViewsTests.Expire(heard), expired: _time.GetUtcNow());
        long newer = Stored(heard);

        foreach (long startMs in new[] { older, expired, newer })
        {
            using HttpResponseMessage pass = await GetAsync(startMs, "?tracks=all&audio=pass");
            using HttpResponseMessage format = await GetAsync(startMs, "?tracks=all&audio=aac@16000/1");
            Assert.Equal(HttpStatusCode.OK, format.StatusCode);
            Assert.True(MuxedInitSegment.HasAudio(InitOf(await format.Content.ReadAsByteArrayAsync())), $"The format view of {startMs} has no audio track.");
            Assert.Equal(startMs == newer, MuxedInitSegment.HasAudio(InitOf(await pass.Content.ReadAsByteArrayAsync())));
        }
    }

    private static byte[] InitOf(byte[] file)
    {
        using var stream = new MemoryStream(file);
        return SegmentViews.ReadInit(stream)!;
    }

    [Fact]
    public async Task A_segment_whose_audio_has_expired_is_served_video_only_even_when_asked_for_both()
    {
        byte[] file = SegmentViewsTests.Record(audio: true).Bytes;
        byte[] expired = SegmentViewsTests.Expire(file);
        long startMs = Stored(expired, expired: _time.GetUtcNow());

        using HttpResponseMessage pass = await GetAsync(startMs, "?tracks=all&audio=pass");
        using HttpResponseMessage plain = await GetAsync(startMs);
        using HttpResponseMessage silent = await GetAsync(startMs, "?tracks=all&audio=aac@16000/1");

        Assert.Equal(HttpStatusCode.OK, pass.StatusCode);
        Assert.Equal(VideoOnly(file), await pass.Content.ReadAsByteArrayAsync());
        Assert.Equal(VideoOnly(file), await plain.Content.ReadAsByteArrayAsync());

        // Asked for a format, the run is given silence there instead (D19).
        Assert.Equal(HttpStatusCode.OK, silent.StatusCode);
        Assert.Equal((await SegmentViewsTests.BothAsync(expired, new AudioFormat("AAC", 16000, 1, ReadOnlyMemory<byte>.Empty), expired: true)).Bytes, await silent.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task After_n_returns_only_the_fragments_written_since()
    {
        SegmentViewsTests.Recorded plain = SegmentViewsTests.Record(audio: false);
        var aac = new AudioFormat("AAC", 16000, 1, ReadOnlyMemory<byte>.Empty);
        long closed = Stored(plain.Bytes);
        long open = Stored(plain.Bytes, open: true, written: plain.Sizes[3]);
        int all = Fragments(plain.Bytes);

        using HttpResponseMessage whole = await GetAsync(closed, "?tracks=all&audio=aac@16000/1");
        using HttpResponseMessage later = await GetAsync(closed, "?tracks=all&audio=AAC@16000/1&after=4", new RangeHeaderValue(0, 9));
        using HttpResponseMessage growing = await GetAsync(open, "?tracks=all&audio=aac@16000/1");

        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal("video/mp4", whole.Content.Headers.ContentType!.MediaType);
        Assert.Equal(all.ToString(System.Globalization.CultureInfo.InvariantCulture), whole.Headers.GetValues(AudioEndpoints.FragmentsHeader).Single());
        Assert.Equal((await SegmentViewsTests.BothAsync(plain.Bytes, aac)).Bytes, await whole.Content.ReadAsByteArrayAsync());

        // No Range on this view: the fragments after the fourth, and the running count.
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        Assert.Equal((await SegmentViewsTests.BothAsync(plain.Bytes, aac, after: 4)).Bytes, await later.Content.ReadAsByteArrayAsync());
        Assert.Equal(all.ToString(System.Globalization.CultureInfo.InvariantCulture), later.Headers.GetValues(AudioEndpoints.FragmentsHeader).Single());

        // An open segment counts what the index says is whole.
        Assert.True(growing.Headers.CacheControl!.NoStore);
        Assert.Equal(Fragments(plain.Bytes[..(int)plain.Sizes[3]]).ToString(System.Globalization.CultureInfo.InvariantCulture), growing.Headers.GetValues(AudioEndpoints.FragmentsHeader).Single());
    }

    [Fact]
    public async Task A_recorded_pcma_segment_is_served_with_its_audio_in_the_target_format()
    {
        byte[] file = SegmentViewsTests.Record(audio: true, format: AudioRun.Pcma).Bytes;
        long startMs = Stored(file);
        long silentMs = Stored(SegmentViewsTests.Record(audio: false).Bytes);

        // Chrome asks for Opus at the camera's rate, which names what it is encoded from: Opus is timed at 48 kHz.
        using HttpResponseMessage opus = await GetAsync(startMs, "?tracks=all&audio=opus@8000/1");
        using HttpResponseMessage silent = await GetAsync(silentMs, "?tracks=all&audio=opus@8000/1");
        byte[] transcoded = await opus.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.OK, opus.StatusCode);
        Assert.Equal(Fragments(file).ToString(System.Globalization.CultureInfo.InvariantCulture), opus.Headers.GetValues(AudioEndpoints.FragmentsHeader).Single());
        (AudioFormat format, IEnumerable<AudioUnit> units) = AudioFragmentReader.Read(new MemoryStream(transcoded), new MediaTime(0));
        Assert.Equal(("OPUS", 48000, 1), (format.Codec, format.SampleRate, format.Channels));
        Assert.True(units.Count() > 100);
        Assert.Equal(HttpStatusCode.OK, silent.StatusCode);
        Assert.Equal("OPUS", AudioFragmentReader.Read(new MemoryStream(await silent.Content.ReadAsByteArrayAsync()), new MediaTime(0)).Format.Codec);

        Assert.False(opus.Headers.Contains(AudioEndpoints.AudioHeader));
        Assert.Equal("silent", silent.Headers.GetValues(AudioEndpoints.AudioHeader).Single());

        using HttpResponseMessage pass = await GetAsync(startMs, "?tracks=all&audio=pass");
        using HttpResponseMessage own = await GetAsync(startMs, "?tracks=all&audio=PCMA@8000/1");
        using HttpResponseMessage rest = await GetAsync(startMs, "?tracks=all&audio=pcma@8000/1&after=0");

        // iPhone Safari plays G.711 through ManagedMediaSource: the browser says pass, and is given the file.
        Assert.Equal(HttpStatusCode.OK, pass.StatusCode);
        Assert.Equal(file, await pass.Content.ReadAsByteArrayAsync());
        Assert.Equal(file, await own.Content.ReadAsByteArrayAsync());

        // after=0: the client has the init already, and is given every fragment without it.
        Assert.Equal(file[SegmentViews.ReadInit(new MemoryStream(file))!.Length..], await rest.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task An_older_pcma_segment_in_an_aac_run_is_served_with_silence_not_415()
    {
        // The picture is never lost over sound: AAC is not encoded here, so the segment's G.711 is left out and the run's
        // AAC track is silent over it, as for a segment without audio.
        byte[] file = SegmentViewsTests.Record(audio: true, format: AudioRun.Pcma).Bytes;
        long startMs = Stored(file);

        using HttpResponseMessage aac = await GetAsync(startMs, "?tracks=all&audio=aac@16000/1");
        using HttpResponseMessage flac = await GetAsync(startMs, "?tracks=all&audio=flac@16000/1");
        byte[] served = await aac.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, aac.StatusCode);
        Assert.Equal("silent", aac.Headers.GetValues(AudioEndpoints.AudioHeader).Single());
        Assert.Equal(Fragments(file).ToString(System.Globalization.CultureInfo.InvariantCulture), aac.Headers.GetValues(AudioEndpoints.FragmentsHeader).Single());
        AudioFormat format = AudioFragmentReader.Read(new MemoryStream(served), new MediaTime(0)).Format;
        Assert.Equal(("AAC", 16000), (format.Codec, format.SampleRate));
        Assert.Equal((await SegmentViewsTests.BothAsync(file, new AudioFormat("AAC", 16000, 1, ReadOnlyMemory<byte>.Empty), expired: true)).Bytes, served);

        // No silent frame of FLAC is known: nothing at all can be made in it.
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, flac.StatusCode);
        Assert.Equal("application/problem+json", flac.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task A_g726_segment_is_refused_as_it_is_because_no_browser_plays_it()
    {
        byte[] file = SegmentViewsTests.Record(audio: true, format: new AudioFormat("G726-32", 8000, 1, ReadOnlyMemory<byte>.Empty)).Bytes;
        long startMs = Stored(file);

        using HttpResponseMessage pass = await GetAsync(startMs, "?tracks=all&audio=pass");
        using HttpResponseMessage plain = await GetAsync(startMs);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, pass.StatusCode);
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Equal(VideoOnly(file), await plain.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("?tracks=all")]
    [InlineData("?tracks=both&audio=pass")]
    [InlineData("?audio=pass")]
    [InlineData("?tracks=video&after=2")]
    [InlineData("?tracks=all&audio=pass&after=2")]
    [InlineData("?tracks=all&audio=aac")]
    [InlineData("?tracks=all&audio=aac@16000")]
    [InlineData("?tracks=all&audio=aac@0/1")]
    [InlineData("?tracks=all&audio=aac@16000/9")]
    [InlineData("?tracks=all&audio=aac@16000/1&after=-1")]
    [InlineData("?tracks=all&audio=aac@16000/1&after=x")]
    public async Task A_view_that_D19_does_not_have_is_400(string query)
    {
        long startMs = Stored(SegmentViewsTests.Record(audio: true).Bytes);

        using HttpResponseMessage response = await GetAsync(startMs, query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Segments_list_their_audio_and_whether_it_expired()
    {
        byte[] muxed = SegmentViewsTests.Record(audio: true).Bytes;
        long plain = Stored(SegmentViewsTests.Record(audio: false).Bytes);
        long withAudio = Stored(muxed);
        long expired = Stored(SegmentViewsTests.Expire(muxed), expired: _time.GetUtcNow());
        long open = Stored(muxed, open: true);
        using var saved = new TempDirectory();
        var applied = new AppliedConfigurationFile(Path.Combine(saved.Path, AppliedConfigurationFile.FileName), new SecretBox(new byte[32], SecretPurposes.AppliedConfiguration));
        await using var previews = new PreviewStreams(_core.Services, _time, _log);
        var control = new MediaControl(_core, applied, previews, static () => null, _log, _time, ServeStart.Clean);
        _core.Start();
        Assert.True(SpinWait.SpinUntil(() => _index.IsComplete, TimeSpan.FromSeconds(10)), "the index was never reconciled");

        Wire.SegmentsReply reply = control.Segments(new Wire.SegmentsRequest { CameraId = "gate", Role = Wire.StreamRole.Sub, FromUnixMs = plain, ToUnixMs = open + 1 });

        Assert.Equal([plain, withAudio, expired, open], reply.Segments.Select(segment => segment.StartUnixMs));
        Wire.Segment[] listed = [.. reply.Segments];
        Assert.Equal(string.Empty, listed[0].AudioCodec);
        Assert.False(listed[0].HasAudioExpiredUnixMs);
        Assert.All(listed[1..], segment => Assert.Equal(("AAC", 16000, 1), (segment.AudioCodec, segment.AudioSampleRate, segment.AudioChannels)));
        Assert.False(listed[1].HasAudioExpiredUnixMs);
        Assert.Equal(_time.GetUtcNow().ToUnixTimeMilliseconds(), listed[2].AudioExpiredUnixMs);
        Assert.True(listed[3].Open);
        Assert.False(listed[3].HasAudioExpiredUnixMs);
    }
}
