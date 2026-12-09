using System.Text.Json;
using Bullseye.Diagnostics;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>A process that ends on an exception nothing caught leaves its last line in its file.</summary>
public sealed class UnhandledExceptionLogTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 8, 0, 0, TimeSpan.Zero);
    private const string Category = "Bullseye.Test.Host";

    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bullseye-last-words-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly JsonLinesFileWriter _writer;
    private readonly ILogger _logger;

    public UnhandledExceptionLogTests()
    {
        var time = new ManualTimeProvider(Now);
        _writer = new JsonLinesFileWriter(_directory, "test", time);
        _logger = new JsonLinesFileLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Information)), _writer, time).CreateLogger(Category);
    }

    // xUnit 2 disposes a test class only through IDisposable.
    public void Dispose()
    {
        _writer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    // Read at once, with no flush of the test's own: the process is gone right after the handler returns.
    private JsonElement OnlyLine()
    {
        string path = Path.Combine(_directory, "test.jsonl");
        Assert.True(File.Exists(path), "no file was written");
        string[] lines = File.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines);
        return JsonDocument.Parse(lines[0]).RootElement;
    }

    [Fact]
    public void The_last_words_reach_the_file()
    {
        UnhandledExceptionLog.Write(_logger, _writer, new InvalidOperationException("the segment writer lost its volume"));

        JsonElement line = OnlyLine();
        Assert.Equal("CRIT", line.GetProperty("l").GetString());
        Assert.Equal(Category, line.GetProperty("c").GetString());
        JsonElement exception = line.GetProperty("x");
        Assert.Equal(typeof(InvalidOperationException).FullName, exception.GetProperty("type").GetString());
        Assert.Contains("the segment writer lost its volume", exception.GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_thrown_object_that_is_no_exception_is_still_said_by_its_type()
    {
        UnhandledExceptionLog.Write(_logger, _writer, 42);

        JsonElement line = OnlyLine();
        Assert.Equal("CRIT", line.GetProperty("l").GetString());
        Assert.Contains("System.Int32", line.GetProperty("m").GetString(), StringComparison.Ordinal);
        Assert.False(line.TryGetProperty("x", out _));
    }
}
