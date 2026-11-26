using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The logs database and what stands on it, on a temporary directory and a clock the test moves: no host,
/// no sockets. A test that needs the control side builds the rest from <see cref="Directory"/>.
/// </summary>
internal sealed class LogsHarness : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 10, 24, 8, 0, 0, TimeSpan.Zero);

    private readonly Meter _meter = new("Bullseye.Control");

    public LogsHarness(DateTimeOffset? start = null)
    {
        Directory = new TempDirectory();
        Time = new ManualTimeProvider(start ?? Start);
        Logs = new CapturedLogs();
        Loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        Database = LogDatabase.Open(System.IO.Path.Combine(Directory.Path, LogDatabase.FileName), Time, Loggers.CreateLogger("test"));
        Events = new EventStore(Database, Time);
        Audit = new AuditStore(Database);
        Bus = new EventBus(Loggers, _meter);
        Open = new OpenEvents(Events, Bus, Time, Loggers);
    }

    public TempDirectory Directory { get; }

    public ManualTimeProvider Time { get; }

    public CapturedLogs Logs { get; }

    public ILoggerFactory Loggers { get; }

    public LogDatabase Database { get; }

    public EventStore Events { get; }

    public AuditStore Audit { get; }

    public EventBus Bus { get; }

    public OpenEvents Open { get; }

    public Meter Meter => _meter;

    /// <summary>An event that has ended, for the store tests.</summary>
    public static BoxEvent Event(string id, DateTimeOffset start, DateTimeOffset? end = null, string? camera = null, string kind = SystemEventKinds.CameraOffline, string source = EventSources.System) =>
        new(id, source, kind, camera, EventSeverity.Warning, start, end, "A message.", new Dictionary<string, string> { ["key"] = "camera" });

    /// <summary>
    /// Writes an object with every column (zones, box path, best frame, model), in the review item <paramref name="row"/> names, where the
    /// store would choose one of its own.
    /// </summary>
    public static void PutObject(LogDatabase database, ObjectStore objects, ObjectRow row)
    {
        Assert.NotNull(objects.UpsertDetector(row));
        database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE objects SET review_item_id = $item WHERE id = $id;";
            command.Parameters.AddWithValue("$item", (object?)row.ReviewItemId ?? DBNull.Value);
            command.Parameters.AddWithValue("$id", row.Id);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>Every row of <paramref name="table"/>, keyed by its first column, with each column as the database holds it.</summary>
    public Dictionary<string, string> Rows(string table)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM {table};";
        using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var values = new object[reader.FieldCount];
            reader.GetValues(values);
            rows[(string)values[0]] = string.Join("|", values.Select(value => value switch
            {
                DBNull => "null",
                byte[] bytes => Convert.ToHexString(bytes),
                IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                _ => value.ToString(),
            }));
        }

        return rows;
    }

    /// <summary>One column of one row, by the column's name, so a column added later does not move what a test reads.</summary>
    public object? Column(string table, string id, string column)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // A test's own table and column names.
        command.CommandText = $"SELECT {column} FROM {table} WHERE id = $id;";
#pragma warning restore CA2100
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is { } value and not DBNull ? value : null;
    }

    public void Dispose()
    {
        Bus.Dispose();
        Database.Dispose();
        Loggers.Dispose();
        _meter.Dispose();
        Directory.Dispose();
    }
}
