using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Cases;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Mp4;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class CaseArchiveTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);

    private static long Ms(int minute) => Noon.AddMinutes(minute).ToUnixTimeMilliseconds();

    private static readonly ConcurrentDictionary<long, byte[]> Recorded = new();

    /// <summary>A one-minute segment as the recorder writes it (one fragment a second, 25 frames each).</summary>
    private static byte[] Body(long start) => Recorded.GetOrAdd(start, static at => ClipApiTests.Segment(at, seconds: 60));

    /// <summary>A media core that has a one-minute segment at every whole minute from noon, for the cameras named.</summary>
    private static void Serve(ControlHostFixture host, params string[] cameras)
    {
        host.Media.Segments = request =>
        {
            var reply = new Wire.SegmentsReply();
            if (cameras.Contains(request.CameraId))
            {
                for (int minute = 0; minute < 60; minute++)
                {
                    long start = Ms(minute);
                    if (start < request.ToUnixMs && start + 60_000 > request.FromUnixMs)
                    {
                        reply.Segments.Add(new Wire.Segment { StartUnixMs = start, DurationMs = 60_000, SizeBytes = 1 });
                    }
                }
            }

            return reply;
        };
        host.Media.Segment = (_, _, start, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body(start)) };
    }

    private static async Task<byte[]> ArchiveAsync(ControlHostFixture host, CaseRecord found, IReadOnlyList<ClipRecord> clips, int leftOut = 0, Func<string, bool>? exists = null)
    {
        using var output = new MemoryStream();
        await CaseArchiveWriter.WriteAsync(found, clips, id => id == "gate" ? "Front gate" : id, exists ?? (_ => true), host.Services.GetRequiredService<SegmentReader>(), host.Time, leftOut, output, CancellationToken.None);
        return output.ToArray();
    }

    private static async Task<(CaseRecord Case, ClipRecord[] Clips)> MakeCaseAsync(ControlHostFixture host, params (string Camera, int Start, int End, string Note)[] spans)
    {
        var store = host.Services.GetRequiredService<CaseStore>();
        CaseRecord made = store.Find(await CasesApiTests.MakeCaseAsync(host.Client))!;
        store.Update(made.Id, null, "Seen at night.", null);
        foreach ((string camera, int start, int end, string note) in spans)
        {
            store.AddClip(made.Id, camera, "main", Noon.AddMinutes(start), Noon.AddMinutes(end), note, "admin");
        }

        return (store.Find(made.Id)!, [.. store.Clips(made.Id)]);
    }

    private static string Text(ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task The_archive_holds_one_regular_mp4_per_clip_and_a_case_json_that_names_them()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate", "yard");
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("yard", 10, 11, "Later."), ("gate", 0, 2, "First, \"quoted\"."));

        byte[] bytes = await ArchiveAsync(host, found, clips);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        string[] expected =
        [
            "clips/01-gate/20261013-120000Z-main.mp4",
            "clips/02-yard/20261013-121000Z-main.mp4",
        ];
        Assert.Equal(expected.Concat(["case.json", "README.txt"]).Order(StringComparer.Ordinal), archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));

        // Each file is the clip's segments joined by copy, as the clip download makes it: its moov last, its frames as recorded.
        foreach ((string name, int minutes) in expected.Zip([2, 1]))
        {
            using Stream stream = archive.GetEntry(name)!.Open();
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            byte[] file = copy.ToArray();
            RegularMp4 mp4 = RegularMp4.Read(file);
            Assert.Equal("moov", mp4.TopLevel[^1]);
            Assert.Equal(minutes * 60 * 25, mp4.Sizes.Count);
            Assert.Equal((ulong)minutes * 60_000, mp4.MovieDuration);
            Assert.Equal(TestStreams.Slice264(idr: true).Length + 4, (int)mp4.Sizes[0]);
        }

        using JsonDocument json = JsonDocument.Parse(Text(archive, "case.json"));
        JsonElement root = json.RootElement;
        Assert.Equal(("Broken gate", "Seen at night."), (root.GetProperty("title").GetString(), root.GetProperty("summary").GetString()));
        Assert.True(Math.Abs((host.Time.GetUtcNow() - root.GetProperty("exportedAt").GetDateTimeOffset()).TotalMinutes) < 1);
        JsonElement[] listed = [.. root.GetProperty("clips").EnumerateArray()];
        Assert.Equal(["Front gate", "yard"], listed.Select(clip => clip.GetProperty("camera").GetString()));
        Assert.Equal(["main", "main"], listed.Select(clip => clip.GetProperty("stream").GetString()));
        Assert.Equal(["First, \"quoted\".", "Later."], listed.Select(clip => clip.GetProperty("note").GetString()));
        Assert.Equal(Noon, listed[0].GetProperty("start").GetDateTimeOffset());
        Assert.Equal(Noon.AddMinutes(2), listed[0].GetProperty("end").GetDateTimeOffset());
        Assert.Equal(expected[..1], listed[0].GetProperty("files").EnumerateArray().Select(file => file.GetString()));
        Assert.Equal(expected[1..], listed[1].GetProperty("files").EnumerateArray().Select(file => file.GetString()));

        string readme = Text(archive, "README.txt");
        Assert.Contains("Case: Broken gate", readme, StringComparison.Ordinal);
        Assert.Contains("Footage in a case is kept while the case is open: until you close it, remove the clip or delete the case.", readme, StringComparison.Ordinal);
        Assert.Contains("Clip 1: Front gate, main stream", readme, StringComparison.Ordinal);
        Assert.Contains("12:00:00 UTC", readme, StringComparison.Ordinal);
        Assert.Contains("(server time)", readme, StringComparison.Ordinal);
        Assert.Contains(expected[1], readme, StringComparison.Ordinal);
        Assert.DoesNotContain("No footage was found", readme, StringComparison.Ordinal);
    }

    /// <summary>A masker that sends a mark and then the copied clip, and counts its runs.</summary>
    private sealed class MarkingMasker : IClipMasker
    {
        public int Runs;

        public async Task EncodeAsync(string clipPath, string maskAddress, Stream output, CancellationToken cancellation)
        {
            Interlocked.Increment(ref Runs);
            await output.WriteAsync("MASKED"u8.ToArray(), cancellation);
            await output.WriteAsync(await File.ReadAllBytesAsync(clipPath, cancellation), cancellation);
        }
    }

    [Fact]
    public async Task A_clip_of_a_camera_with_a_privacy_mask_goes_into_the_archive_encoded_again_and_another_cameras_by_copy()
    {
        var masker = new MarkingMasker();
        await using ControlHostFixture host = await CasesApiTests.HostAsync(services: services => services.AddSingleton<IClipMasker>(masker));
        Serve(host, "gate", "yard");
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate",
            [new Bullseye.Control.Domain.Analysis.Zone("p1", "Window", Bullseye.Control.Domain.Analysis.ZoneKind.PrivacyMask,
                [new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.5)], [], null, null, "series-2")]));
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("yard", 10, 11, string.Empty), ("gate", 0, 2, string.Empty));

        using var output = new MemoryStream();
        await CaseArchiveWriter.WriteAsync(found, clips, id => id, _ => true, host.Services.GetRequiredService<SegmentReader>(), host.Time, 0, output, false, CancellationToken.None, host.Services.GetRequiredService<ClipMasking>());

        using var archive = new ZipArchive(new MemoryStream(output.ToArray()), ZipArchiveMode.Read);
        string Start(string name)
        {
            using Stream stream = archive.GetEntry(name)!.Open();
            byte[] head = new byte[6];
            stream.ReadExactly(head);
            return Encoding.ASCII.GetString(head);
        }

        Assert.Equal("MASKED", Start("clips/01-gate/20261013-120000Z-main.mp4"));
        Assert.NotEqual("MASKED", Start("clips/02-yard/20261013-121000Z-main.mp4"));
        Assert.Equal(1, masker.Runs);
    }

    [Fact]
    public async Task A_clip_without_footage_is_listed_with_no_files_and_said_so_in_the_readme()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate");
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 1, string.Empty), ("yard", 5, 6, "Nothing recorded."));

        byte[] bytes = await ArchiveAsync(host, found, clips);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        using JsonDocument json = JsonDocument.Parse(Text(archive, "case.json"));
        JsonElement[] listed = [.. json.RootElement.GetProperty("clips").EnumerateArray()];
        Assert.Single(listed[0].GetProperty("files").EnumerateArray());
        Assert.Empty(listed[1].GetProperty("files").EnumerateArray());
        string readme = Text(archive, "README.txt");
        Assert.Equal(1, readme.Split("No footage was found for this clip.").Length - 1);
        Assert.True(readme.IndexOf("Clip 2:", StringComparison.Ordinal) < readme.IndexOf("No footage was found for this clip.", StringComparison.Ordinal));
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains("yard", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_segment_that_retention_removed_after_it_was_listed_is_left_out_of_the_manifest()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate");

        // Retention deletes the file and then its row: asked again, the media core no longer lists it.
        bool removed = false;
        Func<Wire.SegmentsRequest, Wire.SegmentsReply> list = host.Media.Segments;
        host.Media.Segments = request =>
        {
            Wire.SegmentsReply reply = list(request);
            if (removed)
            {
                Wire.Segment[] kept = [.. reply.Segments.Where(segment => segment.StartUnixMs != Ms(0))];
                reply.Segments.Clear();
                reply.Segments.Add(kept);
            }

            return reply;
        };
        host.Media.Segment = (camera, _, start, _) =>
        {
            if (start == Ms(0))
            {
                removed = true;
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body(start)) };
        };
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 2, string.Empty));

        byte[] bytes = await ArchiveAsync(host, found, clips);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        using JsonDocument json = JsonDocument.Parse(Text(archive, "case.json"));
        Assert.Equal(["clips/01-gate/20261013-120100Z-main.mp4"], json.RootElement.GetProperty("clips")[0].GetProperty("files").EnumerateArray().Select(file => file.GetString()));
        Assert.Equal(3, archive.Entries.Count);
    }

    [Fact]
    public async Task A_main_clip_whose_main_footage_aged_out_is_written_from_the_sub_stream_and_says_so()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate");
        Func<Wire.SegmentsRequest, Wire.SegmentsReply> both = host.Media.Segments;
        host.Media.Segments = request => request.Role == Wire.StreamRole.Sub ? both(request) : new Wire.SegmentsReply();
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 1, string.Empty));

        byte[] bytes = await ArchiveAsync(host, found, clips);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        string[] expected = ["clips/01-gate/20261013-120000Z-sub.mp4"];
        using JsonDocument json = JsonDocument.Parse(Text(archive, "case.json"));
        JsonElement clip = json.RootElement.GetProperty("clips")[0];
        Assert.Equal(expected, clip.GetProperty("files").EnumerateArray().Select(file => file.GetString()));
        Assert.Equal("sub", clip.GetProperty("stream").GetString());
        Assert.Contains(archive.Entries, entry => entry.FullName == expected[0]);
        string readme = Text(archive, "README.txt");
        Assert.Contains("Clip 1: Front gate, sub stream", readme, StringComparison.Ordinal);
        Assert.Contains("Only standard quality is kept for this clip.", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("No footage was found", readme, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_main_clip_whose_main_segments_are_listed_but_cannot_be_read_is_written_from_the_sub_stream()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate");
        host.Media.Segment = (_, stream, start, _) => stream == "sub"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body(start)) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 1, string.Empty));

        byte[] bytes = await ArchiveAsync(host, found, clips);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.Equal(["README.txt", "case.json", "clips/01-gate/20261013-120000Z-sub.mp4"], archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        Assert.Contains("Only standard quality is kept for this clip.", Text(archive, "README.txt"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_clip_neither_stream_kept_names_no_stream_in_the_owners_or_the_shared_archive(bool forShare)
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate");
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("yard", 5, 6, string.Empty));

        using var output = new MemoryStream();
        await CaseArchiveWriter.WriteAsync(found, clips, id => id == "gate" ? "Front gate" : id, _ => true, host.Services.GetRequiredService<SegmentReader>(), host.Time, 0, output, forShare, CancellationToken.None);

        using var archive = new ZipArchive(new MemoryStream(output.ToArray()), ZipArchiveMode.Read);
        Assert.Equal(2, archive.Entries.Count);
        using JsonDocument json = JsonDocument.Parse(Text(archive, "case.json"));
        JsonElement clip = json.RootElement.GetProperty("clips")[0];
        Assert.Equal(JsonValueKind.Null, clip.GetProperty("stream").ValueKind);
        Assert.Empty(clip.GetProperty("files").EnumerateArray());
        string readme = Text(archive, "README.txt");
        Assert.Contains("Clip 1: yard\n", readme, StringComparison.Ordinal);
        Assert.Contains("No footage was found for this clip.", readme, StringComparison.Ordinal);
        Assert.DoesNotContain(" stream", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("quality is kept", readme, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clip_whose_streams_are_listed_but_neither_file_is_there_fails_the_archive_rather_than_saying_no_footage()
    {
        // The index keeps the footage and its files are gone (removed outside the recorder): "no footage was found" would be
        // an archive that is missing the clip without a word.
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate");
        host.Media.Segment = (_, _, _, _) => new HttpResponseMessage(HttpStatusCode.NotFound);
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 1, string.Empty));

        MediaUnavailableException failed = await Assert.ThrowsAsync<MediaUnavailableException>(() => ArchiveAsync(host, found, clips));

        Assert.True(failed.SegmentFileMissing);
    }

    [Fact]
    public async Task A_main_clip_whose_main_file_is_gone_is_not_written_from_a_sub_stream_that_keeps_only_part_of_it()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate");
        Func<Wire.SegmentsRequest, Wire.SegmentsReply> both = host.Media.Segments;
        host.Media.Segments = request =>
        {
            Wire.SegmentsReply reply = both(request);
            if (request.Role == Wire.StreamRole.Sub)
            {
                Wire.Segment[] late = [.. reply.Segments.Where(segment => segment.StartUnixMs >= Ms(1))];
                reply.Segments.Clear();
                reply.Segments.Add(late);
            }

            return reply;
        };
        host.Media.Segment = (_, stream, start, _) => stream == "main" && start == Ms(0)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body(start)) };
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 2, string.Empty));

        MediaUnavailableException failed = await Assert.ThrowsAsync<MediaUnavailableException>(() => ArchiveAsync(host, found, clips));

        Assert.True(failed.SegmentFileMissing);
    }

    [Fact]
    public async Task A_main_clip_whose_main_covers_only_part_of_it_is_written_from_the_sub_stream_that_covers_it_all()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate");
        Func<Wire.SegmentsRequest, Wire.SegmentsReply> both = host.Media.Segments;
        host.Media.Segments = request =>
        {
            Wire.SegmentsReply reply = both(request);
            if (request.Role == Wire.StreamRole.Main)
            {
                // Retention took main's first minute.
                Wire.Segment[] later = [.. reply.Segments.Where(segment => segment.StartUnixMs >= Ms(1))];
                reply.Segments.Clear();
                reply.Segments.AddRange(later);
            }

            return reply;
        };
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 2, string.Empty));

        byte[] bytes = await ArchiveAsync(host, found, clips);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.Contains(archive.Entries, entry => entry.FullName == "clips/01-gate/20261013-120000Z-sub.mp4");
        Assert.Contains("Only standard quality is kept for the whole clip.", Text(archive, "README.txt"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clip_over_a_change_of_the_cameras_codec_is_one_file_each_side_of_it()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate");
        host.Media.Segment = (_, _, start, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(start < Ms(2) ? Body(start) : ClipApiTests.Segment(start, seconds: 60, codec: VideoCodec.H265)),
        };
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 3, string.Empty));

        byte[] bytes = await ArchiveAsync(host, found, clips);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        string[] expected = ["clips/01-gate/20261013-120000Z-main.mp4", "clips/01-gate/20261013-120200Z-main.mp4"];
        using JsonDocument json = JsonDocument.Parse(Text(archive, "case.json"));
        Assert.Equal(expected, json.RootElement.GetProperty("clips")[0].GetProperty("files").EnumerateArray().Select(file => file.GetString()));
        string[] entries = [.. expected.Select(name =>
        {
            using var copy = new MemoryStream();
            using (Stream stream = archive.GetEntry(name)!.Open())
            {
                stream.CopyTo(copy);
            }

            RegularMp4 mp4 = RegularMp4.Read(copy.ToArray());
            return $"{mp4.SampleEntry}:{mp4.Sizes.Count}";
        })];
        Assert.Equal(["avc1:3000", "hvc1:1500"], entries);
    }

    [Fact]
    public async Task The_download_is_a_zip_with_the_headers_of_an_attachment_and_is_audited()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        Serve(host, "gate");
        string caseId = await CasesApiTests.MakeCaseAsync(host.Client, "Broken gate, \"night\" двор");
        await CasesApiTests.SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", CasesApiTests.Clip("gate", 0, 2));

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/cases/{caseId}/download");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("case-broken-gate-night.zip", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var archive = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
        Assert.Equal(3, archive.Entries.Count);
        Assert.Contains(archive.Entries, entry => entry.FullName == "clips/01-gate/20261013-120000Z-main.mp4");

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit row = Assert.Single(rows, found => found.Action == AuditActions.CaseDownloaded);
        Assert.Equal(("done", ControlHostFixture.AdminUser), (row.Outcome, row.ActorName));
        Assert.Contains("Broken gate", row.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clip_of_a_deleted_camera_is_listed_with_no_files_and_the_media_core_is_not_asked()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate");
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 1, string.Empty), ("yard", 5, 6, string.Empty));
        host.Media.Segments = request => request.CameraId == "yard" ? throw new InvalidOperationException("the media core must not be asked") : new Wire.SegmentsReply();

        byte[] bytes = await ArchiveAsync(host, found, clips, exists: id => id != "yard");

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.Contains("No footage was found for this clip.", Text(archive, "README.txt"), StringComparison.Ordinal);
        using JsonDocument json = JsonDocument.Parse(Text(archive, "case.json"));
        Assert.Equal(2, json.RootElement.GetProperty("clips").GetArrayLength());
    }

    [Fact]
    public async Task A_download_leaves_out_the_clips_of_cameras_the_caller_may_not_export_and_says_so()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate", "yard");
        (HttpClient vic, string vicId) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard"), 44);
        string caseId = await CasesApiTests.MakeCaseAsync(vic);
        await CasesApiTests.SendAsync(vic, HttpMethod.Post, $"cases/{caseId}/clips", CasesApiTests.Clip("gate", 0, 1));
        await CasesApiTests.SendAsync(vic, HttpMethod.Post, $"cases/{caseId}/clips", CasesApiTests.Clip("yard", 5, 6));
        host.Services.GetRequiredService<AccountStore>().UpdateUser(vicId, new UserChange(ViewScope: Bullseye.Control.Domain.Access.CameraScope.NoneExcept("gate")));
        (await vic.PostAsJsonAsync("api/v1/session", new { username = "vic", password = "another-long-enough-password" })).EnsureSuccessStatusCode();

        using HttpResponseMessage response = await vic.GetAsync($"api/v1/cases/{caseId}/download");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var archive = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains("yard", StringComparison.Ordinal));
        Assert.Contains(archive.Entries, entry => entry.FullName.Contains("gate", StringComparison.Ordinal));
        string readme = Text(archive, "README.txt");
        Assert.Contains("1 clips were left out: you may not export their cameras.", readme, StringComparison.Ordinal);
        using JsonDocument json = JsonDocument.Parse(Text(archive, "case.json"));
        Assert.Equal(1, json.RootElement.GetProperty("clips").GetArrayLength());
    }

    [Fact]
    public async Task A_download_the_browser_gives_up_on_is_audited_too()
    {
        var aborts = new AbortSource();
        await using ControlHostFixture host = await CasesApiTests.HostAsync(services: services => services.AddSingleton<IStartupFilter>(new AbortFilter(aborts)));
        await AuditHooksTests.StartAuditAsync(host);
        var seenCancel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Media.Segments = _ => new Wire.SegmentsReply { Segments = { new Wire.Segment { StartUnixMs = Ms(0), DurationMs = 60_000, SizeBytes = 1000 } } };
        host.Media.Segment = (_, _, _, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new HangingStream(seenCancel)) };
        string caseId = await CasesApiTests.MakeCaseAsync(host.Client);
        await CasesApiTests.SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", CasesApiTests.Clip("gate", 0, 1));

        using HttpResponseMessage response = await host.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"api/v1/cases/{caseId}/download"), HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        byte[] some = new byte[10];
        await using Stream body = await response.Content.ReadAsStreamAsync();
        Assert.True(await body.ReadAsync(some) > 0);

        // The browser goes away: the connection's abort token (which the test server cannot fire itself) is cancelled.
        await aborts.Current!.CancelAsync();

        // The handler ends once it has seen the cancel, and the response ends with it: draining the body is the wait for its audit row.
        await body.CopyToAsync(Stream.Null).WaitAsync(TimeSpan.FromSeconds(30));
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Single(rows, found => found.Action == AuditActions.CaseDownloaded);
    }

    [Fact]
    public async Task A_download_the_browser_leaves_before_the_first_byte_is_not_audited()
    {
        var aborts = new AbortSource();
        await using ControlHostFixture host = await CasesApiTests.HostAsync(services: services => services.AddSingleton<IStartupFilter>(new AbortFilter(aborts)));
        await AuditHooksTests.StartAuditAsync(host);
        string caseId = await CasesApiTests.MakeCaseAsync(host.Client);
        await CasesApiTests.SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", CasesApiTests.Clip("gate", 0, 1));

        // The browser goes away while the segments are being listed, before anything has been written.
        host.Media.Segments = _ =>
        {
            aborts.Current!.Cancel();
            throw new OperationCanceledException(aborts.Current.Token);
        };

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/cases/{caseId}/download").WaitAsync(TimeSpan.FromSeconds(30));
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);

        Assert.DoesNotContain(rows, found => found.Action == AuditActions.CaseDownloaded);
    }

    [Fact]
    public async Task The_ninth_download_at_once_of_a_session_is_turned_away()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        var seenCancel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Media.Segments = _ => new Wire.SegmentsReply { Segments = { new Wire.Segment { StartUnixMs = Ms(0), DurationMs = 60_000, SizeBytes = 1000 } } };
        host.Media.Segment = (_, _, _, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new HangingStream(seenCancel)) };
        string caseId = await CasesApiTests.MakeCaseAsync(host.Client);
        await CasesApiTests.SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", CasesApiTests.Clip("gate", 0, 1));
        using var giveUp = new CancellationTokenSource();

        // Eight downloads whose first bytes came and whose rest waits.
        List<HttpResponseMessage> open = [];
        for (int i = 0; i < RecordingRelayLimit.PerSession; i++)
        {
            open.Add(await host.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"api/v1/cases/{caseId}/download"), HttpCompletionOption.ResponseHeadersRead, giveUp.Token));
        }

        using HttpResponseMessage ninth = await host.Client.GetAsync($"api/v1/cases/{caseId}/download");
        JsonElement problem = JsonDocument.Parse(await ninth.Content.ReadAsStringAsync()).RootElement;

        Assert.All(open, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRecordings, "1"), (ninth.StatusCode, problem.GetProperty("type").GetString(), ninth.Headers.RetryAfter?.ToString()));
        await giveUp.CancelAsync();
        foreach (HttpResponseMessage response in open)
        {
            response.Dispose();
        }
    }

    private sealed class AbortSource
    {
        public CancellationTokenSource? Current { get; set; }
    }

    /// <summary>Puts a token of the test's on the download's request, as the connection's abort token, which a test server never fires.</summary>
    private sealed class AbortFilter(AbortSource source) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, following) =>
            {
                if (context.Request.Path.Value?.EndsWith("/download", StringComparison.Ordinal) == true)
                {
                    source.Current = new CancellationTokenSource();
                    context.RequestAborted = source.Current.Token;
                }

                await following(context);
            });
            next(app);
        };
    }

    /// <summary>Gives the first second of a segment (its init and one fragment) and then waits until the reader gives up.</summary>
    private sealed class HangingStream(TaskCompletionSource cancelled) : Stream
    {
        private readonly byte[] _first = ClipApiTests.Segment(Ms(0), seconds: 1);
        private int _gave;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_gave < _first.Length)
            {
                int count = Math.Min(buffer.Length, _first.Length - _gave);
                _first.AsSpan(_gave, count).CopyTo(buffer.Span);
                _gave += count;
                return count;
            }

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }

            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_recorder_that_does_not_answer_gives_a_problem_and_no_archive()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        string caseId = await CasesApiTests.MakeCaseAsync(host.Client);
        await CasesApiTests.SendAsync(host.Client, HttpMethod.Post, $"cases/{caseId}/clips", CasesApiTests.Clip("gate", 0, 2));
        host.Media.Down = true;

        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/cases/{caseId}/download");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Null(response.Content.Headers.ContentDisposition);
    }

    [Fact]
    public void The_file_name_is_ascii_lower_case_and_never_empty()
    {
        Assert.Equal("broken-gate-night", CasesApi.Slug("Broken gate, \"night\"!"));
        Assert.Equal("cafe", CasesApi.Slug("Café"));
        Assert.Equal("export", CasesApi.Slug("двор"));
        Assert.Equal("export", CasesApi.Slug("   "));
        Assert.True(CasesApi.Slug(new string('a', 500)).Length <= 60);
    }
}
