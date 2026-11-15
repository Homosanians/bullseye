using System.Globalization;
using System.Net;
using System.Text.Json;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Cases;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Mp4;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.Mp4.TestStreams;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class ClipApiTests
{
    private const int Frame = 3_600; // 25 fps in 90 kHz ticks
    private const int SegmentSeconds = 10;

    private static readonly DateTimeOffset Noon = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// A segment as the recorder writes it: its own writer, so its tfdt counts from its first frame, and one fragment per second
    /// (a keyframe every 25 frames).
    /// </summary>
    internal static byte[] Segment(long startMs, int seconds = SegmentSeconds, VideoCodec codec = VideoCodec.H264)
    {
        bool h264 = codec == VideoCodec.H264;
        long origin = MediaTime.FromUtc(DateTimeOffset.FromUnixTimeMilliseconds(startMs)).Ticks;
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(codec, h264 ? Keyframe264() : Keyframe265()));
        using var file = new MemoryStream();
        file.Write(writer.CreateInitSegment().Span);
        for (int second = 0; second < seconds; second++)
        {
            List<AccessUnit> units = [.. Enumerable.Range(0, 25).Select(i => new AccessUnit(new MediaTime(origin + ((((long)second * 25) + i) * Frame)), i == 0, i == 0 ? (h264 ? Keyframe264() : Keyframe265()) : (h264 ? Delta264() : Delta265())))];
            file.Write(writer.WriteFragment(units, new MediaTime(origin + ((long)(second + 1) * 25 * Frame))).Span);
        }

        return file.ToArray();
    }

    /// <summary>
    /// A media core with ten-second segments of one stream of gate (main unless said) from noon, three unless said, and none of
    /// the other stream.
    /// </summary>
    private static void Serve(ControlHostFixture host, int segments = 3, int[]? startSeconds = null, Wire.StreamRole role = Wire.StreamRole.Main, VideoCodec codec = VideoCodec.H264)
    {
        long[] starts = [.. (startSeconds ?? [.. Enumerable.Range(0, segments).Select(i => i * SegmentSeconds)]).Select(second => Noon.AddSeconds(second).ToUnixTimeMilliseconds())];
        host.Media.Segments = request =>
        {
            var reply = new Wire.SegmentsReply();
            if (request.CameraId == "gate" && request.Role == role)
            {
                foreach (long start in starts.Where(start => start < request.ToUnixMs && start + (SegmentSeconds * 1000) > request.FromUnixMs))
                {
                    reply.Segments.Add(new Wire.Segment { StartUnixMs = start, DurationMs = SegmentSeconds * 1000, SizeBytes = 1 });
                }
            }

            return reply;
        };
        host.Media.Segment = (_, _, start, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Segment(start, codec: codec)) };
    }

    private static string Query(DateTimeOffset from, DateTimeOffset to) =>
        $"from={Uri.EscapeDataString(from.ToString("O", CultureInfo.InvariantCulture))}&to={Uri.EscapeDataString(to.ToString("O", CultureInfo.InvariantCulture))}";

    [Fact]
    public async Task A_clip_joins_the_fragments_of_the_span_from_several_segments_into_one_regular_mp4_with_its_moov_at_the_end()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        Serve(host);

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon.AddSeconds(5.5), Noon.AddSeconds(24.5))}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("video/mp4", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        string name = host.Services.GetRequiredService<CameraStore>().Find("gate")!.Name;
        Assert.Equal(ClipApi.FileName(name, Noon.AddSeconds(5.5), host.Time.LocalTimeZone, "main"), response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.EndsWith(".mp4", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();

        // The fragment that holds `from` (5 s) to the last that starts before `to` (24 s): twenty seconds, one mdat each, no moof.
        RegularMp4 clip = RegularMp4.Read(bytes);
        Assert.Equal(["ftyp", .. Enumerable.Repeat("mdat", 20), "moov"], clip.TopLevel);
        Assert.Equal("avc1", clip.SampleEntry);
        Assert.Equal(90_000u, clip.Timescale);
        Assert.Equal(500, clip.Sizes.Count);
        Assert.All(clip.Durations, duration => Assert.Equal((uint)Frame, duration));
        Assert.Equal(Enumerable.Range(0, 20).Select(second => (uint)((second * 25) + 1)), clip.SyncSamples!);
        Assert.Equal(20, clip.ChunkOffsets.Count);
        Assert.Equal([(1u, 25u)], clip.Chunks);

        // Each sample's bytes are the frame as recorded, its slice behind a four-byte length: an IDR, then a delta slice.
        IReadOnlyList<long> offsets = clip.SampleOffsets();
        Assert.Equal(Slice264(idr: true).Length + 4, (int)clip.Sizes[0]);
        Assert.Equal(Slice264(idr: false).Length + 4, (int)clip.Sizes[1]);
        Assert.Equal(0x65, bytes[offsets[0] + 4]);
        Assert.Equal(0x41, bytes[offsets[1] + 4]);

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit row = Assert.Single(rows, found => found.Action == AuditActions.ClipDownloaded);
        Assert.Equal(("done", ControlHostFixture.AdminUser), (row.Outcome, row.ActorName));
        Assert.Contains("downloaded a clip of", row.Description, StringComparison.Ordinal);
    }

    /// <summary>A masker that sends a mark and then the copied clip as it was, and says what it was given.</summary>
    private sealed class FakeClipMasker : IClipMasker
    {
        public static readonly byte[] Mark = "MASKED"u8.ToArray();

        public List<(byte[] Clip, string Mask)> Runs { get; } = [];

        public bool Fail { get; set; }

        /// <summary>Set: a run waits for it, holding the encoder slot.</summary>
        public TaskCompletionSource? Hold { get; set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task EncodeAsync(string clipPath, string maskAddress, Stream output, CancellationToken cancellation)
        {
            byte[] clip = await File.ReadAllBytesAsync(clipPath, cancellation);
            Runs.Add((clip, maskAddress));
            Started.TrySetResult();
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(cancellation);
            }

            if (Fail)
            {
                throw new IOException("The encoder failed.");
            }

            await output.WriteAsync(Mark, cancellation);
            await output.WriteAsync(clip, cancellation);
        }
    }

    [Fact]
    public async Task A_clip_of_a_camera_with_a_privacy_mask_is_encoded_again_with_the_mask_and_never_goes_out_unmasked()
    {
        var masker = new FakeClipMasker();
        await using ControlHostFixture host = await CasesApiTests.HostAsync(services: services => services.AddSingleton<IClipMasker>(masker));
        Serve(host);
        string query = $"api/v1/devices/gate/clip?{Query(Noon.AddSeconds(5.5), Noon.AddSeconds(24.5))}";
        byte[] copied = await host.Client.GetByteArrayAsync(query);
        Assert.Empty(masker.Runs);

        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate",
            [new Bullseye.Control.Domain.Analysis.Zone("p1", "Window", Bullseye.Control.Domain.Analysis.ZoneKind.PrivacyMask,
                [new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.5)], [], null, null, "series-2")]));
        byte[] masked = await host.Client.GetByteArrayAsync(query);

        // The copy as before went to the encoder, with the masks' picture; what went out is what it made.
        (byte[] clip, string mask) = Assert.Single(masker.Runs);
        Assert.Equal(copied, clip);
        Assert.StartsWith("data:image/png;base64,", mask, StringComparison.Ordinal);
        Assert.Equal([.. FakeClipMasker.Mark, .. copied], masked);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(host.DataDirectory, "exports")));

        // An encoder that fails: refused before a byte, never the copy instead.
        masker.Fail = true;
        using HttpResponseMessage failed = await host.Client.GetAsync(query);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.DoesNotContain("ftyp", System.Text.Encoding.ASCII.GetString(await failed.Content.ReadAsByteArrayAsync()), StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(host.DataDirectory, "exports")));
    }

    private static Bullseye.Control.Domain.Analysis.Zone WindowMask() =>
        new("p1", "Window", Bullseye.Control.Domain.Analysis.ZoneKind.PrivacyMask, [new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.5)], [], null, null, "series-2");

    [Fact]
    public async Task A_second_masked_download_while_one_is_prepared_is_told_to_wait_and_a_box_short_of_room_makes_none()
    {
        var masker = new FakeClipMasker { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using ControlHostFixture host = await CasesApiTests.HostAsync(services: services => services.AddSingleton<IClipMasker>(masker));
        Serve(host);
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate", [WindowMask()]));
        string query = $"api/v1/devices/gate/clip?{Query(Noon.AddSeconds(5.5), Noon.AddSeconds(24.5))}";

        Task<HttpResponseMessage> first = host.Client.GetAsync(query);
        await masker.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        using HttpResponseMessage second = await host.Client.GetAsync(query);
        masker.Hold.SetResult();
        using HttpResponseMessage done = await first;

        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Single(masker.Runs);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(host.DataDirectory, "exports")));

        // Too little room on the data volume: no copy is begun.
        var full = new ClipMasking(host.Services.GetRequiredService<Bullseye.Control.Host.Stills.PrivacyMasks>(), masker, host.DataDirectory, _ => ClipMasking.MinFreeBytes - 1);
        ClipMaskUnavailableException refused = await Assert.ThrowsAsync<ClipMaskUnavailableException>(() => full.ForAsync("gate", wait: false, CancellationToken.None));
        Assert.False(refused.Busy);
        Assert.Null(await full.ForAsync("yard", wait: false, CancellationToken.None));
        await using (MaskedClip? again = await new ClipMasking(host.Services.GetRequiredService<Bullseye.Control.Host.Stills.PrivacyMasks>(), masker, host.DataDirectory, _ => long.MaxValue).ForAsync("gate", wait: false, CancellationToken.None))
        {
            Assert.NotNull(again);
        }
    }

    [Fact]
    public async Task A_download_whose_camera_masks_change_while_it_is_made_stops_and_writes_nothing_more()
    {
        var masker = new FakeClipMasker { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using ControlHostFixture host = await CasesApiTests.HostAsync(services: services => services.AddSingleton<IClipMasker>(masker));
        Serve(host);
        var zones = host.Services.GetRequiredService<ZoneStore>();
        Assert.True(zones.Replace("gate", [WindowMask()]));
        string query = $"api/v1/devices/gate/clip?{Query(Noon.AddSeconds(5.5), Noon.AddSeconds(24.5))}";

        // The copy is made with one mask; a second is drawn before the encoder writes.
        Task<HttpResponseMessage> asked = host.Client.GetAsync(query);
        await masker.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(zones.Replace("gate", [WindowMask(), WindowMask() with { Id = "p2", Name = "Door" }]));
        masker.Hold.SetResult();
        using HttpResponseMessage stopped = await asked;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, stopped.StatusCode);
        Assert.Contains("privacy masks changed", await stopped.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(host.DataDirectory, "exports")));

        // The guard itself: a write once the masks are not the same throws, before anything reaches the stream.
        using var sink = new MemoryStream();
        bool same = true;
        await using var guard = new MaskGuardStream(sink, () => same);
        await guard.WriteAsync(new byte[] { 1 });
        same = false;
        await Assert.ThrowsAsync<PrivacyMasksChangedException>(async () => await guard.WriteAsync(new byte[] { 2 }));
        Assert.Equal([1], sink.ToArray());
    }

    [Fact]
    public async Task A_renewed_copy_starts_empty_in_a_new_file_and_the_old_one_is_gone()
    {
        using var directory = new Bullseye.Tests.Unit.Storage.TempDirectory();
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate", [WindowMask()]));
        var masking = new ClipMasking(host.Services.GetRequiredService<Bullseye.Control.Host.Stills.PrivacyMasks>(), new FakeClipMasker(), directory.Path, _ => long.MaxValue);
        MaskedClip clip = (await masking.ForAsync("gate", wait: false, CancellationToken.None))!;
        await clip.Stream.WriteAsync(new byte[] { 1, 2, 3 });
        string first = clip.Path;

        await clip.RenewAsync();

        Assert.False(File.Exists(first));
        Assert.Equal(0, clip.Stream.Length);
        await clip.DisposeAsync();
        Assert.False(File.Exists(clip.Path));
        // The slot came back with the dispose.
        await using MaskedClip? next = await masking.ForAsync("gate", wait: false, CancellationToken.None);
        Assert.NotNull(next);
    }

    [Fact]
    public async Task The_moov_durations_are_the_sum_of_the_samples_in_mvhd_tkhd_and_mdhd()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host);

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(30))}");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        RegularMp4 clip = RegularMp4.Read(await response.Content.ReadAsByteArrayAsync());

        ulong samples = clip.Durations.Aggregate(0UL, (sum, duration) => sum + duration);
        Assert.Equal(30UL * 90_000, samples);
        Assert.Equal(samples, clip.MediaDuration);
        Assert.Equal(1000u, clip.MovieTimescale);
        Assert.Equal(30_000UL, clip.MovieDuration);
        Assert.Equal(30_000UL, clip.TrackDuration);
    }

    [Fact]
    public async Task A_hole_in_the_recording_is_added_to_the_frame_before_it_so_the_clip_keeps_the_time_of_day()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, startSeconds: [0, 20]);

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(30))}");
        RegularMp4 clip = RegularMp4.Read(await response.Content.ReadAsByteArrayAsync());

        Assert.Equal(500, clip.Sizes.Count);
        Assert.Equal((uint)(Frame + (10 * 90_000)), clip.Durations[249]);
        Assert.Equal(30UL * 90_000, clip.MediaDuration);
        Assert.Equal(30_000UL, clip.MovieDuration);
    }

    [Fact]
    public async Task A_clip_of_the_sub_stream_says_so_in_its_file_name()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, role: Wire.StreamRole.Sub);

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(10))}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.EndsWith("-sub.mp4", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_thirty_minute_clip_streams_as_it_reads_and_keeps_only_its_sample_tables()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        const int Segments = 180;
        Serve(host, segments: Segments);
        var sink = new Sink();
        var outputWhenAsked = new List<long>();
        Func<string, string, long, string?, HttpResponseMessage> serve = host.Media.Segment;
        host.Media.Segment = (camera, stream, start, range) =>
        {
            outputWhenAsked.Add(sink.Bytes);
            return serve(camera, stream, start, range);
        };
        IReadOnlyList<Wire.Segment> listed = await host.Services.GetRequiredService<SegmentReader>().ListAsync("gate", "main", Noon, Noon.AddMinutes(30), CancellationToken.None);

        ClipMp4Writer.Result result = await ClipMp4Writer.WriteAsync("gate", "main", listed, Noon, Noon.AddMinutes(30), host.Services.GetRequiredService<SegmentReader>(), (_, _) => ValueTask.FromResult<Stream>(sink), CancellationToken.None);

        Assert.Equal((Segments * SegmentSeconds, 30 * 60 * 25), (result.Fragments, result.Samples));
        Assert.Empty(result.Rest);

        // Each segment's footage has gone out before the next is asked for: nothing is gathered first.
        Assert.Equal(Segments, outputWhenAsked.Count);
        Assert.All(Enumerable.Range(1, Segments - 1), index => Assert.True(outputWhenAsked[index] > outputWhenAsked[index - 1], $"nothing was written before segment {index} was read"));

        // The moov, the one thing held to the end, is the sample tables: a few bytes a frame.
        Assert.True(sink.LastWrite < (result.Samples * 6) + 4096, $"a moov of {sink.LastWrite} bytes for {result.Samples} frames");
        Assert.True(sink.LargestWrite < 64 * 1024 || sink.LargestWrite == sink.LastWrite, $"a write of {sink.LargestWrite} bytes");
    }

    [MediaToolsTheory]
    [InlineData(VideoCodec.H264, "h264")]
    [InlineData(VideoCodec.H265, "hevc")]
    public async Task Ffprobe_reads_the_duration_the_frame_count_and_every_keyframe_of_a_downloaded_clip(VideoCodec codec, string name)
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, codec: codec);
        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon.AddSeconds(5.5), Noon.AddSeconds(24.5))}");
        string directory = Directory.CreateTempSubdirectory("bullseye-clip-").FullName;
        try
        {
            string file = Path.Combine(directory, "clip.mp4");
            await File.WriteAllBytesAsync(file, await response.Content.ReadAsByteArrayAsync());

            // nb_frames is read from the moov's sample tables, which a fragmented file does not have.
            (int exitCode, string output, string errors) = MediaTools.Run("ffprobe", "-v", "error", "-show_entries", "format=duration,nb_streams:stream=codec_name,codec_tag_string,nb_frames", "-of", "default=nw=1", file);
            Assert.True(exitCode == 0, errors);
            Dictionary<string, string> facts = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => line.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]);
            Assert.Equal(name, facts["codec_name"]);
            Assert.Equal(codec == VideoCodec.H264 ? "avc1" : "hvc1", facts["codec_tag_string"]);
            Assert.Equal("1", facts["nb_streams"]);
            Assert.Equal("500", facts["nb_frames"]);
            Assert.InRange(double.Parse(facts["duration"], CultureInfo.InvariantCulture), 19.99, 20.01);

            (exitCode, output, errors) = MediaTools.Run("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "packet=flags", "-of", "csv=p=0", file);
            Assert.True(exitCode == 0, errors);
            string[] flags = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(500, flags.Length);
            Assert.Equal(Enumerable.Range(0, 500).Where(index => index % 25 == 0), Enumerable.Range(0, 500).Where(index => flags[index].StartsWith('K')));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_user_without_playback_is_refused_with_403()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host);
        (HttpClient live, _) = await CasesApiTests.UserAsync(host, ScopedUser.LiveOnly("lou", "gate"), 45);

        using HttpResponseMessage response = await live.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(10))}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_span_over_thirty_minutes_or_backwards_is_refused_with_422()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host);

        using HttpResponseMessage tooLong = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddMinutes(30).AddSeconds(1))}");
        using HttpResponseMessage backwards = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(-1))}");
        using HttpResponseMessage missing = await host.Client.GetAsync("api/v1/devices/gate/clip");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, backwards.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
    }

    [Fact]
    public async Task A_span_with_no_footage_or_an_unknown_camera_is_404_and_is_not_audited()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        Serve(host);

        using HttpResponseMessage empty = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon.AddHours(1), Noon.AddHours(1).AddSeconds(10))}");
        using HttpResponseMessage unknown = await host.Client.GetAsync($"api/v1/devices/nowhere/clip?{Query(Noon, Noon.AddSeconds(10))}");

        Assert.Equal(HttpStatusCode.NotFound, empty.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.DoesNotContain(rows, found => found.Action == AuditActions.ClipDownloaded);
    }

    [Fact]
    public async Task A_fragment_cut_off_at_the_end_of_a_segment_still_being_written_is_left_out()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, segments: 1);
        host.Media.Segment = (_, _, start, _) =>
        {
            byte[] whole = Segment(start);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(whole[..^10]) };
        };

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(10))}");

        RegularMp4 clip = RegularMp4.Read(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(["ftyp", .. Enumerable.Repeat("mdat", 9), "moov"], clip.TopLevel);
        Assert.Equal(9 * 25, clip.Sizes.Count);
    }

    [Fact]
    public async Task A_span_across_a_change_of_codec_gives_the_part_before_it_and_logs_where_the_clip_ends_once()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host);
        long changeAt = Noon.AddSeconds(10).ToUnixTimeMilliseconds();
        host.Media.Segment = (_, _, start, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Segment(start, codec: start >= changeAt ? VideoCodec.H265 : VideoCodec.H264)),
        };

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(30))}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        RegularMp4 clip = RegularMp4.Read(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(["ftyp", .. Enumerable.Repeat("mdat", 10), "moov"], clip.TopLevel);
        Assert.Equal("avc1", clip.SampleEntry);
        Assert.Single(host.Logs.Lines, line => line.Message.Contains("ends about 20 s before the end asked for", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_init_with_an_audio_track_before_the_video_gives_the_video_track_only_and_logs_it_once()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, segments: 1);
        host.Media.Segment = (_, _, start, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(WithAudioTrackFirst(Segment(start))) };

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(10))}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        RegularMp4 clip = RegularMp4.Read(bytes);
        Assert.Equal(["ftyp", .. Enumerable.Repeat("mdat", 10), "moov"], clip.TopLevel);
        Assert.Equal("avc1", clip.SampleEntry);
        Assert.Equal(250, clip.Sizes.Count);
        Assert.Equal(1, CountOf(bytes, "trak"));
        Assert.Single(host.Logs.Lines, line => line.Message.Contains("video track only: 1 other tracks", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Main_segments_that_are_listed_but_cannot_be_read_fall_back_to_the_sub_stream_even_when_main_was_asked_for()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, role: Wire.StreamRole.Sub);
        Func<Wire.SegmentsRequest, Wire.SegmentsReply> listSub = host.Media.Segments;
        host.Media.Segments = request => listSub(new Wire.SegmentsRequest { CameraId = request.CameraId, Role = Wire.StreamRole.Sub, FromUnixMs = request.FromUnixMs, ToUnixMs = request.ToUnixMs });
        host.Media.Segment = (_, stream, start, _) => stream == "sub"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Segment(start)) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);

        using HttpResponseMessage fallback = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(10))}");
        using HttpResponseMessage explicitMain = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(10))}&stream=main");

        Assert.Equal(HttpStatusCode.OK, fallback.StatusCode);
        Assert.EndsWith("-sub.mp4", fallback.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, explicitMain.StatusCode);
        Assert.EndsWith("-sub.mp4", explicitMain.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_listed_segment_whose_file_is_gone_fails_the_clip_before_anything_is_sent_rather_than_making_it_shorter()
    {
        // The index has the first segment and its file is not there (removed outside the recorder): a file of the other two
        // would be missing the first ten seconds without a word. No sub stream to take the whole span from.
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host);
        long gone = Noon.ToUnixTimeMilliseconds();
        host.Media.Segment = (_, _, start, _) => start == gone
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Segment(start)) };

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(30))}");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task A_listed_segment_whose_file_is_gone_falls_back_only_to_a_sub_stream_that_keeps_the_whole_span()
    {
        // Main lists three segments and the first file is gone; sub keeps only the last ten seconds: a sub clip would be shorter.
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        long first = Noon.ToUnixTimeMilliseconds();
        long subOnly = Noon.AddSeconds(20).ToUnixTimeMilliseconds();
        host.Media.Segments = request =>
        {
            var reply = new Wire.SegmentsReply();
            long[] starts = request.Role == Wire.StreamRole.Main ? [first, first + 10_000, first + 20_000] : [subOnly];
            foreach (long start in starts.Where(start => start < request.ToUnixMs && start + (SegmentSeconds * 1000) > request.FromUnixMs))
            {
                reply.Segments.Add(new Wire.Segment { StartUnixMs = start, DurationMs = SegmentSeconds * 1000, SizeBytes = 1 });
            }

            return reply;
        };
        host.Media.Segment = (_, stream, start, _) => stream == "main" && start == first
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Segment(start)) };

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(30))}");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task A_listed_segment_whose_file_is_gone_in_the_middle_cuts_the_download_off_rather_than_finishing_it_shorter()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host);
        long gone = Noon.AddSeconds(10).ToUnixTimeMilliseconds();
        host.Media.Segment = (_, _, start, _) => start == gone
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Segment(start)) };

        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(30))}");
            await response.Content.ReadAsByteArrayAsync();
        });
    }

    [Theory]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    [InlineData(false, HttpStatusCode.OK)]
    public async Task Whether_a_missing_file_is_still_listed_is_told_from_a_partial_list_too_never_as_indexing(bool stillListed, HttpStatusCode expected)
    {
        // The clip's span ends before the moment the index vouches for, so it was listed whole; the index is still filling, so
        // the one-millisecond question is answered with the flag set. A partial list lacks no row the index has.
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host);
        long gone = Noon.ToUnixTimeMilliseconds();
        Func<Wire.SegmentsRequest, Wire.SegmentsReply> list = host.Media.Segments;
        host.Media.Segments = request =>
        {
            Wire.SegmentsReply reply = list(request);
            if (request.ToUnixMs - request.FromUnixMs == 1)
            {
                reply.IndexIncomplete = true;
                if (!stillListed)
                {
                    reply.Segments.Clear();
                }
            }

            return reply;
        };
        host.Media.Segment = (_, _, start, _) => start == gone
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Segment(start)) };

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(30))}");

        Assert.Equal(expected, response.StatusCode);
        if (!response.IsSuccessStatusCode)
        {
            using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.NotEqual("urn:bullseye:problem:recordings-indexing", problem.RootElement.GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task A_segment_retention_removed_since_it_was_listed_is_passed_over_as_before()
    {
        // Its row went with its file: asked again, the media core no longer lists it, so the clip is what the box keeps.
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host);
        long removed = Noon.ToUnixTimeMilliseconds();
        bool deleted = false;
        Func<Wire.SegmentsRequest, Wire.SegmentsReply> list = host.Media.Segments;
        host.Media.Segments = request =>
        {
            Wire.SegmentsReply reply = list(request);
            if (deleted)
            {
                Wire.Segment[] kept = [.. reply.Segments.Where(segment => segment.StartUnixMs != removed)];
                reply.Segments.Clear();
                reply.Segments.Add(kept);
            }

            return reply;
        };
        host.Media.Segment = (_, _, start, _) =>
        {
            if (start == removed)
            {
                deleted = true;
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Segment(start)) };
        };

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(30))}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(Wire.StreamRole.Sub, "main")]
    [InlineData(Wire.StreamRole.Main, "sub")]
    public async Task A_quality_asked_for_that_kept_nothing_of_the_span_gives_the_one_that_was_kept(Wire.StreamRole kept, string asked)
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, role: kept);

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(10))}&stream={asked}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(kept == Wire.StreamRole.Sub, response.Content.Headers.ContentDisposition?.FileName?.Trim('"').EndsWith("-sub.mp4", StringComparison.Ordinal));
        Assert.Equal(kept == Wire.StreamRole.Sub ? "sub" : "main", Assert.Single(response.Headers.GetValues("X-Bullseye-Stream")));
    }

    [Fact]
    public async Task Main_that_covers_only_part_of_the_span_gives_way_to_sub_that_covers_it_all_and_the_header_says_sub()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        long[] starts = [.. Enumerable.Range(0, 3).Select(i => Noon.AddSeconds(i * SegmentSeconds).ToUnixTimeMilliseconds())];
        host.Media.Segments = request =>
        {
            var reply = new Wire.SegmentsReply();
            // Retention took main's first twenty seconds; sub has all thirty.
            foreach (long start in starts.Where(start => request.Role == Wire.StreamRole.Sub || start >= starts[2]))
            {
                reply.Segments.Add(new Wire.Segment { StartUnixMs = start, DurationMs = SegmentSeconds * 1000, SizeBytes = 1 });
            }

            return reply;
        };
        host.Media.Segment = (_, _, start, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Segment(start)) };

        using HttpResponseMessage asked = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(30))}&stream=main");
        using HttpResponseMessage auto = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(30))}");
        using HttpResponseMessage whole = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon.AddSeconds(20), Noon.AddSeconds(30))}&stream=main");

        Assert.Equal("sub", Assert.Single(asked.Headers.GetValues("X-Bullseye-Stream")));
        Assert.Equal("sub", Assert.Single(auto.Headers.GetValues("X-Bullseye-Stream")));
        Assert.Equal("main", Assert.Single(whole.Headers.GetValues("X-Bullseye-Stream")));
    }

    /// <summary>The init of a segment with a copy of its trak put before it, as an audio track (id 2, handler soun).</summary>
    private static byte[] WithAudioTrackFirst(byte[] segment)
    {
        int moov = IndexOf(segment, "moov", 0) - 4;
        int trak = IndexOf(segment, "trak", moov) - 4;
        int trakSize = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(trak));
        byte[] copy = segment[trak..(trak + trakSize)];
        int tkhd = IndexOf(copy, "tkhd", 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(tkhd + 4 + 4 + (copy[tkhd + 4] == 1 ? 16 : 8)), 2);
        int hdlr = IndexOf(copy, "hdlr", 0);
        System.Text.Encoding.ASCII.GetBytes("soun").CopyTo(copy, hdlr + 12);
        byte[] result = [.. segment[..trak], .. copy, .. segment[trak..]];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(moov), (uint)(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(moov)) + trakSize));
        return result;
    }

    private static int IndexOf(byte[] data, string name, int from) => data.AsSpan(from).IndexOf(System.Text.Encoding.ASCII.GetBytes(name)) + from;

    private static int CountOf(byte[] data, string name)
    {
        ReadOnlySpan<byte> needle = System.Text.Encoding.ASCII.GetBytes(name);
        int count = 0;
        for (int at = 0; at <= data.Length - needle.Length; at++)
        {
            if (data.AsSpan(at, needle.Length).SequenceEqual(needle))
            {
                count++;
            }
        }

        return count;
    }

    [Fact]
    public async Task A_media_core_that_gives_up_on_its_own_deadline_answers_503_not_500()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        host.Media.Segments = _ => throw new OperationCanceledException("The deadline passed.");

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(10))}");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task A_download_while_the_index_is_rebuilt_is_refused_as_indexing_not_cut_short_or_switched_to_sub()
    {
        // A partial list would make a file with older footage silently missing, and an empty main list would send the
        // download to the sub stream: the clip waits for the index, and says why.
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        var asked = new List<Wire.SegmentsRequest>();
        host.Media.Segments = request =>
        {
            asked.Add(request.Clone());
            return new Wire.SegmentsReply { IndexIncomplete = true };
        };

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon, Noon.AddSeconds(10))}");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("urn:bullseye:problem:recordings-indexing", problem.RootElement.GetProperty("type").GetString());
        Assert.Equal("Recordings are being indexed after a restart", problem.RootElement.GetProperty("title").GetString());
        Assert.All(asked, request => Assert.Equal(Wire.StreamRole.Main, request.Role));
    }

    [Fact]
    public async Task A_file_name_is_the_camera_and_the_start_in_the_box_zone_and_the_sub_stream_says_so()
    {
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Plus3", TimeSpan.FromHours(3), "Plus3", "Plus3");

        Assert.Equal("front-gate-2026-10-13-150005.mp4", ClipApi.FileName("Front gate", Noon.AddSeconds(5), zone, "main"));
        Assert.Equal("front-gate-2026-10-13-150005-sub.mp4", ClipApi.FileName("Front gate", Noon.AddSeconds(5), zone, "sub"));
    }

    /// <summary>A response body that counts what it is given and keeps nothing.</summary>
    private sealed class Sink : Stream
    {
        public long Bytes { get; private set; }

        public int LargestWrite { get; private set; }

        public int LastWrite { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Bytes += buffer.Length;
            LastWrite = buffer.Length;
            LargestWrite = Math.Max(LargestWrite, buffer.Length);
            return ValueTask.CompletedTask;
        }

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Write asynchronously.");

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
