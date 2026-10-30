using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// Phase 1e, Task 7: the recording route's views (D19) over real HTTP, on segments recorded from the simulator's cam2/main
/// (H.265 with AAC 16 kHz mono). The route is the media core's own, served from the running core and its index.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class PlaybackAudioTests(ITestOutputHelper output)
{
    private static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(4);
    private static readonly byte[] TicketKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    /// <summary>Records cam2/main (with audio or without) until <paramref name="segments"/> segments have closed after the first.</summary>
    private static async Task<RecordingRun> RecordAsync(bool audio, int segments, SimulatedStream? stream = null)
    {
        RecordingRun run = RecordingRun.Start([stream ?? SimulatedStream.Cam2Main], SegmentLength, withIndex: true);
        StreamPipeline pipeline = Assert.Single(run.Core.Streams);
        pipeline.Recorder.RecordAudio = audio;
        await run.UntilAsync(_ => pipeline.Recorder.Counters.SegmentsCompleted >= segments + 1, TimeSpan.FromSeconds(60), "closed segments");
        return run;
    }

    /// <summary>The media core's video endpoints over Kestrel on a loopback port of the system's choosing, and a client with tickets for it.</summary>
    private static async Task<(WebApplication App, HttpClient Http, MediaTicketSigner Tickets)> ServeAsync(RecordingRun run)
    {
        var tickets = new MediaTicketSigner(TicketKey, TimeProvider.System);
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(run.Core).AddSingleton<ISegmentStore>(new FileSegmentStore(run.Root)).AddSingleton(tickets);
        WebApplication app = builder.Build();
        MediaEndpoints.Map(app);
        await app.StartAsync();
        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(address) }, tickets);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient http, MediaTicketSigner tickets, IndexedSegment segment, string query = "", RangeHeaderValue? range = null)
    {
        string camera = segment.Id.CameraId;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/recordings/{camera}/main/{segment.Id.StartUtc.ToUnixTimeMilliseconds()}{query}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tickets.Issue(camera, "main", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60)));
        request.Headers.Range = range;
        return await http.SendAsync(request);
    }

    /// <summary>The closed segments after the first (whose audio flag was set while it ran).</summary>
    private static List<IndexedSegment> Closed(RecordingRun run, string camera = "cam2") =>
        [.. run.Core.Index!.Segments(camera, StreamRole.Main, DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue).Where(segment => !segment.Open).Skip(1)];

    private static byte[] FileOf(RecordingRun run, IndexedSegment segment)
    {
        using Stream file = new FileSegmentStore(run.Root).OpenRead(segment.Id)!;
        byte[] bytes = new byte[segment.SizeBytes];
        file.ReadExactly(bytes);
        return bytes;
    }

    [SimulatorFact]
    public async Task The_recorded_player_s_current_requests_get_the_same_bytes_from_a_cam2_segment_without_audio()
    {
        await using RecordingRun run = await RecordAsync(audio: false, segments: 2);
        (WebApplication app, HttpClient http, MediaTicketSigner tickets) = await ServeAsync(run);
        await using (app)
        using (http)
        {
            IndexedSegment segment = Closed(run).First();
            byte[] file = FileOf(run, segment);

            // Today's player asks for the file whole, then by ranges from where it is.
            using HttpResponseMessage whole = await GetAsync(http, tickets, segment);
            using HttpResponseMessage from = await GetAsync(http, tickets, segment, range: new RangeHeaderValue(4096, null));
            using HttpResponseMessage part = await GetAsync(http, tickets, segment, range: new RangeHeaderValue(0, 1023));

            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
            Assert.Equal(file, await whole.Content.ReadAsByteArrayAsync());
            Assert.Equal(HttpStatusCode.PartialContent, from.StatusCode);
            Assert.Equal(file[4096..], await from.Content.ReadAsByteArrayAsync());
            Assert.Equal(file[..1024], await part.Content.ReadAsByteArrayAsync());
        }
    }

    [SimulatorFact]
    public async Task A_cam2_segment_with_audio_is_served_to_today_s_player_as_video_ffmpeg_reads_without_an_error()
    {
        await using RecordingRun run = await RecordAsync(audio: true, segments: 2);
        (WebApplication app, HttpClient http, MediaTicketSigner tickets) = await ServeAsync(run);
        await using (app)
        using (http)
        {
            IndexedSegment segment = Closed(run).First();
            Assert.Equal("AAC", run.Core.Index!.AudioOf(segment.Id)?.Format.Codec);
            string directory = Directory.CreateTempSubdirectory("bullseye-playback-").FullName;
            try
            {
                using HttpResponseMessage plain = await GetAsync(http, tickets, segment);
                using HttpResponseMessage pass = await GetAsync(http, tickets, segment, "?tracks=all&audio=pass");
                using HttpResponseMessage format = await GetAsync(http, tickets, segment, "?tracks=all&audio=aac@16000/1");
                string video = Path.Combine(directory, "video.mp4");
                string both = Path.Combine(directory, "both.mp4");
                await File.WriteAllBytesAsync(video, await plain.Content.ReadAsByteArrayAsync());
                byte[] passed = await pass.Content.ReadAsByteArrayAsync();
                await File.WriteAllBytesAsync(both, passed);

                // V12's failure was "trun track id unknown": the default view has the video alone, and decodes cleanly.
                Assert.Equal("hevc,video", (await ToolAsync("ffprobe", "-v", "error", "-show_entries", "stream=codec_name,codec_type", "-of", "csv=p=0", video)).Trim());
                Assert.Equal(string.Empty, (await ToolAsync("ffmpeg", "-v", "error", "-i", video, "-f", "null", "-")).Trim());

                // Both tracks: the file as recorded, and in its own format the same bytes.
                Assert.Equal(FileOf(run, segment), passed);
                Assert.Equal(passed, await format.Content.ReadAsByteArrayAsync());
                Assert.Contains("aac,audio", await ToolAsync("ffprobe", "-v", "error", "-show_entries", "stream=codec_name,codec_type", "-of", "csv=p=0", both), StringComparison.Ordinal);
                output.WriteLine($"{segment.Id.StartUtc:O}: {passed.Length} bytes recorded, {new FileInfo(video).Length} in the video-only view; {format.Headers.GetValues("Bullseye-Fragments").Single()} fragments");
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [SimulatorFact]
    public async Task A_recorded_pcma_segment_is_served_with_its_audio_in_the_target_format()
    {
        // cam1/main: H.264 with A-law, 8 kHz. Chrome plays no G.711, and asks for Opus at the camera's rate (Task 8).
        await using RecordingRun run = await RecordAsync(audio: true, segments: 2, SimulatedStream.Cam1Main);
        (WebApplication app, HttpClient http, MediaTicketSigner tickets) = await ServeAsync(run);
        await using (app)
        using (http)
        {
            IndexedSegment segment = Closed(run, "cam1").First();
            Assert.Equal("PCMA", run.Core.Index!.AudioOf(segment.Id)?.Format.Codec);
            string directory = Directory.CreateTempSubdirectory("bullseye-playback-").FullName;
            try
            {
                using HttpResponseMessage opus = await GetAsync(http, tickets, segment, "?tracks=all&audio=opus@8000/1");
                Assert.Equal(HttpStatusCode.OK, opus.StatusCode);
                string both = Path.Combine(directory, "opus.mp4");
                await File.WriteAllBytesAsync(both, await opus.Content.ReadAsByteArrayAsync());

                Assert.Equal("h264,video\nopus,audio", (await ToolAsync("ffprobe", "-v", "error", "-show_entries", "stream=codec_name,codec_type", "-of", "csv=p=0", both)).Trim().ReplaceLineEndings("\n"));
                Assert.Equal(string.Empty, (await ToolAsync("ffmpeg", "-v", "error", "-i", both, "-f", "null", "-")).Trim());
                string seconds = (await ToolAsync("ffprobe", "-v", "error", "-select_streams", "a", "-show_entries", "stream=duration", "-of", "csv=p=0", both)).Trim();
                Assert.InRange(double.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture), SegmentLength.TotalSeconds - 1, SegmentLength.TotalSeconds + 1);
                output.WriteLine($"{segment.Id.StartUtc:O}: {opus.Content.Headers.ContentLength} bytes, audio {seconds} s, {opus.Headers.GetValues("Bullseye-Fragments").Single()} fragments");
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static async Task<string> ToolAsync(string name, params string[] arguments)
    {
        var start = new ProcessStartInfo(name) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException($"{name} did not start.");
        }
        catch (Win32Exception error)
        {
            throw new InvalidOperationException($"{name} is not installed: these tests read the served files with ffmpeg and ffprobe.", error);
        }

        using (process)
        {
            Task<string> errors = process.StandardError.ReadToEndAsync();
            string text = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(process.ExitCode == 0, $"{name} failed: {await errors}");
            return text + await errors;
        }
    }
}
