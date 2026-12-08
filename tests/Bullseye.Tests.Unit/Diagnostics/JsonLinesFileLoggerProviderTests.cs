using System.Globalization;
using System.Text.Json;
using Bullseye.Diagnostics;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>Log lines become JSON lines in a file, filtered by the same rules as the console.</summary>
public sealed partial class JsonLinesFileLoggerProviderTests : IDisposable
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Now = new(2026, 10, 12, 8, 0, 0, 250, TimeSpan.Zero);
    private const string Category = "Bullseye.Test";

    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bullseye-jsonl-provider-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly LogRuleSource _rules = new(new LogRuleSet(LogLevel.Information));
    private readonly JsonLinesFileWriter _writer;
    private readonly ILogger _logger;

    public JsonLinesFileLoggerProviderTests()
    {
        var time = new ManualTimeProvider(Now);
        _writer = new JsonLinesFileWriter(_directory, "test", time);
        _logger = new JsonLinesFileLoggerProvider(_rules, _writer, time).CreateLogger(Category);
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

    private string Written()
    {
        _writer.Flush(Settle);
        string path = Path.Combine(_directory, "test.jsonl");
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private JsonElement OnlyLine()
    {
        string[] lines = Written().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Single(lines);
        return JsonDocument.Parse(lines[0]).RootElement;
    }

    [Fact]
    public void A_line_is_one_json_object_with_every_field()
    {
        using (_logger.BeginScope(new Dictionary<string, object?> { ["Camera"] = "cam-a", ["Stream"] = "main" }))
        {
            Log.SessionEnded(_logger, "Timeout", 12);
        }

        JsonElement line = OnlyLine();
        Assert.Equal("2026-10-12T08:00:00.250Z", line.GetProperty("t").GetString());
        Assert.Equal(Now, DateTimeOffset.Parse(line.GetProperty("t").GetString()!, CultureInfo.InvariantCulture));
        Assert.Equal("WARN", line.GetProperty("l").GetString());
        Assert.Equal(Category, line.GetProperty("c").GetString());
        Assert.Equal(7, line.GetProperty("e").GetInt32());
        Assert.Equal("Session ended: {Reason} after {Seconds} s", line.GetProperty("mt").GetString());
        Assert.Equal("Session ended: Timeout after 12 s", line.GetProperty("m").GetString());
        JsonElement p = line.GetProperty("p");
        Assert.Equal(JsonValueKind.Number, p.GetProperty("Seconds").ValueKind);
        Assert.Equal(12, p.GetProperty("Seconds").GetInt32());
        Assert.Equal("Timeout", p.GetProperty("Reason").GetString());
        Assert.Equal("cam-a", p.GetProperty("Camera").GetString());
        Assert.Equal("main", p.GetProperty("Stream").GetString());
        Assert.False(line.TryGetProperty("x", out _));
    }

    [Fact]
    public void An_event_id_of_zero_is_left_out()
    {
        _logger.Log(LogLevel.Information, default, "Started", null, static (state, _) => state);

        Assert.False(OnlyLine().TryGetProperty("e", out _));
    }

    [Fact]
    public void The_same_rules_as_the_console_apply()
    {
        Log.CameraDebug(_logger, "cam-a");
        Assert.Equal(string.Empty, Written());

        _rules.Current = new LogRuleSet(LogLevel.Information, [new LogRule(LogLevel.Debug, AttributeName: "Camera", AttributeValue: "cam-a")]);
        Log.CameraDebug(_logger, "cam-b");
        using (_logger.BeginScope(new Dictionary<string, object?> { ["Camera"] = "cam-a" }))
        {
            Log.Shown(_logger);
        }

        JsonElement line = OnlyLine();
        Assert.Equal("DBUG", line.GetProperty("l").GetString());
        Assert.Equal("shown", line.GetProperty("m").GetString());
    }

    [Fact]
    public void Newlines_and_quotes_stay_inside_one_line()
    {
        InvalidOperationException error = Thrown();
        Assert.Contains('\n', error.ToString());

        Log.TwoLines(_logger, error);

        // Format gives the line without a newline; the writer adds exactly one, so the file holds one.
        string text = Written();
        Assert.Equal(1, text.Count(c => c == '\n'));
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        JsonElement line = JsonDocument.Parse(text).RootElement;
        Assert.Equal("first \"line\"\nsecond line", line.GetProperty("m").GetString());
    }

    [Fact]
    public void Format_returns_the_line_without_a_newline()
    {
        var line = new LogLine(Now, LogLevel.Information, Category, default, null, "a\nb", new Dictionary<string, object?>(), Thrown());

        Assert.DoesNotContain('\n', JsonLinesFileLoggerProvider.Format(line));
    }

    [Fact]
    public void An_exception_gives_its_type_and_text()
    {
        InvalidOperationException error = Thrown();

        Log.Failed(_logger, error);

        JsonElement x = OnlyLine().GetProperty("x");
        Assert.Equal(typeof(InvalidOperationException).FullName, x.GetProperty("type").GetString());
        Assert.Equal(error.ToString(), x.GetProperty("text").GetString());
    }

    [Fact]
    public void Numbers_and_booleans_keep_their_kind_and_the_rest_become_strings()
    {
        Log.Kinds(_logger, 5_000_000_000L, 1.5, 2.25m, true, LogLevel.Warning, double.NaN);

        JsonElement p = OnlyLine().GetProperty("p");
        Assert.Equal(5_000_000_000L, p.GetProperty("Count").GetInt64());
        Assert.Equal(1.5, p.GetProperty("Ratio").GetDouble());
        Assert.Equal(2.25m, p.GetProperty("Price").GetDecimal());
        Assert.Equal(JsonValueKind.True, p.GetProperty("Flag").ValueKind);
        Assert.Equal("Warning", p.GetProperty("Kind").GetString());
        Assert.Equal("NaN", p.GetProperty("NotANumber").GetString());
    }

    [Fact]
    public void A_value_that_throws_on_ToString_becomes_error_and_the_line_is_still_written()
    {
        var bad = new Throws();
        using (_logger.BeginScope(new Dictionary<string, object?> { ["Camera"] = bad }))
        {
            Log.Bad(_logger, bad);
        }

        JsonElement line = OnlyLine();
        Assert.Equal("<error>", line.GetProperty("m").GetString());
        Assert.Equal("<error>", line.GetProperty("p").GetProperty("Bad").GetString());
        Assert.Equal("<error>", line.GetProperty("p").GetProperty("Camera").GetString());
    }

    [Fact]
    public void A_formatter_that_throws_never_reaches_the_caller()
    {
        _logger.Log(LogLevel.Information, default, "state", null, (_, _) => throw new FormatException("bad"));

        Assert.Equal("<error>", OnlyLine().GetProperty("m").GetString());
    }

    private static InvalidOperationException Thrown()
    {
        try
        {
            throw new InvalidOperationException("stream \"main\" lost");
        }
        catch (InvalidOperationException e)
        {
            return e;
        }
    }

    private sealed class Throws
    {
        public override string ToString() => throw new InvalidOperationException("no text");
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Session ended: {Reason} after {Seconds} s")]
        public static partial void SessionEnded(ILogger logger, string reason, int seconds);

        [LoggerMessage(Level = LogLevel.Debug, Message = "camera {Camera}")]
        public static partial void CameraDebug(ILogger logger, string camera);

        [LoggerMessage(Level = LogLevel.Debug, Message = "shown")]
        public static partial void Shown(ILogger logger);

        [LoggerMessage(Level = LogLevel.Error, Message = "first \"line\"\nsecond line")]
        public static partial void TwoLines(ILogger logger, Exception error);

        [LoggerMessage(Level = LogLevel.Error, Message = "failed")]
        public static partial void Failed(ILogger logger, Exception error);

        [LoggerMessage(Level = LogLevel.Information, Message = "{Count} {Ratio} {Price} {Flag} {Kind} {NotANumber}")]
        public static partial void Kinds(ILogger logger, long count, double ratio, decimal price, bool flag, LogLevel kind, double notANumber);

        [LoggerMessage(Level = LogLevel.Information, Message = "value {Bad}")]
        public static partial void Bad(ILogger logger, Throws bad);
    }
}
