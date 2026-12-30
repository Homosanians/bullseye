using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>The filters table: the 100 private filters limit, names, places, and the reader's scope on a public filter.</summary>
public sealed class FilterStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly ControlDatabase _database;
    private readonly FilterStore _filters;

    public FilterStoreTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _filters = new FilterStore(_database, _time);
        Execute("INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('usera', 'usera', 'usera', 'x', 'viewer', 0), ('userb', 'userb', 'userb', 'x', 'viewer', 0);");
    }

    public void Dispose()
    {
        _database.Dispose();
        _directory.Dispose();
    }

    private static FilterConditions People => new([new LabelCondition(Pick.Only("person"), null)]);

    [Fact]
    public void A_modules_filter_is_never_private_nor_a_built_in()
    {
        void Insert(Filter filter) => _database.Write((connection, transaction) =>
        {
            FilterStore.Insert(connection, transaction, filter);
            return 0;
        });
        var made = new Filter("f-list", "Staff", null, FilterVisibility.Public, null, People, 1, null, Now, Now) { Module = "demo" };

        Assert.Throws<ArgumentException>(() => Insert(made with { OwnerUserId = "usera", Visibility = FilterVisibility.Private }));
        Assert.Throws<ArgumentException>(() => Insert(made with { BuiltIn = "system:demo" }));
        Insert(made);

        Assert.Equal("demo", _filters.Find("f-list")!.Module);
    }

    [Fact]
    public void The_101st_private_filter_is_refused_with_the_count()
    {
        for (int n = 0; n < FilterLimits.MaxPrivatePerUser; n++)
        {
            Assert.Equal(FilterRefusal.None, _filters.AddPrivate("usera", $"Mine {n}", People).Refusal);
        }

        (Filter? refused, FilterRefusal refusal, int count) = _filters.AddPrivate("usera", "One more", People);

        Assert.Null(refused);
        Assert.Equal((FilterRefusal.TooMany, 100), (refusal, count));
        Assert.Equal(100, _filters.PrivateCount("usera"));

        // The limit is per user, and the database keeps it whoever writes.
        Assert.Equal(FilterRefusal.None, _filters.AddPrivate("userb", "Mine 0", People).Refusal);
        SqliteException raw = Assert.Throws<SqliteException>(() => _database.Write((connection, transaction) =>
        {
            FilterStore.Insert(connection, transaction, new Filter("f-raw", "Raw", "usera", FilterVisibility.Private, null, People, 1, "usera", Now, Now));
            return 0;
        }));
        Assert.Contains("At most 100 private filters", raw.Message, StringComparison.Ordinal);

        // Public filters do not count.
        _database.Write((connection, transaction) =>
        {
            FilterStore.Insert(connection, transaction, new Filter("f-public", "Shared", null, FilterVisibility.Public, null, People, 1, "usera", Now, Now));
            return 0;
        });
    }

    [Fact]
    public void A_private_name_is_unique_per_owner_whatever_the_case_and_a_built_in_name_is_free()
    {
        Assert.Equal(FilterRefusal.None, _filters.AddPrivate("usera", "Cars", People).Refusal);
        Assert.Equal(FilterRefusal.NameTaken, _filters.AddPrivate("usera", "CARS", People).Refusal);
        Assert.Equal(FilterRefusal.None, _filters.AddPrivate("userb", "cars", People).Refusal);
        Assert.Equal(FilterRefusal.None, _filters.AddPrivate("usera", "Detections", People).Refusal);
    }

    [Fact]
    public void A_new_private_filter_is_placed_last_for_its_owner_only()
    {
        Filter mine = _filters.AddPrivate("usera", "Mine", People).Filter!;

        Assert.Equal(new FilterPlace(mine.Id, 2, false, false), _filters.Places("usera")[^1]);
        Assert.Equal((1, "usera", "usera"), (mine.Revision, mine.OwnerUserId, mine.CreatedBy));
        Assert.DoesNotContain(_filters.Usable("userb"), filter => filter.Id == mine.Id);

        SqliteException refused = Assert.Throws<SqliteException>(() => _database.Write((connection, transaction) => FilterStore.Place(connection, transaction, "userb", mine.Id)));
        Assert.Contains("placed by its owner only", refused.Message, StringComparison.Ordinal);

        // Nor moved to someone else.
        SqliteException moved = Assert.Throws<SqliteException>(() => Execute($"UPDATE filter_places SET user_id = 'userb' WHERE filter_id = '{mine.Id}';"));
        Assert.Contains("placed by its owner only", moved.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_user_gets_places_for_the_built_ins_and_the_public_filters()
    {
        _database.Write((connection, transaction) =>
        {
            FilterStore.Insert(connection, transaction, new Filter("f-public", "Shared", null, FilterVisibility.Public, null, People, 1, "usera", Now, Now));
            return 0;
        });
        Filter annas = _filters.AddPrivate("usera", "Mine", People).Filter!;

        Execute("INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('userd', 'userd', 'userd', 'x', 'viewer', 0);");

        Assert.Equal([BuiltInFilters.AllEventsId, BuiltInFilters.DetectionsId, "f-public"], _filters.Places("userd").Select(place => place.FilterId));
        Assert.Equal([0, 1, 2], _filters.Places("userd").Select(place => place.Position));
        Assert.DoesNotContain(_filters.Places("userd"), place => place.FilterId == annas.Id);
    }

    [Fact]
    public void A_public_filter_answers_only_the_cameras_in_the_reader_s_scope()
    {
        using LogDatabase log = LogDatabase.Open(Path.Combine(_directory.Path, "log.sqlite"), _time, NullLogger.Instance);
        log.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO events (id, source, kind, camera_id, severity, start_ms, message, updated_ms) VALUES
                    ('e1', 'server_analytics', 'person', 'door', 'info', 1, 'm', 1),
                    ('e2', 'server_analytics', 'person', 'yard', 'info', 2, 'm', 2),
                    ('e3', 'server_analytics', 'person', 'gate', 'info', 3, 'm', 3),
                    ('e4', 'system', 'storage_problem', NULL, 'warning', 4, 'm', 4),
                    ('e5', 'system', 'bullseye_offline', NULL, 'warning', 5, 'm', 5);
                """;
            return command.ExecuteNonQuery();
        });
        var query = new FilterQuery(log);
        var context = new FilterContext([], TimeZoneInfo.Utc);
        var doorAndYard = new Filter("f", "Door and yard", null, FilterVisibility.Public, null, new([new CameraCondition(Pick.Only("door", "yard"))]), 1, null, Now, Now);
        var everything = new Filter("g", "Everything", null, FilterVisibility.Public, null, FilterConditions.Everything, 1, null, Now, Now);
        var doorOnly = new FilterReader(["door"], false, [("system", "storage_problem")]);

        Assert.Equal(["e2", "e1"], query.EventIds(doorAndYard, FilterReader.Admin, context, null, 10));
        Assert.Equal(["e1"], query.EventIds(doorAndYard, doorOnly, context, null, 10));
        Assert.Equal(["e4", "e1"], query.EventIds(everything, doorOnly, context, null, 10));
        Assert.Equal(["e5", "e4", "e3", "e2", "e1"], query.EventIds(everything, FilterReader.Admin, context, null, 10));
        Assert.Equal(["e3", "e2"], query.EventIds(everything, FilterReader.Admin, context, "e4", 2));
        Assert.Empty(query.EventIds(everything, new FilterReader([], false, []), context, null, 10));
    }

    private void Execute(string sql) => _database.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });
}
