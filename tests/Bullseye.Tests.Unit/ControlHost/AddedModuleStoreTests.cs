using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The record of an added module and its key: the key is shown once and ends for good, the record stays and never gets another's number.</summary>
public sealed class AddedModuleStoreTests : IDisposable
{
    private const string Password = "a-long-enough-password";

    private static readonly DateTimeOffset Start = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

    private static readonly string[] Names = ["Root", "Ada", "Ben"];

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Start);
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly KeptAudit _audit = new();
    private readonly ControlDatabase _database;
    private readonly AccountStore _accounts;
    private readonly AddedModuleStore _modules;
    private readonly UserRecord _ann;

    public AddedModuleStoreTests()
    {
        _database = ControlDatabase.Open(DatabasePath);
        _accounts = new AccountStore(_database, _time, _meter, 1_000);
        long last = 0;
        _modules = new AddedModuleStore(_database, _time, _audit, numbers: () => ++last);
        _ann = Admin("Ann");
    }

    private string DatabasePath => Path.Combine(_directory.Path, ControlDatabase.FileName);

    public void Dispose()
    {
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void A_key_is_shown_once_and_only_its_hash_is_kept()
    {
        (AddedModule made, string key) = _modules.Add(_ann);
        string second = _modules.NewKey(made.Number, _ann);

        foreach (string each in new[] { key, second })
        {
            Assert.True(TokenKey.LooksRight(each));
            Assert.Equal(TokenKey.Length, each.Length);
            Assert.False(FilesHold(each));
            Assert.DoesNotContain(each, string.Concat(_modules.List()), StringComparison.Ordinal);
            Assert.DoesNotContain(_audit.Entries, entry => entry.ToString().Contains(each, StringComparison.Ordinal));
        }

        // The files were really read: what is kept is found in them.
        Assert.True(FilesHold(HashOf(second)));
    }

    [Fact]
    public void A_module_just_added_may_do_nothing_and_reaches_no_camera()
    {
        (AddedModule made, string key) = _modules.Add(_ann);

        AddedModule listed = Assert.Single(_modules.List());
        Assert.Equal(made.Number, listed.Number);
        Assert.Equal($"module:{made.Number}", listed.Source);
        Assert.Equal((false, true, TokenRights.None, ModuleStage.Live), (listed.Allowed, listed.On, listed.Rights, listed.Stage));
        Assert.Empty(listed.Cameras!);
        Assert.Null(listed.Manifest);
        Assert.Null(listed.Asked);
        Assert.Equal(new ModuleKeyFacts(_ann.Id, "Ann", Start, null, null), listed.Key);
        Assert.Equal((Start, "Ann", null), (listed.CreatedAt, listed.CreatedByName, listed.LastSeen));
        Assert.Equal(made.Number, _modules.FindByKey(key, Start)!.Number);
        Assert.Equal(new ModuleActor(made.Source, TokenRights.None, CameraScope.NoneExcept()), made.ToActor());
    }

    [Fact]
    public void Only_the_modules_own_key_finds_it()
    {
        (AddedModule first, string one) = _modules.Add(_ann);
        (AddedModule second, string two) = _modules.Add(_ann);

        Assert.Equal(first.Number, _modules.FindByKey(one, Start)?.Number);
        Assert.Equal(second.Number, _modules.FindByKey(two, Start)?.Number);
        Assert.Null(_modules.FindByKey(string.Empty, Start));
        Assert.Null(_modules.FindByKey(TokenKey.New(), Start));
        Assert.Null(_modules.FindByKey(one.ToUpperInvariant(), Start));
        Assert.Null(_modules.FindByKey(HashOf(one), Start));
    }

    [Fact]
    public void A_new_key_ends_the_former_one_at_once()
    {
        UserRecord ben = Admin("Ben");
        (AddedModule made, string former) = _modules.Add(_ann);
        _modules.Change(made.Number, module => module with { Rights = TokenRights.Read, Cameras = null, Allowed = true });
        Assert.NotNull(Used(former, Start));
        _time.Advance(TimeSpan.FromSeconds(10));

        string next = _modules.NewKey(made.Number, ben);

        Assert.Null(_modules.FindByKey(former, _time.GetUtcNow()));
        var found = Used(next, _time.GetUtcNow())!;
        Assert.Equal((made.Number, TokenRights.Read, true), (found.Number, found.Rights, found.Allowed));
        Assert.Null(found.Cameras);
        Assert.Equal("Ann", Assert.Single(_modules.List()).CreatedByName);

        // The former key was used seconds before, and this one's first use is still its own: it does not end as unused.
        Assert.Equal(new ModuleKeyFacts(ben.Id, "Ben", Start.AddSeconds(10), Start.AddSeconds(10), null), found.Key);
        _time.Advance(TimeSpan.FromDays(2));
        Assert.NotNull(_modules.FindByKey(next, _time.GetUtcNow()));
    }

    [Fact]
    public void A_new_key_of_no_module_or_of_one_being_removed_is_not_made()
    {
        (AddedModule made, _) = _modules.Add(_ann);
        _modules.Change(made.Number, module => module with { Stage = ModuleStage.Removing });

        Assert.Throws<KeyNotFoundException>(() => _modules.NewKey(made.Number, _ann));
        Assert.Throws<KeyNotFoundException>(() => _modules.NewKey(made.Number + 1, _ann));
    }

    [Theory]
    [InlineData(ModuleStage.Removing)]
    [InlineData(ModuleStage.Remains)]
    public void The_key_of_a_module_being_removed_is_let_in_nowhere(ModuleStage stage)
    {
        (AddedModule made, string key) = _modules.Add(_ann);

        _modules.Change(made.Number, module => module with { Stage = stage });
        Assert.Null(_modules.FindByKey(key, Start));
        Assert.DoesNotContain(HashOf(key), StoredHashes(), StringComparison.Ordinal);

        _modules.Change(made.Number, module => module with { Stage = ModuleStage.Live });
        Assert.Null(_modules.FindByKey(key, Start));
    }

    [Fact]
    public void A_key_not_used_within_24_hours_stops()
    {
        (AddedModule used, string usedKey) = _modules.Add(_ann);
        (AddedModule unused, string unusedKey) = _modules.Add(_ann);
        int told = 0;
        _modules.Changed += () => told++;

        _time.Advance(new TimeSpan(23, 59, 0));
        Assert.Equal(used.Number, Used(usedKey, _time.GetUtcNow())!.Number);

        // To be found is no use: whoever finds it may still refuse it.
        Assert.Equal(unused.Number, _modules.FindByKey(unusedKey, _time.GetUtcNow())!.Number);
        Assert.All(_modules.List(), module => Assert.Null(module.Key.EndedWhy));
        Assert.Equal(0, told);

        _time.Advance(TimeSpan.FromMinutes(1));

        // Seen by whoever looks, though no one came with the key.
        Assert.Equal([null, "unused"], _modules.List().Select(module => module.Key.EndedWhy));
        Assert.Null(_modules.FindByKey(unusedKey, _time.GetUtcNow()));
        Assert.Null(_modules.FindByKey(unusedKey, _time.GetUtcNow()));
        Assert.Equal(1, told);
        AuditEntry ended = Assert.Single(_audit.Entries, entry => entry.Description.Contains("24 hours", StringComparison.Ordinal));
        Assert.Equal(("system", unused.Source), (ended.ActorKind, ended.Target));

        _time.Advance(TimeSpan.FromDays(365));
        Assert.Equal(used.Number, _modules.FindByKey(usedKey, _time.GetUtcNow())!.Number);

        // For good: a clock set back does not bring it to life, a new key does.
        Assert.Null(_modules.FindByKey(unusedKey, Start));
        Assert.Equal(unused.Number, _modules.FindByKey(_modules.NewKey(unused.Number, _ann), _time.GetUtcNow())!.Number);
    }

    [Fact]
    public void A_last_use_is_written_at_most_once_a_minute()
    {
        (_, string key) = _modules.Add(_ann);
        Run("""
            CREATE TABLE stamps (at TEXT);
            CREATE TRIGGER stamped AFTER UPDATE OF last_seen_ms ON added_modules BEGIN INSERT INTO stamps VALUES (new.last_seen_ms); END;
            """);

        Assert.Equal(Start, Used(key, Start)!.LastSeen);
        Assert.Equal(Start, Used(key, Start.AddSeconds(59))!.LastSeen);
        Assert.Equal("1", Scalar("SELECT COUNT(*) FROM stamps;"));
        Assert.Equal(Start.AddSeconds(60), Used(key, Start.AddSeconds(60))!.LastSeen);
        Assert.Equal("2", Scalar("SELECT COUNT(*) FROM stamps;"));

        // A clock set back since: the last use is written over, or none would be until the clock caught up.
        Assert.Equal(Start.AddSeconds(5), Used(key, Start.AddSeconds(5))!.LastSeen);
        Assert.Equal(Start, Assert.Single(_modules.List()).Key.FirstUsed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_key_that_ends_between_being_found_and_being_used_is_let_in_no_more(bool usedJustBefore)
    {
        UserRecord ben = Admin("Ben");
        (AddedModule made, string former) = _modules.Add(ben);
        if (usedJustBefore)
        {
            // Then nothing would have to be written for the next use.
            Assert.NotNull(Used(former, Start));
        }

        var found = _modules.FindByKey(former, Start)!;
        string next = _modules.NewKey(made.Number, ben);

        Assert.Null(_modules.Use(found, former, Start));
        AddedModule listed = Assert.Single(_modules.List());
        Assert.Null(listed.Key.FirstUsed);

        found = _modules.FindByKey(next, Start)!;
        _accounts.DeleteUser(ben.Id);
        Assert.Null(_modules.Use(found, next, Start));
        Assert.Null(Assert.Single(_modules.List()).Key.FirstUsed);
    }

    [Fact]
    public void A_number_is_never_given_twice()
    {
        long first = _modules.Add(_ann).Module.Number;
        long second = _modules.Add(_ann).Module.Number;
        Run($"DELETE FROM added_modules WHERE number = {second.ToString(CultureInfo.InvariantCulture)};");

        long third = _modules.Add(_ann).Module.Number;

        Assert.Equal(3, new[] { first, second, third }.Distinct().Count());
    }

    [Fact]
    public void A_settings_database_put_back_from_before_a_module_does_not_give_its_number_again()
    {
        // The events of a module are kept in another database, which is not put back with this one: the next module would own them.
        using var apart = new TempDirectory();
        string path = Path.Combine(apart.Path, ControlDatabase.FileName);
        long AddOne(string name)
        {
            using ControlDatabase database = ControlDatabase.Open(path);
            var accounts = new AccountStore(database, _time, _meter, 1_000);
            UserRecord by = accounts.CreateUser(new NewUser(name, null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, Password));
            return new AddedModuleStore(database, _time, _audit).Add(by).Module.Number;
        }

        using (ControlDatabase.Open(path))
        {
        }

        SqliteConnection.ClearAllPools();
        byte[] before = File.ReadAllBytes(path);
        long first = AddOne("Ann");
        SqliteConnection.ClearAllPools();
        foreach (string file in Directory.GetFiles(apart.Path))
        {
            File.Delete(file);
        }

        File.WriteAllBytes(path, before);

        Assert.NotEqual(first, AddOne("Ben"));
    }

    [Fact]
    public void A_number_that_is_taken_is_drawn_again_and_the_list_goes_by_when_each_was_added()
    {
        var drawn = new Queue<long>([9, 9, 5, 9, 5, 7]);
        var modules = new AddedModuleStore(_database, _time, _audit, numbers: drawn.Dequeue);

        Assert.Equal(9, modules.Add(_ann).Module.Number);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(5, modules.Add(_ann).Module.Number);
        modules.Change(5, module => module with { Stage = ModuleStage.Remains });
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(7, modules.Add(_ann).Module.Number);

        Assert.Equal([9, 5, 7], modules.List().Select(module => module.Number));
    }

    [Fact]
    public void A_number_is_one_the_web_app_can_read()
    {
        const long Largest = 9_007_199_254_740_991;
        var modules = new AddedModuleStore(_database, _time, _audit);

        long[] numbers = [.. Enumerable.Range(0, AddedModuleStore.Most).Select(_ => modules.Add(_ann).Module.Number)];

        Assert.All(numbers, number => Assert.InRange(number, 1, Largest));
        Assert.Contains(numbers, number => number > int.MaxValue);
        Assert.Throws<SqliteException>(() => Run($"UPDATE added_modules SET number = {Largest + 1} WHERE number = {numbers[0]};"));
    }

    [Fact]
    public void To_let_a_module_in_what_it_says_of_itself_is_not_read_but_for_its_name()
    {
        var logs = new CapturedLogs();
        var modules = new AddedModuleStore(_database, _time, _audit, logs.CreateLogger("test"));
        (AddedModule made, string key) = modules.Add(_ann);
        modules.Change(made.Number, module => module with { Manifest = Manifest(), Ordinal = 2 });
        Assert.Equal("Door contact 2", ProgramCaller.Of(modules.FindByKey(key, Start)!).Name);

        // Each would be told of in the log by whoever reads it.
        Run("UPDATE added_modules SET manifest = '{\"name\":{\"en\":\"Door contact\"}}', asked = 'not json', old_kinds = '[1]', counted_day = 'some day';");
        var found = modules.Use(modules.FindByKey(key, Start)!, key, Start)!;
        found = modules.Use(found, key, Start)!;

        Assert.Equal("Door contact 2", ProgramCaller.Of(found).Name);
        Assert.Empty(logs.Lines);
        modules.List();
        Assert.Equal(4, logs.Lines.Count);
    }

    [Fact]
    public void A_key_known_to_have_ended_is_refused_without_a_write()
    {
        (_, string key) = _modules.Add(_ann);
        _time.Advance(TimeSpan.FromDays(1));
        DateTimeOffset now = _time.GetUtcNow();
        Assert.Null(_modules.FindByKey(key, now));

        // Nobody else can write while this one does, and whoever waits to write waits here.
        bool answered = _database.Write((_, _) =>
        {
            var asking = Task.Run(() => _modules.FindByKey(key, now));
            return Task.WaitAny([asking], TimeSpan.FromSeconds(5)) == 0;
        });

        Assert.True(answered, "the refusal waited for a write");
    }

    [Fact]
    public void Two_modules_of_one_id_live_side_by_side()
    {
        (AddedModule first, string one) = _modules.Add(_ann);
        (AddedModule second, string two) = _modules.Add(_ann);
        PackageManifest manifest = Manifest();
        _modules.Change(first.Number, module => module with { Manifest = manifest, Ordinal = 1, Rights = TokenRights.SendEvents });
        _modules.Change(second.Number, module => module with { Manifest = manifest, Ordinal = 2 });

        Assert.Equal((first.Number, second.Number), (_modules.FindByKey(one, Start)!.Number, _modules.FindByKey(two, Start)!.Number));
        AddedModule a = _modules.List()[0];
        AddedModule b = _modules.List()[1];

        Assert.Equal(manifest, a.Manifest);
        Assert.Equal(manifest, b.Manifest);
        Assert.NotEqual(a.Source, b.Source);
        Assert.Equal((TokenRights.SendEvents, TokenRights.None), (a.Rights, b.Rights));
        Assert.Equal(("Door contact", "Türkontakt"), (a.NameIn("en"), a.NameIn("de")));
        Assert.Equal(("Door contact 2", "Türkontakt 2"), (b.NameIn(null), b.NameIn("de-AT")));
    }

    [Fact]
    public void The_twenty_first_module_is_refused()
    {
        long[] numbers = [.. Enumerable.Range(0, AddedModuleStore.Most).Select(_ => _modules.Add(_ann).Module.Number)];
        int audited = _audit.Entries.Count;

        Assert.Throws<TooManyModulesException>(() => _modules.Add(_ann));
        Assert.Equal(20, _modules.List().Count);
        Assert.Equal(audited, _audit.Entries.Count);

        // One whose things are still going takes its place; what remains of one that is gone takes none.
        _modules.Change(numbers[0], module => module with { Stage = ModuleStage.Removing });
        Assert.Throws<TooManyModulesException>(() => _modules.Add(_ann));
        _modules.Change(numbers[0], module => module with { Stage = ModuleStage.Remains });
        _modules.Add(_ann);
        Assert.Throws<TooManyModulesException>(() => _modules.Add(_ann));
        Assert.Equal(21, _modules.List().Count);
    }

    [Fact]
    public void Someone_who_is_no_active_administrator_when_it_is_written_makes_no_key()
    {
        (AddedModule made, string key) = _modules.Add(_ann);
        UserRecord ben = Admin("Ben");
        UserRecord cleo = Admin("Cleo");
        UserRecord dan = Admin("Dan");
        _accounts.UpdateUser(ben.Id, new UserChange(Role: Role.Viewer));
        _accounts.UpdateUser(cleo.Id, new UserChange(Disabled: true));
        _accounts.DeleteUser(dan.Id);

        foreach (UserRecord by in new[] { ben, cleo, dan })
        {
            Assert.Throws<NotAnAdministratorException>(() => _modules.Add(by));
            Assert.Throws<NotAnAdministratorException>(() => _modules.NewKey(made.Number, by));
        }

        Assert.Single(_modules.List());
        Assert.NotNull(_modules.FindByKey(key, Start));
    }

    [Fact]
    public void Everything_a_change_writes_is_read_back()
    {
        (AddedModule made, _) = _modules.Add(_ann);
        PackageManifest held = Manifest();
        PackageManifest asked = Manifest("2.0.0");
        var old = new Dictionary<string, ModuleWords> { ["door_bell"] = Words("Bell", "Klingel") };
        AddedModule Wanted(AddedModule module) => module with
        {
            Manifest = held,
            Asked = asked,
            Revision = 7,
            RefusedRevision = 6,
            OldKinds = old,
            Rights = TokenRights.Read | TokenRights.SendEvents,
            Cameras = ["dune", "pantry"],
            Allowed = true,
            On = false,
            Ordinal = 3,
            LastSeen = Start.AddHours(1),
            CountedDay = new DateOnly(2026, 12, 30),
            CountedEvents = 41,
        };

        AddedModule answered = _modules.Change(made.Number, Wanted)!;

        foreach (AddedModule module in new[] { answered, Assert.Single(_modules.List()) })
        {
            Assert.Equal((held, asked, 7, 6), (module.Manifest, module.Asked, module.Revision, module.RefusedRevision));
            Assert.Equal(old, module.OldKinds);
            Assert.Equal((TokenRights.Read | TokenRights.SendEvents, true, false, 3), (module.Rights, module.Allowed, module.On, module.Ordinal));
            Assert.Equal(["dune", "pantry"], module.Cameras!);
            Assert.Equal((Start.AddHours(1), new DateOnly(2026, 12, 30), 41), (module.LastSeen, module.CountedDay, module.CountedEvents));
        }

        AddedModule cleared = _modules.Change(made.Number, module => module with { Asked = null, RefusedRevision = null, Cameras = null })!;
        Assert.Null(cleared.Asked);
        Assert.Null(cleared.RefusedRevision);
        Assert.Null(cleared.Cameras);
        Assert.Equal(held, cleared.Manifest);
    }

    [Fact]
    public void New_kinds_in_force_while_a_new_name_waits_are_stored_like_any_other_manifest()
    {
        (AddedModule made, _) = _modules.Add(_ann);
        PackageManifest held = Manifest();
        PackageManifest sent = Read(Text("2.0.0").Replace("Door contact", "Window contact", StringComparison.Ordinal).Replace("door_open", "window_open", StringComparison.Ordinal));
        PackageManifest inForce = sent with { Name = held.Name, Author = held.Author, Rights = held.Rights };

        _modules.Change(made.Number, module => module with { Manifest = inForce, Asked = sent });

        AddedModule module = Assert.Single(_modules.List());
        Assert.Equal((inForce, sent), (module.Manifest, module.Asked));
        Assert.Equal(("Door contact", "window_open"), (module.NameIn("en"), Assert.Single(module.Manifest!.Events).Kind));
    }

    [Fact]
    public void What_a_change_may_not_touch_is_refused_and_nothing_is_written()
    {
        (AddedModule made, string key) = _modules.Add(_ann);
        PackageManifest read = Manifest();
        Func<AddedModule, AddedModule>[] wrong =
        [
            module => module with { Number = module.Number + 1 },
            module => module with { Key = module.Key with { MakerId = "someone" } },
            module => module with { CreatedAt = Start.AddDays(1) },
            module => module with { CreatedByName = "Ben" },

            // What could not be read back.
            module => module with { Manifest = read with { Author = string.Empty } },
            module => module with { Asked = read with { Version = "one" } },

            // Images need Read; a token's list holds ids as cameras have them.
            module => module with { Rights = TokenRights.Images },
            module => module with { Cameras = ["Not An Id"] },
        ];

        foreach (Func<AddedModule, AddedModule> each in wrong)
        {
            Assert.Throws<ArgumentException>(() => _modules.Change(made.Number, module => each(module) with { Revision = 9 }));
        }

        Assert.Equal(0, Assert.Single(_modules.List()).Revision);
        Assert.NotNull(_modules.FindByKey(key, Start));
        Assert.Null(_modules.Change(made.Number + 1, module => module with { Revision = 9 }));
    }

    [Fact]
    public void What_goes_with_a_change_is_written_with_it_or_not_at_all()
    {
        (AddedModule made, _) = _modules.Add(_ann);
        Run("CREATE TABLE beside (source TEXT);");
        void Beside(SqliteConnection connection, SqliteTransaction transaction, AddedModule module)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO beside VALUES ($source || '|' || (SELECT revision FROM added_modules));";
            command.Parameters.AddWithValue("$source", module.Source);
            command.ExecuteNonQuery();
        }

        int told = 0;
        _modules.Changed += () => told++;
        Assert.Throws<InvalidOperationException>(() => _modules.Change(made.Number, module => module with { Revision = 1 }, (connection, transaction, module) =>
        {
            Beside(connection, transaction, module);
            throw new InvalidOperationException("The disk is full.");
        }));
        Assert.Equal((0, "0", 0), (Assert.Single(_modules.List()).Revision, Scalar("SELECT COUNT(*) FROM beside;"), told));

        _modules.Change(made.Number, module => module with { Revision = 1 }, Beside);

        Assert.Equal((1, $"{made.Source}|1", 1), (Assert.Single(_modules.List()).Revision, Scalar("SELECT source FROM beside;"), told));
    }

    [Theory]
    [InlineData("manifest", "'{ \"schema\": 1'")]
    [InlineData("manifest", "'{}'")]
    [InlineData("asked", "'not json'")]
    [InlineData("old_kinds", "'[1]'")]
    [InlineData("old_kinds", "'{\"door_bell\":{\"de\":\"Klingel\"}}'")]
    [InlineData("old_kinds", "'{\"door_bell\":null}'")]
    [InlineData("cameras", "'null'")]
    [InlineData("cameras", "'[\"dune\", 1]'")]
    [InlineData("counted_day", "'some day'")]
    [InlineData("rights", "4097")]
    [InlineData("created_ms", "9223372036854775807")]
    public void A_row_that_no_longer_reads_hides_no_other_and_opens_nothing(string column, string value)
    {
        (AddedModule good, string goodKey) = _modules.Add(_ann);
        (AddedModule bad, string badKey) = _modules.Add(_ann);
        foreach (AddedModule each in new[] { good, bad })
        {
            _modules.Change(each.Number, module => module with
            {
                Manifest = Manifest(),
                Asked = Manifest("2.0.0"),
                OldKinds = new Dictionary<string, ModuleWords> { ["door_bell"] = Words("Bell", "Klingel") },
                Rights = TokenRights.Read,
                Cameras = ["dune"],
                CountedDay = new DateOnly(2026, 12, 30),
            });
        }

        string number = bad.Number.ToString(CultureInfo.InvariantCulture);
        Run($"UPDATE added_modules SET {column} = {value} WHERE number = {number};");

        IReadOnlyList<AddedModule> listed = _modules.List();
        Assert.Equal([good.Number, bad.Number], listed.Select(module => module.Number));
        Assert.Equal(Manifest(), listed[0].Manifest);
        Assert.NotNull(_modules.FindByKey(goodKey, Start));
        var asking = _modules.FindByKey(badKey, Start)!;
        AddedModule found = listed[1];
        Assert.Equal(found.Rights, asking.Rights);
        Assert.Equal(found.Cameras, asking.Cameras);
        Assert.Equal((column != "manifest", column != "asked", column != "counted_day"), (found.Manifest is not null, found.Asked is not null, found.CountedDay is not null));
        Assert.Equal(column == "old_kinds" ? 0 : 1, found.OldKinds.Count);
        Assert.Equal(column == "rights" ? TokenRights.None : TokenRights.Read, found.Rights);
        Assert.Equal(column == "cameras" ? [] : ["dune"], found.Cameras!);
        Assert.Equal(column == "manifest" ? bad.Source : "Door contact", found.NameIn("en"));

        // Switching it off still works, and writes over nothing it could not read but the rights: what is there counts for nothing for good.
        string before = Scalar($"SELECT {column} FROM added_modules WHERE number = {number};")!;
        Assert.False(_modules.Change(bad.Number, module => module with { On = false })!.On);
        Assert.Equal(column == "rights" ? "0" : before, Scalar($"SELECT {column} FROM added_modules WHERE number = {number};"));
    }

    [Fact]
    public void Rights_taken_away_do_not_come_back_with_a_version_that_knows_more_of_them()
    {
        (AddedModule made, _) = _modules.Add(_ann);
        Run("UPDATE added_modules SET rights = 65;");

        _modules.Change(made.Number, module => module with { Rights = TokenRights.None });

        Assert.Equal("0", Scalar("SELECT rights FROM added_modules;"));
    }

    [Fact]
    public void The_end_of_a_key_is_told_though_the_modules_cannot_be_read_for_the_log()
    {
        var logs = new CapturedLogs();
        var modules = new AddedModuleStore(_database, _time, _audit, logs.CreateLogger("test"));
        UserRecord ben = Admin("Ben");
        modules.Add(ben);
        int told = 0;
        modules.Changed += () => told++;
        _accounts.ModuleKeysEnded += (_, _) => Run("DROP TABLE added_modules;");
        _accounts.ModuleKeysEnded += modules.KeysEnded;

        Assert.True(_accounts.DeleteUser(ben.Id));

        Assert.Equal(1, told);
        Assert.Contains(logs.Lines, line => line.Level == LogLevel.Error);
    }

    [Theory]
    [InlineData("manifest", "'what a program sent'")]
    [InlineData("rights", "4097")]
    [InlineData("counted_day", "'some day'")]
    public void A_row_that_no_longer_reads_is_logged_once_without_what_it_holds(string column, string value)
    {
        var logs = new CapturedLogs();
        var modules = new AddedModuleStore(_database, _time, _audit, logs.CreateLogger("test"));
        modules.Add(_ann);
        Run($"UPDATE added_modules SET {column} = {value};");

        modules.List();
        modules.List();

        CapturedLogs.Line line = Assert.Single(logs.Lines);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.Contains(column, line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value.Trim('\''), logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_goes_on_when_a_later_version_of_Bullseye_has_a_module_of_its_id()
    {
        (AddedModule made, _) = _modules.Add(_ann);
        string text = Text().Replace("door_contact", "plates", StringComparison.Ordinal);
        PackageManifest manifest = Read(text);

        _modules.Change(made.Number, module => module with { Manifest = manifest });

        Assert.Equal("plates", Assert.Single(_modules.List()).Manifest?.Id);
    }

    [Fact]
    public void Every_change_is_told_after_it_is_written_and_a_use_of_a_key_is_none()
    {
        var logs = new CapturedLogs();
        var modules = new AddedModuleStore(_database, _time, _audit, logs.CreateLogger("test"));
        var seen = new List<(int Modules, int Revision, bool Developer)>();
        modules.Changed += () => throw new InvalidOperationException("what the listener was busy with");
        modules.Changed += () => seen.Add((modules.List().Count, modules.List().Sum(module => module.Revision), modules.DeveloperMode));

        // A listener that fails does not lose the key, which is known nowhere else.
        (AddedModule made, string key) = modules.Add(_ann);
        Assert.NotNull(modules.Use(modules.FindByKey(key, Start)!, key, Start));
        Assert.Equal([(1, 0, false)], seen);

        modules.Change(made.Number, module => module with { Revision = 5 });
        modules.Change(made.Number, module => module);
        modules.SetDeveloperMode(true);
        modules.SetDeveloperMode(true);
        modules.NewKey(made.Number, _ann);

        Assert.Equal([(1, 0, false), (1, 5, false), (1, 5, true), (1, 5, true)], seen);
        Assert.Equal(4, logs.Lines.Count(entry => entry.Level == LogLevel.Error));
        Assert.DoesNotContain("busy with", logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Developer_mode_is_off_until_it_is_switched_on_and_stays_as_it_was_set()
    {
        Assert.False(_modules.DeveloperMode);

        _modules.SetDeveloperMode(true);
        Assert.True(_modules.DeveloperMode);
        Assert.True(new AddedModuleStore(_database, _time, _audit).DeveloperMode);

        Run("UPDATE meta SET value = 'perhaps' WHERE key = 'developer_mode';");
        Assert.False(_modules.DeveloperMode);

        _modules.SetDeveloperMode(true);
        _modules.SetDeveloperMode(false);
        Assert.False(_modules.DeveloperMode);
    }

    [Fact]
    public void The_log_says_who_made_a_module_and_its_keys()
    {
        (AddedModule made, _) = _modules.Add(_ann);
        _modules.Change(made.Number, module => module with { Manifest = Manifest() });
        _modules.NewKey(made.Number, Admin("Ben"));

        Assert.Equal(
            [("user", "Ann", made.Source, $"Ann added module {made.Number}."), ("user", "Ben", made.Source, "Ben made a new key for the module Door contact.")],
            _audit.Entries.Select(entry => (entry.ActorKind, entry.ActorName!, entry.Target!, entry.Description)));
        Assert.All(_audit.Entries, entry => Assert.Contains(entry.Action, AuditActions.All));
    }

    [Fact]
    public async Task The_server_tells_and_logs_the_end_of_a_key_that_goes_with_its_maker()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        AccountStore accounts = host.Services.GetRequiredService<AccountStore>();
        UserRecord[] admins = [.. Names.Select(name =>
            accounts.CreateUser(new NewUser(name, null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, Password)))];
        var apart = new AddedModuleStore(host.Services.GetRequiredService<ControlDatabase>(), host.Time, new KeptAudit());
        (AddedModule adas, _) = apart.Add(admins[1]);
        (AddedModule bens, _) = apart.Add(admins[2]);

        // No one has asked the host for its store: it listens from the start.
        accounts.DeleteUser(admins[1].Id);
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit row = Assert.Single(rows, each => each.Description.Contains($"module {adas.Number}", StringComparison.Ordinal));
        Assert.Contains("deleted", row.Description, StringComparison.Ordinal);

        AddedModuleStore modules = host.Services.GetRequiredService<AddedModuleStore>();
        var told = new List<string?>();
        modules.Changed += () => told.Add(modules.List().Single(module => module.Number == bens.Number).Key.EndedWhy);
        accounts.UpdateUser(admins[2].Id, new UserChange(Name: "Benjamin"));
        Assert.Empty(told);
        accounts.UpdateUser(admins[2].Id, new UserChange(Role: Role.Viewer));
        Assert.Equal(["maker_demoted"], told);
    }

    [Fact]
    public async Task The_server_tells_when_a_camera_leaves_a_modules_list()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AccountStore accounts = host.Services.GetRequiredService<AccountStore>();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        AddedModuleStore modules = host.Services.GetRequiredService<AddedModuleStore>();
        UserRecord root = accounts.CreateUser(new NewUser("Root", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, Password));
        cameras.Add(
            new CameraRecord("dune", "Dune", "CameraSim", "H264 Dual", "192.0.2.10", null, "main", "sub", Start),
            new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10:554/main"), new Uri("rtsp://192.0.2.10:554/sub")));
        (AddedModule made, _) = modules.Add(root);
        modules.Change(made.Number, module => module with { Cameras = ["dune"] });
        var told = new List<int>();
        modules.Changed += () => told.Add(modules.List()[0].Cameras!.Count);

        cameras.Delete("dune");

        Assert.Equal([0], told);
    }

    [Fact]
    public async Task Nothing_but_the_store_can_add_a_module_yet()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string[] paths = [.. host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText ?? string.Empty)];

        Assert.Contains(paths, path => path.Contains("tokens", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(paths, path => path.Contains("added-modules", StringComparison.OrdinalIgnoreCase) || path.Contains("developer-mode", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What an added module sends, in its own spacing.</summary>
    internal static string Text(string version = "0.1.0") => $$"""
        { "schema": 1, "id": "door_contact",   "version": "{{version}}",
          "name": { "en": "Door contact", "de": "Türkontakt" }, "author": "Jane Example", "rights": ["send_events"],
          "events": [ { "kind": "door_open", "name": { "en": "Door opened" } } ] }
        """;

    internal static PackageManifest Manifest(string version = "0.1.0") => Read(Text(version));

    internal static string HashOf(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static PackageManifest Read(string text)
    {
        (PackageManifest? manifest, IReadOnlyList<FieldError> errors) = PackageManifestReader.Read(Encoding.UTF8.GetBytes(text), new HashSet<string>());
        Assert.Empty(errors);
        return manifest!;
    }

    private static ModuleWords Words(string english, string german) => new(new Dictionary<string, string> { ["en"] = english, ["de"] = german });

    /// <summary>The key's module once it is found and its use is noted; null when it is not let in.</summary>
    private ModuleCaller? Used(string key, DateTimeOffset now) => _modules.FindByKey(key, now) is { } found ? _modules.Use(found, key, now) : null;

    private UserRecord Admin(string name) =>
        _accounts.CreateUser(new NewUser(name, null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, Password));

    /// <summary>True when the database file or its log holds the text.</summary>
    private bool FilesHold(string text)
    {
        byte[] sought = Encoding.UTF8.GetBytes(text);
        return new[] { DatabasePath, DatabasePath + "-wal" }.Any(path =>
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var all = new MemoryStream();
            file.CopyTo(all);
            return all.ToArray().AsSpan().IndexOf(sought) >= 0;
        });
    }

    private string StoredHashes() => Scalar("SELECT group_concat(IFNULL(key_hash, '-')) FROM added_modules;")!;

    private string? Scalar(string sql)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()?.ToString();
    }

    private void Run(string sql)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    internal sealed class KeptAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public void Write(AuditEntry entry) => Entries.Add(entry);
    }
}
