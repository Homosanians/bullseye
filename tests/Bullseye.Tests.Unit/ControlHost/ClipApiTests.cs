using System.Globalization;
using System.Net;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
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
    private static byte[] Segment(long startMs)
    {
        long origin = MediaTime.FromUtc(DateTimeOffset.FromUnixTimeMilliseconds(startMs)).Ticks;
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(VideoCodec.H264, Keyframe264()));
        using var file = new MemoryStream();
        file.Write(writer.CreateInitSegment().Span);
        for (int second = 0; second < SegmentSeconds; second++)
        {
            List<AccessUnit> units = [.. Enumerable.Range(0, 25).Select(i => new AccessUnit(new MediaTime(origin + ((((long)second * 25) + i) * Frame)), i == 0, i == 0 ? Keyframe264() : Delta264()))];
            file.Write(writer.WriteFragment(units, new MediaTime(origin + ((long)(second + 1) * 25 * Frame))).Span);
        }

        return file.ToArray();
    }

    /// <summary>A media core with three ten-second segments of the main stream of gate from noon, and none of sub.</summary>
    private static void Serve(ControlHostFixture host, int segments = 3)
    {
        long[] starts = [.. Enumerable.Range(0, segments).Select(i => Noon.AddSeconds(i * SegmentSeconds).ToUnixTimeMilliseconds())];
        host.Media.Segments = request =>
        {
            var reply = new Wire.SegmentsReply();
            if (request.CameraId == "gate" && request.Role == Wire.StreamRole.Main)
            {
                foreach (long start in starts.Where(start => start < request.ToUnixMs && start + (SegmentSeconds * 1000) > request.FromUnixMs))
                {
                    reply.Segments.Add(new Wire.Segment { StartUnixMs = start, DurationMs = SegmentSeconds * 1000, SizeBytes = 1 });
                }
            }

            return reply;
        };
        host.Media.Segment = (_, _, start, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Segment(start)) };
    }

    private static string Query(DateTimeOffset from, DateTimeOffset to) =>
        $"from={Uri.EscapeDataString(from.ToString("O", CultureInfo.InvariantCulture))}&to={Uri.EscapeDataString(to.ToString("O", CultureInfo.InvariantCulture))}";

    [Fact]
    public async Task A_clip_joins_the_fragments_of_the_span_from_several_segments_into_one_mp4_on_one_timeline()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        Serve(host);

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon.AddSeconds(5.5), Noon.AddSeconds(24.5))}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("video/mp4", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        string name = host.Services.GetRequiredService<CameraStore>().Find("gate")!.Name;
        Assert.Equal(ClipApi.FileName(name, Noon.AddSeconds(5.5), host.Time.LocalTimeZone), response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.EndsWith(".mp4", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'), StringComparison.Ordinal);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();

        // The fragment that holds `from` (5 s) to the last that starts before `to` (24 s): twenty seconds, one timeline from 0.
        FragmentScan scan = FragmentReader.Read(new MemoryStream(bytes));
        Assert.False(scan.Truncated);
        Assert.Equal(90_000u, scan.Timescales[1]);
        Assert.Equal(20, scan.Fragments.Count);
        Assert.Equal(Enumerable.Range(0, 20).Select(i => (long)i * 90_000), scan.Fragments.Select(fragment => fragment.BaseDecodeTime));
        Assert.Equal(20L * 90_000, scan.Fragments.Sum(fragment => fragment.Duration));

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit row = Assert.Single(rows, found => found.Action == AuditActions.ClipDownloaded);
        Assert.Equal(("done", ControlHostFixture.AdminUser), (row.Outcome, row.ActorName));
        Assert.Contains("downloaded a clip of", row.Description, StringComparison.Ordinal);
    }

    [MediaToolsFact]
    public async Task Ffprobe_reads_a_downloaded_clip_and_its_duration()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host);
        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/clip?{Query(Noon.AddSeconds(5.5), Noon.AddSeconds(24.5))}");
        string directory = Directory.CreateTempSubdirectory("bullseye-clip-").FullName;
        try
        {
            string file = Path.Combine(directory, "clip.mp4");
            await File.WriteAllBytesAsync(file, await response.Content.ReadAsByteArrayAsync());

            (int exitCode, string output, string errors) = MediaTools.Run("ffprobe", "-v", "error", "-show_entries", "format=duration:stream=codec_name", "-of", "default=nw=1", file);

            Assert.True(exitCode == 0, errors);
            Assert.Contains("codec_name=h264", output, StringComparison.Ordinal);
            string duration = output.Split('\n').Select(line => line.Trim()).First(line => line.StartsWith("duration=", StringComparison.Ordinal))["duration=".Length..];
            Assert.InRange(double.Parse(duration, CultureInfo.InvariantCulture), 19.9, 20.1);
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

        FragmentScan scan = FragmentReader.Read(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        Assert.False(scan.Truncated);
        Assert.Equal(9, scan.Fragments.Count);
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
    public async Task A_file_name_is_the_camera_and_the_start_in_the_box_zone()
    {
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Plus3", TimeSpan.FromHours(3), "Plus3", "Plus3");

        Assert.Equal("front-gate-2026-10-13-150005.mp4", ClipApi.FileName("Front gate", Noon.AddSeconds(5), zone));
    }
}
