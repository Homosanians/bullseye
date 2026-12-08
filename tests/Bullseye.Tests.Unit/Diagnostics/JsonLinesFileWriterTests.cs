using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Bullseye.Diagnostics;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>Log lines go to rotating files without the caller ever waiting on the disk.</summary>
public sealed class JsonLinesFileWriterTests : IDisposable
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Start = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bullseye-jsonl-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly ManualTimeProvider _time = new(Start);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task Lines_land_in_source_jsonl()
    {
        await using var writer = new JsonLinesFileWriter(_directory, "src", _time);

        writer.Enqueue("""{"m":"first"}""");
        writer.Enqueue("""{"m":"second"}""");
        writer.Flush(Settle);

        Assert.Equal(["""{"m":"first"}""", """{"m":"second"}"""], File.ReadAllLines(Live));
    }

    [Fact]
    public async Task At_the_size_limit_the_file_rotates()
    {
        await using (var writer = new JsonLinesFileWriter(_directory, "src", _time, fileBytes: 1000))
        {
            // 35 lines of 100 bytes each, newline included: 3500 bytes.
            foreach (string line in Lines(35))
            {
                writer.Enqueue(line);
            }

            writer.Flush(Settle);
        }

        string[] order = [Rotated(3), Rotated(2), Rotated(1), Live];
        foreach (string file in order)
        {
            Assert.True(File.Exists(file), $"{Path.GetFileName(file)} is missing");
            Assert.InRange(new FileInfo(file).Length, 1, 1000 + 100);
        }

        Assert.False(File.Exists(Rotated(4)));
        Assert.Equal(Lines(35), order.SelectMany(File.ReadAllLines));
    }

    [Fact]
    public async Task Rotation_keeps_at_most_the_given_files()
    {
        await using (var writer = new JsonLinesFileWriter(_directory, "src", _time, fileBytes: 1000, files: 3))
        {
            foreach (string line in Lines(100))
            {
                writer.Enqueue(line);
            }

            writer.Flush(Settle);
        }

        Assert.Equal(["src.1.jsonl", "src.2.jsonl", "src.jsonl"], Names());
    }

    [Fact]
    public void One_file_is_refused_so_rotation_never_deletes_the_live_file()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new JsonLinesFileWriter(_directory, "src", _time, files: 1));
    }

    [Fact]
    public async Task Rotation_never_touches_other_files()
    {
        var others = new Dictionary<string, byte[]>
        {
            ["other.jsonl"] = Encoding.UTF8.GetBytes("""{"m":"another source"}""" + "\n"),
            ["src.jsonl.bak"] = Encoding.UTF8.GetBytes("a backup\n"),
            ["src.x.jsonl"] = Encoding.UTF8.GetBytes("not a rotation number\n"),
            ["src.01.jsonl"] = Encoding.UTF8.GetBytes("a padded number is another name\n"),
            ["src.7.jsonl"] = Encoding.UTF8.GetBytes("beyond the files kept now\n"),
            ["notes.txt"] = Encoding.UTF8.GetBytes("notes\n"),
            [Path.Combine("crash", "src.2.jsonl")] = Encoding.UTF8.GetBytes("in a sub-folder\n"),
        };
        Directory.CreateDirectory(Path.Combine(_directory, "crash"));
        foreach ((string name, byte[] bytes) in others)
        {
            File.WriteAllBytes(Path.Combine(_directory, name), bytes);
        }

        await using (var writer = new JsonLinesFileWriter(_directory, "src", _time, fileBytes: 1000, files: 3))
        {
            foreach (string line in Lines(100))
            {
                writer.Enqueue(line);
            }

            writer.Flush(Settle);
        }

        Assert.True(File.Exists(Rotated(2)), "the writer must have rotated past the oldest kept file");
        foreach ((string name, byte[] bytes) in others)
        {
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_directory, name)));
        }

        Assert.Equal(
            ["notes.txt", "other.jsonl", "src.01.jsonl", "src.1.jsonl", "src.2.jsonl", "src.7.jsonl", "src.jsonl", "src.jsonl.bak", "src.x.jsonl"],
            Names());
    }

    [Fact]
    public async Task A_full_queue_drops_and_says_how_many()
    {
        await using var writer = new JsonLinesFileWriter(_directory, "src", _time, queueLines: 4);
        var calls = Stopwatch.StartNew();

        using (File.Open(Live, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            foreach (string line in Lines(100))
            {
                writer.Enqueue(line);
            }

            calls.Stop();
            // The writer holds at most the queue and the one line it keeps trying.
            Assert.InRange(writer.Dropped, 95, 96);
        }

        Assert.True(calls.Elapsed < TimeSpan.FromSeconds(1), $"100 enqueues took {calls.Elapsed}");
        writer.Flush(Settle);

        string[] lines = File.ReadAllLines(Live);
        Assert.Equal(100 - writer.Dropped + 1, lines.Length);
        using JsonDocument notice = JsonDocument.Parse(lines[^1]);
        JsonElement root = notice.RootElement;
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"Dropped {writer.Dropped} log lines"), root.GetProperty("m").GetString());
        Assert.Equal("WARN", root.GetProperty("l").GetString());
        Assert.Equal("Bullseye.Diagnostics", root.GetProperty("c").GetString());
        Assert.Equal("2026-01-02T03:04:05.000Z", root.GetProperty("t").GetString());
    }

    [Fact]
    public async Task A_failing_disk_never_throws_and_counts_drops()
    {
        await using var writer = new JsonLinesFileWriter(_directory, "src", _time, queueLines: 4);
        writer.Enqueue("""{"m":"before"}""");
        writer.Flush(Settle);
        Directory.Delete(_directory, recursive: true);

        foreach (string line in Lines(20))
        {
            writer.Enqueue(line);
        }

        long first = writer.Dropped;
        Assert.True(first > 0, "a full queue over a missing directory must count drops");
        foreach (string line in Lines(20))
        {
            writer.Enqueue(line);
        }

        Assert.True(writer.Dropped > first, "drops keep counting while the directory is missing");

        Directory.CreateDirectory(_directory);
        writer.Flush(Settle);
        writer.Enqueue("""{"m":"after"}""");
        writer.Flush(Settle);

        string[] lines = File.ReadAllLines(Live);
        Assert.Contains("""{"m":"after"}""", lines);
        Assert.Contains(lines, line => line.Contains(string.Create(CultureInfo.InvariantCulture, $"Dropped {writer.Dropped} log lines"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rotation_that_cannot_finish_deletes_nothing_however_often_it_is_tried()
    {
        // A folder holding the name src.1.jsonl makes the live file's rename fail on every OS.
        Directory.CreateDirectory(Rotated(1));
        byte[] second = Encoding.UTF8.GetBytes("kept history two\n");
        byte[] third = Encoding.UTF8.GetBytes("kept history three\n");
        File.WriteAllBytes(Rotated(2), second);
        File.WriteAllBytes(Rotated(3), third);

        await using (var writer = new JsonLinesFileWriter(_directory, "src", _time, fileBytes: 1000, files: 5))
        {
            // 100 lines of 100 bytes: rotation is due, and tried again, many times over.
            foreach (string line in Lines(100))
            {
                writer.Enqueue(line);
            }

            writer.Flush(Settle);
        }

        byte[][] rotated = [.. Directory.GetFiles(_directory, "src.*.jsonl").Select(File.ReadAllBytes)];
        Assert.Contains(rotated, bytes => bytes.AsSpan().SequenceEqual(second));
        Assert.Contains(rotated, bytes => bytes.AsSpan().SequenceEqual(third));
        Assert.True(Directory.Exists(Rotated(1)), "the folder in the way is left alone");
        Assert.Equal(Lines(100), File.ReadAllLines(Live));
    }

    [Fact]
    public async Task A_failure_that_is_not_the_disk_never_stops_the_writer()
    {
        // The clock is read only for the dropped-lines line, so a throwing clock fails exactly that write.
        var writer = new JsonLinesFileWriter(_directory, "src", new BrokenClock(), queueLines: 4);
        using (File.Open(Live, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            foreach (string line in Lines(20))
            {
                writer.Enqueue(line);
            }
        }

        writer.Flush(Settle);
        writer.Enqueue("""{"m":"after"}""");
        writer.Flush(Settle);

        Assert.Contains("""{"m":"after"}""", File.ReadAllLines(Live));
        Exception? thrown = await Record.ExceptionAsync(() => writer.DisposeAsync().AsTask());
        Assert.Null(thrown);
    }

    private string Live => Path.Combine(_directory, "src.jsonl");

    private string Rotated(int n) => Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"src.{n}.jsonl"));

    private string[] Names() => [.. Directory.GetFiles(_directory).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

    /// <summary>Lines of 99 characters, so each is 100 bytes on disk with its newline.</summary>
    private static string[] Lines(int count) =>
        [.. Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $$"""{"m":"line {{i:D3}}"}""").PadRight(99, ' '))];

    private sealed class BrokenClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException("clock broken for the test");
    }
}
