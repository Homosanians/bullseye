using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Filters;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The list of the added modules while the server runs: what a program sends, what a person allows, and who hears of it.</summary>
public sealed class AddedModulesTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Start);
    private readonly CapturedLogs _logs = new();
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly AddedModuleStoreTests.KeptAudit _audit = new();
    private readonly AccountStore _accounts;
    private readonly UserRecord _ann;
    private ControlDatabase _database;
    private AddedModuleStore _store;
    private AddedModules _modules;
    private int _told;

    public AddedModulesTests()
    {
        _database = ControlDatabase.Open(DatabasePath);
        _accounts = new AccountStore(_database, _time, _meter, 1_000);
        _ann = _accounts.CreateUser(new NewUser("Ann", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, "a-long-enough-password"));
        (_store, _modules) = Started();
        _store.SetDeveloperMode(true);
    }

    private string DatabasePath => Path.Combine(_directory.Path, ControlDatabase.FileName);

    public void Dispose()
    {
        _meter.Dispose();
        _logs.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    private (AddedModuleStore, AddedModules) Started(params string[] builtin)
    {
        var store = new AddedModuleStore(_database, _time, _audit);
        var modules = new AddedModules(store, new HashSet<string>(builtin), _time, _logs.CreateLogger("modules"));
        store.Changed += () => _told++;
        return (store, modules);
    }

    private void Restart(params string[] builtin)
    {
        _database.Dispose();
        _database = ControlDatabase.Open(DatabasePath);
        (_store, _modules) = Started(builtin);
    }

    private static string Text(string rights = "\"send_events\"", string name = "Door contact", string kind = "door_open", string version = "0.1.0", string id = "door_contact") => $$"""
        { "schema": 1, "id": "{{id}}", "version": "{{version}}", "name": { "en": "{{name}}" }, "author": "Jane Example", "rights": [{{rights}}],
          "events": [ { "kind": "{{kind}}", "name": { "en": "{{kind}}" } } ] }
        """;

    private ModuleAnswer Send(long number, string text) => _modules.Receive(number, Encoding.UTF8.GetBytes(text));

    private AddedModule Now(long number)
    {
        AddedModule module = _modules.Find(ModuleSource.Of(number))!;
        Assert.NotNull(module);

        // The list says what is stored.
        Assert.Equal(_store.List().Single(each => each.Number == number).ToString(), module.ToString());
        return module;
    }

    private long Added(string? text = null)
    {
        long number = _store.Add(_ann).Module.Number;
        if (text is not null)
        {
            ModuleAnswer answer = Send(number, text);
            Assert.Null(answer.Refusal);
            Assert.Empty(answer.Problems);
        }

        return number;
    }

    private long Allowed(string? text = null)
    {
        long number = Added(text ?? Text());
        Assert.Equal(AllowOutcome.Done, _modules.Allow(number, Now(number).Revision, ["dune"], _ann));
        return number;
    }

    private void Run(string sql) => _database.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    private string[] Groups() => [.. _modules.FilterGroups.Select(group => group.Label)];

    [Fact]
    public void Allow_of_a_request_that_changed_is_refused_and_grants_nothing()
    {
        long number = Added(Text());
        int shown = Now(number).Revision;
        Send(number, Text("\"send_events\", \"read\""));

        Assert.Equal(AllowOutcome.Changed, _modules.Allow(number, shown, null, _ann));

        AddedModule module = Now(number);
        Assert.Equal((false, TokenRights.None, null), (module.Allowed, module.Rights, module.Manifest));
        Assert.Empty(module.Cameras!);
        Assert.False(_modules.IsOn(module.Source));
        Assert.DoesNotContain(_audit.Entries, entry => entry.Description!.Contains("allowed", StringComparison.Ordinal));

        Assert.Equal(AllowOutcome.Done, _modules.Allow(number, module.Revision, ["dune"], _ann));
        Assert.Equal(TokenRights.SendEvents | TokenRights.Read, Now(number).Rights);
        Assert.True(_modules.IsOn(module.Source));
    }

    [Fact]
    public void Allow_with_nothing_asked_grants_nothing()
    {
        long silent = Added(), allowed = Allowed();
        int told = _told;

        Assert.Equal(AllowOutcome.NothingAsked, _modules.Allow(silent, 0, null, _ann));
        Assert.Equal(AllowOutcome.NothingAsked, _modules.Allow(allowed, 1, null, _ann));

        Assert.False(Now(silent).Allowed);
        Assert.Equal(["dune"], Now(allowed).Cameras!);
        Assert.Equal(told, _told);
    }

    [Fact]
    public void Allow_is_logged_with_who_did_it_and_what_the_module_may_do()
    {
        long number = Allowed(Text("\"read\", \"send_events\""));

        AuditEntry entry = Assert.Single(_audit.Entries, entry => entry.Description!.Contains("allowed", StringComparison.Ordinal));
        Assert.Equal((AuditActions.SettingsChanged, "Ann", ModuleSource.Of(number)), (entry.Action, entry.ActorName, entry.Target));
        Assert.Equal("Ann allowed the module Door contact: read, send_events.", entry.Description);
    }

    [Fact]
    public void Someone_who_is_no_administrator_any_more_allows_nothing()
    {
        long number = Added(Text());
        UserRecord ben = _accounts.CreateUser(new NewUser("Ben", null, Role.Viewer, Permissions.All, CameraScope.All, CameraScope.All, "a-long-enough-password"));

        Assert.Throws<NotAnAdministratorException>(() => _modules.Allow(number, 1, null, ben));

        Assert.False(Now(number).Allowed);
    }

    [Fact]
    public void Not_now_hides_the_request_until_it_asks_for_something_else()
    {
        long number = Allowed();
        Send(number, Text("\"send_events\", \"read\""));
        int first = Now(number).Revision;

        // One that is not the request of now answers nothing.
        _modules.NotNow(number, first - 1);
        Assert.Null(Now(number).RefusedRevision);

        _modules.NotNow(number, first);
        Assert.Equal(first, Now(number).RefusedRevision);

        // Started again, with another version and another kind: it asks for the same.
        Send(number, Text("\"send_events\", \"read\"", version: "0.2.0", kind: "door_shut"));
        Assert.Equal((first, first), (Now(number).Revision, Now(number).RefusedRevision));

        Send(number, Text("\"send_events\", \"read\", \"images\""));
        Assert.Equal((first + 1, first), (Now(number).Revision, Now(number).RefusedRevision));
        Assert.Equal((TokenRights.SendEvents, true), (Now(number).Rights, Now(number).Allowed));
    }

    [Fact]
    public void A_request_that_was_answered_with_Not_now_can_still_be_allowed()
    {
        long number = Allowed();
        Send(number, Text("\"send_events\", \"read\""));
        _modules.NotNow(number, 2);

        Assert.Equal(AllowOutcome.Done, _modules.Allow(number, 2, null, _ann));

        Assert.Equal((TokenRights.SendEvents | TokenRights.Read, null), (Now(number).Rights, Now(number).RefusedRevision));
    }

    [Fact]
    public void Not_now_does_not_hide_the_first_request()
    {
        long number = Added(Text());

        _modules.NotNow(number, 1);

        // Nothing else would show that it waits.
        Assert.Null(Now(number).RefusedRevision);
        Assert.NotNull(Now(number).Asked);
    }

    [Fact]
    public void The_same_manifest_after_a_restart_asks_nothing_and_writes_nothing()
    {
        long allowed = Allowed(), asking = Allowed(Text(name: "Window contact")), waiting = Added(Text(name: "Gate contact"));
        Send(asking, Text("\"send_events\", \"read\"", name: "Window contact"));
        _modules.NotNow(asking, 2);
        Restart();
        string before = string.Join('\n', _store.List());
        _told = 0;

        Send(allowed, Text());
        Send(asking, Text("\"send_events\", \"read\"", name: "Window contact"));
        Send(waiting, Text(name: "Gate contact"));

        Assert.Equal(before, string.Join('\n', _store.List()));
        Assert.Equal(0, _told);
    }

    [Fact]
    public void What_is_set_to_what_it_is_already_is_told_to_no_one()
    {
        long number = Allowed();
        _modules.SetCameras(number, ["dune", "pantry"]);
        _told = 0;
        var heard = new List<long>();
        _modules.Changed += heard.Add;

        _modules.SetCameras(number, ["pantry", "dune"]);
        _modules.SetOn(number, true);
        _modules.NotNow(number, 1);
        Assert.Equal(0, _told);

        _modules.SetCameras(number, null);
        _modules.SetCameras(number, null);
        Assert.Equal(1, _told);
        Assert.Null(Now(number).Cameras);
        Assert.Equal([number], heard);
    }

    [Fact]
    public void Only_the_module_that_changed_is_told_of_and_developer_mode_is_told_of_each()
    {
        long first = Allowed(), second = Allowed();
        var heard = new List<(long, bool)>();
        _modules.Changed += number => heard.Add((number, _modules.IsOn(ModuleSource.Of(number))));

        // That a module was there meanwhile is no change of it.
        _store.Change(first, module => module with { LastSeen = Start.AddHours(1), CountedEvents = 4, CountedDay = new DateOnly(2026, 12, 30) });
        Assert.Empty(heard);

        _modules.SetOn(second, false);
        Assert.Equal([(second, false)], heard);
        Assert.Equal(4, Now(first).CountedEvents);

        heard.Clear();
        _store.SetDeveloperMode(false);
        Assert.Equal(new[] { (first, false), (second, false) }.Order(), heard.Order());
    }

    [Fact]
    public void One_listener_that_fails_keeps_it_from_no_other()
    {
        long number = Allowed();
        int heard = 0;
        _modules.Changed += _ => throw new InvalidOperationException("The connection is gone.");
        _modules.Changed += _ => heard++;

        _modules.SetOn(number, false);

        Assert.Equal(1, heard);
        Assert.False(Now(number).On);
    }

    [Fact]
    public async Task A_listener_that_is_held_up_does_not_end_with_an_older_state()
    {
        long number = Allowed();
        using var heldUp = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        var states = new List<bool>();
        int calls = 0;
        _modules.Changed += changed =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                heldUp.Set();
                Assert.True(goOn.Wait(TimeSpan.FromSeconds(30)));
            }

            lock (states)
            {
                states.Add(_modules.Find(ModuleSource.Of(changed))!.On);
            }
        };

        Task off = Task.Run(() => _modules.SetOn(number, false));
        Assert.True(heldUp.Wait(TimeSpan.FromSeconds(30)));

        // Nothing is locked while a listener is told: another change goes through meanwhile.
        await Task.Run(() => _modules.SetOn(number, true)).WaitAsync(TimeSpan.FromSeconds(30));
        goOn.Set();
        await off;

        Assert.Equal((2, true, true), (states.Count, states[^1], Now(number).On));
    }

    [Fact]
    public void A_list_that_could_not_be_read_after_a_change_is_read_by_who_asks_next()
    {
        long number = Allowed();
        string source = ModuleSource.Of(number);
        var heard = new List<bool>();
        _modules.Changed += _ => heard.Add(_modules.IsOn(source));
        Run("ALTER TABLE added_modules RENAME TO away;");

        _store.Tell();
        Assert.True(_modules.IsOn(source));

        Run("UPDATE away SET switched_on = 0; ALTER TABLE away RENAME TO added_modules;");
        Assert.False(_modules.IsOn(source));
        Assert.Equal([false], heard);
    }

    [Fact]
    public async Task Two_who_change_one_module_at_once_lose_nothing_and_leave_the_list_as_it_is_stored()
    {
        long number = Allowed();
        for (int round = 0; round < 20; round++)
        {
            bool on = round % 2 == 1;
            string version = $"1.0.{round}";
            using var together = new Barrier(3);
            Task Start(Action act) => Task.Run(() =>
            {
                together.SignalAndWait();
                act();
            });

            await Task.WhenAll(
                Start(() => _modules.SetOn(number, on)),
                Start(() => Send(number, Text(version: version))),
                Start(() => _modules.SetCameras(number, [$"cam-{round}"])));

            _time.Advance(ManifestAllowance.Every);
            AddedModule module = Now(number);
            Assert.Equal((on, version, $"cam-{round}"), (module.On, module.Manifest!.Version, Assert.Single(module.Cameras!)));
        }
    }

    [Fact]
    public async Task Two_of_one_name_allowed_at_once_are_told_apart()
    {
        long first = Added(Text()), second = Added(Text());
        using var together = new Barrier(2);
        Task Allow(long number) => Task.Run(() =>
        {
            together.SignalAndWait();
            Assert.Equal(AllowOutcome.Done, _modules.Allow(number, 1, ["dune"], _ann));
        });

        await Task.WhenAll(Allow(first), Allow(second));

        Assert.Equal(["Door contact", "Door contact 2"], new[] { first, second }.Select(number => Now(number).NameIn("en")).Order());
    }

    [Fact]
    public void A_module_is_on_while_it_is_allowed_switched_on_there_and_developer_mode_is_on()
    {
        long number = Added(Text());
        string source = ModuleSource.Of(number);
        Assert.False(_modules.IsOn(source));
        Assert.Empty(Groups());

        _modules.Allow(number, 1, ["dune"], _ann);
        Assert.True(_modules.IsOn(source));
        Assert.Equal(["Door contact"], Groups());

        _modules.SetOn(number, false);
        Assert.False(_modules.IsOn(source));
        _modules.SetOn(number, true);
        Assert.True(_modules.IsOn(source));

        _store.SetDeveloperMode(false);
        Assert.False(_modules.IsOn(source));
        _store.SetDeveloperMode(true);
        Assert.True(_modules.IsOn(source));

        _store.Change(number, module => module with { Stage = ModuleStage.Removing });
        Assert.False(_modules.IsOn(source));
        Assert.False(_modules.IsOn("module:1"));
        Assert.False(_modules.IsOn("plates"));
    }

    [Theory]
    [InlineData("rights = 0")]
    [InlineData("rights = 1073741824")]
    [InlineData("manifest = '{}'")]
    public void A_module_whose_rights_or_words_were_lost_asks_again_after_the_start(string damage)
    {
        long number = Allowed(), other = Allowed();
        Run($"UPDATE added_modules SET {damage} WHERE number = {number};");

        Restart();

        AddedModule module = Now(number);
        Assert.Equal((false, TokenRights.None), (module.Allowed, module.Rights));
        Assert.False(_modules.IsOn(module.Source));
        Assert.True(_modules.IsOn(ModuleSource.Of(other)));

        // And it gets there: its program says what it is, a person allows it, and it is called what it was.
        Send(number, Text());
        Assert.Equal(Now(number).Asked, Now(other).Manifest);
        Assert.Equal(AllowOutcome.Done, _modules.Allow(number, Now(number).Revision, ["dune"], _ann));
        Assert.Equal(("Door contact", TokenRights.SendEvents), (Now(number).NameIn("en"), Now(number).Rights));

        // Asked once, not at each start.
        int revision = Now(number).Revision;
        Restart();
        Assert.Equal((true, revision), (Now(number).Allowed, Now(number).Revision));
    }

    [Theory]
    [InlineData("rights = 0")]
    [InlineData("manifest = '{}'")]
    public void A_module_that_cannot_be_written_at_the_start_keeps_no_one_from_starting_and_is_not_allowed_meanwhile(string damage)
    {
        (AddedModule module, string key) = _store.Add(_ann);
        long number = module.Number, other = Allowed();
        Send(number, Text("\"send_events\", \"read\""));
        Assert.Equal(AllowOutcome.Done, _modules.Allow(number, Now(number).Revision, null, _ann));
        Run($"UPDATE added_modules SET {damage} WHERE number = {number};");
        Run("CREATE TRIGGER no_room BEFORE UPDATE ON added_modules BEGIN SELECT RAISE(ABORT, 'no room'); END;");

        Restart();

        Assert.Contains(_logs.Lines, line => line.Level == LogLevel.Error && line.Values.Contains($"Number={number}"));

        // Shown as it is to be, though it is not stored so yet.
        AddedModule shown = _modules.Find(module.Source)!;
        Assert.Equal((false, TokenRights.None), (shown.Allowed, shown.Rights));
        Assert.False(_modules.IsOn(module.Source));
        Assert.True(_modules.IsOn(ModuleSource.Of(other)));

        // The gate asks the store, and is told the same.
        Assert.False(_store.FindByKey(key, _time.GetUtcNow())!.Allowed);

        // With room again the person allows what they are shown.
        Run("DROP TRIGGER no_room;");
        if (shown.Asked is null)
        {
            Send(number, Text());
            shown = Now(number);
        }

        Assert.Equal(AllowOutcome.Done, _modules.Allow(number, shown.Revision, null, _ann));
        Assert.Equal((true, true), (_modules.IsOn(module.Source), _store.FindByKey(key, _time.GetUtcNow())!.Allowed));
    }

    [Fact]
    public void What_is_changed_of_such_a_module_is_written_with_its_not_being_allowed()
    {
        long number = Allowed();
        Run($"UPDATE added_modules SET rights = 0 WHERE number = {number};");
        Run("CREATE TRIGGER no_room BEFORE UPDATE ON added_modules BEGIN SELECT RAISE(ABORT, 'no room'); END;");
        Restart();
        Run("DROP TRIGGER no_room;");

        _modules.SetCameras(number, ["dune"]);

        Assert.False(_store.List().Single(each => each.Number == number).Allowed);
        Assert.False(Now(number).Allowed);
    }

    [Fact]
    public void Manifests_that_change_something_are_written_ten_at_once_and_then_one_a_minute()
    {
        long number = _store.Add(_ann).Module.Number;
        Assert.Null(Send(number, Text()).Wait);
        int heard = 0;

        // The same again costs nothing, however often.
        for (int i = 0; i < 30; i++)
        {
            Assert.Null(Send(number, Text()).Wait);
        }

        for (int i = 1; i < 10; i++)
        {
            Assert.Null(Send(number, Text(version: $"0.2.{i}")).Wait);
        }

        string held = Now(number).ToString();
        int told = _told;
        _modules.Changed += _ => heard++;
        for (int i = 0; i < 50; i++)
        {
            ModuleAnswer refused = Send(number, Text(version: $"0.3.{i}"));
            Assert.Equal((TimeSpan.FromMinutes(1), null, 0), (refused.Wait, refused.Refusal, refused.Problems.Count));
        }

        Assert.Equal((held, told, 0), (Now(number).ToString(), _told, heard));
        Assert.Null(Send(number, Text(version: "0.2.9")).Wait);

        // Another module has its own.
        Assert.Null(Send(_store.Add(_ann).Module.Number, Text(id: "window_contact")).Wait);

        _time.Advance(TimeSpan.FromSeconds(40));
        Assert.Equal(TimeSpan.FromSeconds(20), Send(number, Text(version: "0.4.0")).Wait);
        _time.Advance(TimeSpan.FromSeconds(20));
        Assert.Null(Send(number, Text(version: "0.4.0")).Wait);
        Assert.Equal("0.4.0", Now(number).Asked!.Version);
        Assert.Equal(TimeSpan.FromMinutes(1), Send(number, Text(version: "0.4.1")).Wait);

        // All ten are back after ten quiet minutes, and no more than ten.
        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal(10, Enumerable.Range(0, 15).Count(i => Send(number, Text(version: $"0.5.{i}")).Wait is null));
    }

    [Fact]
    public async Task Two_manifests_at_once_do_not_share_the_last_place()
    {
        long number = _store.Add(_ann).Module.Number;
        for (int i = 0; i < 10; i++)
        {
            Send(number, Text(version: $"0.2.{i}"));
        }

        for (int round = 0; round < 10; round++)
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            int told = _told;
            using var together = new Barrier(2);
            Task<ModuleAnswer> SendLater(int which) => Task.Run(() =>
            {
                together.SignalAndWait(TimeSpan.FromSeconds(30));
                return Send(number, Text(version: $"1.{round}.{which}"));
            });
            ModuleAnswer[] answers = await Task.WhenAll(SendLater(0), SendLater(1)).WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal((1, told + 1), (answers.Count(answer => answer.Wait is null), _told));
        }
    }

    [Fact]
    public void Mistakes_are_always_answered_and_wake_no_one_more_often_than_that()
    {
        long number = _store.Add(_ann).Module.Number;
        string source = ModuleSource.Of(number);
        int told = _told, heard = 0;
        _modules.Changed += _ => heard++;

        for (int i = 0; i < 40; i++)
        {
            ModuleAnswer answer = Send(number, Text(kind: i % 2 == 0 ? "Door Open" : "door_open", version: i % 2 == 0 ? "0.1.0" : "one"));

            Assert.Equal(i % 2 == 0 ? "events[0].kind" : "version", Assert.Single(answer.Problems).Path);
            Assert.Equal(answer.Problems, _modules.Look(source)!.Mistakes);
        }

        Assert.Equal((10, told), (heard, _told));
    }

    [Fact]
    public void A_manifest_with_mistakes_changes_nothing_and_answers_them()
    {
        long number = Allowed();
        string before = Now(number).ToString();

        ModuleAnswer answer = Send(number, Text(kind: "Door Open"));

        Assert.Equal("events[0].kind", Assert.Single(answer.Problems).Path);
        Assert.Null(answer.Refusal);
        Assert.Equal(before, answer.Module.ToString());
        Assert.Equal(before, Now(number).ToString());
    }

    [Fact]
    public void Another_id_is_refused_and_changes_nothing()
    {
        long number = Allowed();

        ModuleAnswer answer = Send(number, Text(id: "window_contact"));

        Assert.NotNull(answer.Refusal);
        Assert.Equal("door_contact", Now(number).Manifest!.Id);
        Assert.Null(Now(number).Asked);
    }

    [Fact]
    public void A_module_goes_on_sending_its_manifest_when_a_later_Bullseye_has_a_module_of_its_id()
    {
        long number = Allowed();
        Restart("door_contact", "plates");

        Assert.Empty(Send(number, Text(version: "0.2.0")).Problems);
        Assert.Equal("0.2.0", Now(number).Manifest!.Version);

        // A new one may not take it, nor this one another's.
        Assert.Equal("id", Assert.Single(Send(Added(), Text()).Problems).Path);
        Assert.Equal("id", Assert.Single(Send(number, Text(id: "plates")).Problems).Path);
    }

    [Fact]
    public void Old_kinds_keep_their_order_over_restarts_and_do_not_grow_without_end()
    {
        long number = Allowed(Text(kind: "kind_0"));
        for (int i = 1; i <= 60; i++)
        {
            if (i % 20 == 0)
            {
                Restart();
            }

            Send(number, Text(kind: $"kind_{i}"));
            _time.Advance(ManifestAllowance.Every);
        }

        Assert.Equal(Enumerable.Range(20, 40).Select(i => $"kind_{i}"), Now(number).OldKinds.Keys);
    }

    [Fact]
    public void Two_modules_of_one_name_are_told_apart_and_their_groups_stand_in_the_order_they_were_added()
    {
        long first = Allowed();
        _time.Advance(TimeSpan.FromMinutes(1));
        long second = Allowed();

        Assert.Equal(["Door contact", "Door contact 2"], Groups());
        Assert.Equal([ModuleSource.Of(first), ModuleSource.Of(second)], _modules.FilterGroups.OrderBy(group => group.Order).Select(group => group.Id));
        Assert.All(_modules.FilterGroups, group => Assert.InRange(group.Order, 221, 299));
    }

    [Fact]
    public void Broken_words_from_one_module_do_not_hide_the_others()
    {
        long broken = Allowed(), whole = Allowed(Text(name: "Window contact"));
        Run($"UPDATE added_modules SET manifest = 'not json', old_kinds = '[' WHERE number = {broken};");

        _modules.SetCameras(whole, ["pantry"]);

        Assert.Equal(["Window contact"], Groups());
        Assert.True(_modules.IsOn(ModuleSource.Of(whole)));
        Assert.Equal(2, _modules.All.Count);
    }

    [Fact]
    public void What_is_done_to_no_module_or_one_being_removed_is_refused()
    {
        long gone = Allowed();
        _store.Change(gone, module => module with { Stage = ModuleStage.Removing });
        string before = Now(gone).ToString();

        foreach (long number in new[] { gone, 1 })
        {
            Assert.Throws<KeyNotFoundException>(() => Send(number, Text()));
            Assert.Throws<KeyNotFoundException>(() => _modules.Allow(number, 1, null, _ann));
            Assert.Throws<KeyNotFoundException>(() => _modules.NotNow(number, 1));
            Assert.Throws<KeyNotFoundException>(() => _modules.SetOn(number, false));
            Assert.Throws<KeyNotFoundException>(() => _modules.SetCameras(number, null));
        }

        Assert.Equal(before, Now(gone).ToString());
    }

    /// <summary>A server with an allowed module that has a filter, as the list of filters shows it to an administrator.</summary>
    private static async Task<(ControlHostFixture Host, AddedModules Modules, long Number, Func<Task<(bool Filter, bool Group)>> ShownAsync)> ServerAsync()
    {
        ControlHostFixture host = await FiltersApiTests.HostAsync();
        AddedModuleStore store = host.Services.GetRequiredService<AddedModuleStore>();
        AddedModules modules = host.Services.GetRequiredService<AddedModules>();
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers().First(user => user.Role == Role.Admin);
        store.SetDeveloperMode(true);
        long number = store.Add(admin).Module.Number;
        modules.Receive(number, Encoding.UTF8.GetBytes(Text()));
        string filter = await FiltersApiTests.MakeAsync(host.Client, "Door opened", "public");
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE filters SET module = '{ModuleSource.Of(number)}', owner_user_id = NULL WHERE id = '{filter}';";
            return command.ExecuteNonQuery();
        });

        async Task<(bool, bool)> ShownAsync()
        {
            JsonElement list = await FiltersApiTests.JsonOf(await host.Client.GetAsync(FiltersApiTests.Filters));
            JsonElement[] listed = [.. list.GetProperty("filters").EnumerateArray().Where(each => each.GetProperty("id").GetString() == filter)];
            Assert.All(listed, each => Assert.Equal(ModuleSource.Of(number), each.GetProperty("group").GetString()));
            return (listed.Length == 1, list.GetProperty("groups").EnumerateArray().Any(group => group.GetProperty("id").GetString() == ModuleSource.Of(number)));
        }

        return (host, modules, number, ShownAsync);
    }

    [Fact]
    public async Task A_module_shows_up_without_a_restart()
    {
        (ControlHostFixture host, AddedModules modules, long number, Func<Task<(bool, bool)>> shownAsync) = await ServerAsync();
        await using ControlHostFixture server = host;
        string source = ModuleSource.Of(number);
        FilterListGroup[] InGroups() => [.. host.Services.GetRequiredService<FilterListGroups>().Shown(host.Services)];
        Assert.Equal((false, false), await shownAsync());
        Assert.DoesNotContain(InGroups(), group => group.Id == source);

        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers().First(user => user.Role == Role.Admin);
        modules.Allow(number, 1, null, admin);

        Assert.True(ModuleFilters.On(host.Services)(source));
        Assert.Equal("Door contact", Assert.Single(InGroups(), group => group.Id == source).Label);
        Assert.Equal((true, true), await shownAsync());
    }

    [Fact]
    public async Task A_module_that_is_off_hides_its_filters_as_a_built_in_one_does()
    {
        (ControlHostFixture host, AddedModules modules, long number, Func<Task<(bool, bool)>> shownAsync) = await ServerAsync();
        await using ControlHostFixture server = host;
        modules.Allow(number, 1, null, host.Services.GetRequiredService<AccountStore>().ListUsers().First(user => user.Role == Role.Admin));

        modules.SetOn(number, false);
        Assert.Equal((false, false), await shownAsync());
        Assert.False(ModuleFilters.On(host.Services)(ModuleSource.Of(number)));

        modules.SetOn(number, true);
        Assert.Equal((true, true), await shownAsync());

        host.Services.GetRequiredService<AddedModuleStore>().SetDeveloperMode(false);
        Assert.Equal((false, false), await shownAsync());
    }

    [Fact]
    public async Task The_server_has_the_list_from_its_start_and_refuses_the_id_of_a_built_in_module()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddedModuleStore store = host.Services.GetRequiredService<AddedModuleStore>();
        AddedModules modules = host.Services.GetRequiredService<AddedModules>();
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single();

        long number = store.Add(admin).Module.Number;

        Assert.NotNull(modules.Find(ModuleSource.Of(number)));
        Assert.Equal("id", Assert.Single(modules.Receive(number, Encoding.UTF8.GetBytes(Text(id: "plates"))).Problems).Path);
    }
}
