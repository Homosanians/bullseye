using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Cases;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class CaseArchiveTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);

    private static long Ms(int minute) => Noon.AddMinutes(minute).ToUnixTimeMilliseconds();

    private static byte[] Body(string camera, long start) => Encoding.UTF8.GetBytes($"MP4:{camera}:{start}");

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
                        reply.Segments.Add(new Wire.Segment { StartUnixMs = start, DurationMs = 60_000, SizeBytes = Body(request.CameraId, start).Length });
                    }
                }
            }

            return reply;
        };
        host.Media.Segment = (camera, _, start, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body(camera, start)) };
    }

    private static async Task<byte[]> ArchiveAsync(ControlHostFixture host, CaseRecord found, IReadOnlyList<ClipRecord> clips)
    {
        using var output = new MemoryStream();
        await CaseArchiveWriter.WriteAsync(found, clips, id => id == "gate" ? "Front gate" : id, host.Services.GetRequiredService<SegmentReader>(), host.Time, output, CancellationToken.None);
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
    public async Task The_archive_holds_the_segments_overlapping_each_clip_and_a_case_json_that_names_them()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        Serve(host, "gate", "yard");
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("yard", 10, 11, "Later."), ("gate", 0, 2, "First, \"quoted\"."));

        byte[] bytes = await ArchiveAsync(host, found, clips);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        string[] expected =
        [
            "clips/01-gate/20261013-120000Z-main.mp4",
            "clips/01-gate/20261013-120100Z-main.mp4",
            "clips/02-yard/20261013-121000Z-main.mp4",
        ];
        Assert.Equal(expected.Concat(["case.json", "README.txt"]).Order(StringComparer.Ordinal), archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));

        // The files are the segments as the media core gave them: nothing is remuxed.
        foreach (string name in expected)
        {
            using Stream stream = archive.GetEntry(name)!.Open();
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            string camera = name.Contains("gate", StringComparison.Ordinal) ? "gate" : "yard";
            long start = DateTimeOffset.ParseExact(name.Split('/')[2][..15], "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds();
            Assert.Equal(Body(camera, start), copy.ToArray());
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
        Assert.Equal(expected[..2], listed[0].GetProperty("files").EnumerateArray().Select(file => file.GetString()));
        Assert.Equal(expected[2..], listed[1].GetProperty("files").EnumerateArray().Select(file => file.GetString()));

        string readme = Text(archive, "README.txt");
        Assert.Contains("Case: Broken gate", readme, StringComparison.Ordinal);
        Assert.Contains("Footage in a case is kept until you remove it from the case or delete the case.", readme, StringComparison.Ordinal);
        Assert.Contains("Clip 1: Front gate, main stream", readme, StringComparison.Ordinal);
        Assert.Contains("12:00:00 UTC", readme, StringComparison.Ordinal);
        Assert.Contains("(box time)", readme, StringComparison.Ordinal);
        Assert.Contains(expected[2], readme, StringComparison.Ordinal);
        Assert.DoesNotContain("No footage was found", readme, StringComparison.Ordinal);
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
        host.Media.Segment = (camera, _, start, _) => start == Ms(0)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body(camera, start)) };
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 2, string.Empty));

        byte[] bytes = await ArchiveAsync(host, found, clips);

        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        using JsonDocument json = JsonDocument.Parse(Text(archive, "case.json"));
        Assert.Equal(["clips/01-gate/20261013-120100Z-main.mp4"], json.RootElement.GetProperty("clips")[0].GetProperty("files").EnumerateArray().Select(file => file.GetString()));
        Assert.Equal(3, archive.Entries.Count);
    }

    [Fact]
    public async Task The_archive_is_streamed_without_holding_a_segment_in_memory()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        const long Size = 300L << 20;
        var body = new GeneratedStream(Size);
        host.Media.Segments = _ => new Wire.SegmentsReply { Segments = { new Wire.Segment { StartUnixMs = Ms(0), DurationMs = 60_000, SizeBytes = Size } } };
        host.Media.Segment = (_, _, _, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
        (CaseRecord found, ClipRecord[] clips) = await MakeCaseAsync(host, ("gate", 0, 1, string.Empty));
        var sink = new CountingSink(() => body.Position);
        SegmentReader reader = host.Services.GetRequiredService<SegmentReader>();

        await CaseArchiveWriter.WriteAsync(found, clips, id => id, reader, host.Time, sink, CancellationToken.None);

        Assert.True(sink.Bytes > Size, "the whole segment went through");
        Assert.True(body.LargestRead <= CaseArchiveWriter.BufferSize, $"a read of {body.LargestRead} bytes is more than the one buffer");
        Assert.True(sink.LargestWrite <= CaseArchiveWriter.BufferSize, $"a write of {sink.LargestWrite} bytes is more than the one buffer");

        // What was read from the media core is never far ahead of what was written to the response: nothing is gathered first.
        Assert.True(sink.LargestLead <= 2 * CaseArchiveWriter.BufferSize, $"the segment was read {sink.LargestLead} bytes ahead of the response");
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
        Assert.Equal(4, archive.Entries.Count);
        Assert.Contains(archive.Entries, entry => entry.FullName == "clips/01-gate/20261013-120000Z-main.mp4");

        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit row = Assert.Single(rows, found => found.Action == AuditActions.CaseDownloaded);
        Assert.Equal(("done", ControlHostFixture.AdminUser), (row.Outcome, row.ActorName));
        Assert.Contains("Broken gate", row.Description, StringComparison.Ordinal);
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

    /// <summary>Bytes made as they are read: nothing is held.</summary>
    private sealed class GeneratedStream(long length) : Stream
    {
        private long _read;

        public int LargestRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            LargestRead = Math.Max(LargestRead, buffer.Length);
            int count = (int)Math.Min(buffer.Length, length - _read);
            buffer.Span[..count].Fill(0x5A);
            _read += count;
            return ValueTask.FromResult(count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Read asynchronously.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CountingSink(Func<long> read) : Stream
    {
        public long Bytes { get; private set; }

        public int LargestWrite { get; private set; }

        /// <summary>The most the source had been read past what was written, seen at a write.</summary>
        public long LargestLead { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => Bytes;

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Bytes += buffer.Length;
            LargestWrite = Math.Max(LargestWrite, buffer.Length);
            LargestLead = Math.Max(LargestLead, read() - Bytes);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() => throw new NotSupportedException();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
