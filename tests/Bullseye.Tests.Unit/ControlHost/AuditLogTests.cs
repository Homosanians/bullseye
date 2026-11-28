using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Http;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class AuditLogTests
{
    private static AuditEntry Entry(string description = "Ann watched Gate, main stream.", string action = AuditActions.LiveViewed) =>
        new(action, "done", "user", "u1", "Ann", "gate", null, description, "192.0.2.10");

    private static AuditQuery All(int limit = 1000) => new(null, null, null, null, null, null, null, limit);

    private sealed class Rig : IDisposable
    {
        private readonly ControlDatabase _control;

        public Rig()
        {
            Logs = new LogsHarness();
            _control = ControlDatabase.Open(Path.Combine(Logs.Directory.Path, ControlDatabase.FileName));
            Settings = new SettingsStore(_control, Logs.Time, Logs.Meter);
            Log = new AuditLog(Logs.Audit, Settings, Logs.Time, Logs.Loggers, Logs.Meter);
        }

        public LogsHarness Logs { get; }

        public SettingsStore Settings { get; }

        public AuditLog Log { get; }

        public void Dispose()
        {
            Log.Dispose();
            _control.Dispose();
            Logs.Dispose();
        }
    }

    [Fact]
    public async Task Entries_are_written_in_batches_not_one_transaction_each()
    {
        using var rig = new Rig();
        await rig.Log.StartAsync(CancellationToken.None);

        for (int n = 0; n < 500; n++)
        {
            rig.Log.Write(Entry($"Entry {n}."));
        }

        await rig.Log.StopAsync(CancellationToken.None);

        Assert.InRange(rig.Logs.Audit.Transactions, 1, 3);
        Assert.Equal(500, rig.Logs.Audit.List(All()).Count);
    }

    [Fact]
    public async Task Entries_with_the_same_fold_key_within_the_window_become_one_row_with_a_count()
    {
        using var rig = new Rig();
        await rig.Log.StartAsync(CancellationToken.None);
        AuditEntry refused = Entry("Ann was refused Gate's playback.", AuditActions.AccessRefused) with { Outcome = "refused", FoldKey = "u1|gate|playback", FoldWithin = TimeSpan.FromMinutes(1) };

        rig.Log.Write(refused);
        rig.Logs.Time.Advance(TimeSpan.FromSeconds(20));
        rig.Log.Write(refused);
        rig.Logs.Time.Advance(TimeSpan.FromSeconds(20));
        rig.Log.Write(refused);
        rig.Log.Write(Entry("Another thing."));
        await rig.Log.StopAsync(CancellationToken.None);

        IReadOnlyList<StoredAudit> rows = rig.Logs.Audit.List(All());
        Assert.Equal(2, rows.Count);
        StoredAudit folded = Assert.Single(rows, row => row.Action == AuditActions.AccessRefused);
        Assert.Equal(3, folded.Count);
        Assert.Equal("refused", folded.Outcome);
    }

    [Fact]
    public void A_fold_goes_on_in_the_next_batch_and_ends_with_its_window()
    {
        using var harness = new LogsHarness();
        AuditEntry refused = Entry("Refused.", AuditActions.AccessRefused) with { FoldKey = "k", FoldWithin = TimeSpan.FromMinutes(1) };
        DateTimeOffset t0 = harness.Time.GetUtcNow();

        harness.Audit.Append([refused with { At = t0 }], t0);
        harness.Audit.Append([refused with { At = t0.AddSeconds(30) }], t0.AddSeconds(30));
        harness.Audit.Append([refused with { At = t0.AddSeconds(61) }], t0.AddSeconds(61));

        // The third came after the window of the first: a row of its own, with a window of its own.
        Assert.Equal([1, 2], harness.Audit.List(All()).Select(row => row.Count).Order());
        harness.Audit.Append([refused with { At = t0.AddSeconds(90) }], t0.AddSeconds(90));
        Assert.Equal([2, 2], harness.Audit.List(All()).Select(row => row.Count).Order());
    }

    [Fact]
    public void An_entry_without_a_fold_key_is_never_folded()
    {
        using var harness = new LogsHarness();

        harness.Audit.Append([Entry(), Entry(), Entry()], harness.Time.GetUtcNow());

        Assert.Equal(3, harness.Audit.List(All()).Count);
    }

    [Fact]
    public void A_full_queue_drops_and_counts_and_never_blocks_the_caller()
    {
        // Not started: nothing takes entries off the queue, so it fills.
        using var rig = new Rig();
        var clock = Stopwatch.StartNew();

        for (int n = 0; n < AuditLog.QueueLength + 25; n++)
        {
            rig.Log.Write(Entry());
        }

        clock.Stop();
        Assert.Equal(25, rig.Log.Dropped);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Contains(rig.Logs.Logs.Lines, line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning && line.Message.Contains("audit queue", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stopping_flushes_what_waits()
    {
        using var rig = new Rig();
        await rig.Log.StartAsync(CancellationToken.None);
        rig.Log.Write(Entry("One."));
        rig.Log.Write(Entry("Two."));

        // The clock is not moved: the two seconds have not passed, so only a stop can write them.
        Assert.Empty(rig.Logs.Audit.List(All()));
        await rig.Log.StopAsync(CancellationToken.None);

        Assert.Equal(["Two.", "One."], rig.Logs.Audit.List(All()).Select(row => row.Description));
    }

    [Fact]
    public async Task A_batch_is_written_when_its_two_seconds_have_passed()
    {
        using var rig = new Rig();
        await rig.Log.StartAsync(CancellationToken.None);
        rig.Log.Write(Entry("One."));
        // The writer starts its two seconds when it takes the first entry; the purge's timer was set at the start.
        var written = new TaskCompletionSource();
        rig.Logs.Audit.Committed = () => written.TrySetResult();
        while (await rig.Logs.Time.NextDelayAsync() != AuditLog.BatchInterval)
        {
        }

        Assert.Equal(0, rig.Logs.Audit.Transactions);
        rig.Logs.Time.Advance(AuditLog.BatchInterval);
        await written.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(["One."], rig.Logs.Audit.List(All()).Select(row => row.Description));

        await rig.Log.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_failure_nobody_expected_loses_that_batch_and_the_writer_goes_on()
    {
        using var rig = new Rig();
        await rig.Log.StartAsync(CancellationToken.None);
        int calls = 0;
        rig.Logs.Audit.BeforeAppend = () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new ArgumentException("Nobody thought of this.");
            }
        };

        // A full batch is written at once, whatever the clock says: the first fails, the second must still be written.
        for (int n = 0; n < AuditLog.MaxBatch; n++)
        {
            rig.Log.Write(Entry($"Lost {n}."));
        }

        for (int n = 0; n < AuditLog.MaxBatch; n++)
        {
            rig.Log.Write(Entry($"Kept {n}."));
        }

        await rig.Log.StopAsync(CancellationToken.None);

        Assert.Equal(AuditLog.MaxBatch, rig.Logs.Audit.List(All()).Count);
        Assert.All(rig.Logs.Audit.List(All()), row => Assert.StartsWith("Kept", row.Description, StringComparison.Ordinal));
        Assert.Single(rig.Logs.Logs.Lines, line => line.Message.Contains("could not be written", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_entry_never_carries_a_value_longer_than_its_limits()
    {
        using var rig = new Rig();
        await rig.Log.StartAsync(CancellationToken.None);

        rig.Log.Write(Entry(new string('d', 500)) with { Target = new string('t', 500), ActorName = new string('n', 500) });
        rig.Log.Write(Entry(new string('d', 300)) with { Target = new string('t', 200) });
        await rig.Log.StopAsync(CancellationToken.None);

        StoredAudit cut = rig.Logs.Audit.List(All())[1];
        Assert.Equal(300, cut.Description.Length);
        Assert.EndsWith("…", cut.Description, StringComparison.Ordinal);
        Assert.Equal(200, cut.Target!.Length);
        Assert.EndsWith("…", cut.Target, StringComparison.Ordinal);
        Assert.True(cut.ActorName!.Length <= 200);

        // What fits is left as it is.
        StoredAudit whole = rig.Logs.Audit.List(All())[0];
        Assert.Equal(new string('d', 300), whole.Description);
        Assert.Equal(new string('t', 200), whole.Target);
    }

    [Fact]
    public void A_cut_never_splits_a_character_outside_the_basic_plane()
    {
        string text = new string('a', 298) + "😀😀";

        string cut = AuditLog.Limit(text, 300);

        Assert.Equal(299, cut.Length);
        Assert.EndsWith("…", cut, StringComparison.Ordinal);
        Assert.False(char.IsHighSurrogate(cut[^2]));
    }

    [Fact]
    public void The_purge_removes_rows_older_than_the_setting_and_reads_it_at_each_run()
    {
        using var rig = new Rig();
        DateTimeOffset now = rig.Logs.Time.GetUtcNow();
        rig.Logs.Audit.Append([Entry("Old.") with { At = now.AddDays(-40) }, Entry("Middle.") with { At = now.AddDays(-20) }, Entry("New.") with { At = now.AddDays(-1) }], now);

        rig.Log.PurgeNow();
        Assert.Equal(3, rig.Logs.Audit.List(All()).Count);

        Assert.True(rig.Settings.UpdateGlobal(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "logs.audit_days": 30 }""")!).IsSaved);
        rig.Log.PurgeNow();
        Assert.Equal(["New.", "Middle."], rig.Logs.Audit.List(All()).Select(row => row.Description));
    }

    [Fact]
    public void The_purge_keeps_at_most_the_newest_rows_beyond_the_age()
    {
        using var harness = new LogsHarness();
        harness.Audit.Append([.. Enumerable.Range(0, 10).Select(n => Entry($"Row {n}."))], harness.Time.GetUtcNow());

        int removed = harness.Audit.Purge(harness.Time.GetUtcNow().AddYears(-1), keepAtMost: 4);

        Assert.Equal(6, removed);
        Assert.Equal(["Row 9.", "Row 8.", "Row 7.", "Row 6."], harness.Audit.List(All()).Select(row => row.Description));
    }

    [Fact]
    public void A_list_is_filtered_and_pages_by_id()
    {
        using var harness = new LogsHarness();
        DateTimeOffset t0 = harness.Time.GetUtcNow();
        harness.Audit.Append(
        [
            Entry("a") with { At = t0 },
            Entry("b", AuditActions.SignIn) with { ActorName = "Bob", ActorId = "u2", CameraId = null, At = t0.AddMinutes(1) },
            Entry("c") with { Outcome = "refused", At = t0.AddMinutes(2) },
        ], t0);

        Assert.Equal(["c", "b", "a"], harness.Audit.List(All()).Select(row => row.Description));
        Assert.Equal(["b"], harness.Audit.List(All() with { Actor = "Bob" }).Select(row => row.Description));
        Assert.Equal(["b"], harness.Audit.List(All() with { Actor = "u2" }).Select(row => row.Description));
        Assert.Equal(["b"], harness.Audit.List(All() with { Action = AuditActions.SignIn }).Select(row => row.Description));
        Assert.Equal(["c"], harness.Audit.List(All() with { Outcome = "refused" }).Select(row => row.Description));
        Assert.Equal(["c", "a"], harness.Audit.List(All() with { CameraId = "gate" }).Select(row => row.Description));
        Assert.Equal(["b"], harness.Audit.List(All() with { From = t0.AddMinutes(1), To = t0.AddMinutes(2) }).Select(row => row.Description));
        long second = harness.Audit.List(All())[1].Id;
        Assert.Equal(["a"], harness.Audit.List(All() with { BeforeId = second }).Select(row => row.Description));
    }

    [Fact]
    public void The_names_of_what_is_audited_are_the_contracts_and_each_is_a_lower_case_word_with_underscores()
    {
        Assert.Equal(47, AuditActions.All.Count);
        // 1h D11: a person's delete is told as its start and its end, after the identity changes; 1h Task 16b: a merge right after.
        Assert.Equal(["identity_changed", "identity_delete_started", "identity_deleted", "identity_merged"], AuditActions.All.SkipWhile(name => name != "identity_changed").Take(4));
        Assert.Equal(AuditActions.All.Count, AuditActions.All.Distinct().Count());
        Assert.All(AuditActions.All, name => Assert.Matches("^[a-z]+(_[a-z]+)*$", name));
        Assert.Equal(["sign_in", "static_place_forgotten"], [AuditActions.All[0], AuditActions.All[^1]]);
        Assert.Equal(["ptz_follow", "footage_deleted", "update_requested", "update_ended", "static_place_forgotten"], AuditActions.All.TakeLast(5));
    }

    [Fact]
    public void A_request_makes_an_entry_with_the_client_address_and_no_user_when_nobody_is_signed_in()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.77");

        AuditEntry entry = context.Audit(AuditActions.SignInRefused, "A sign-in was refused.", outcome: "refused");

        Assert.Equal((AuditActions.SignInRefused, "refused", "user", (string?)null, (string?)null, "192.0.2.77"), (entry.Action, entry.Outcome, entry.ActorKind, entry.ActorId, entry.ActorName, entry.SourceAddress));
    }
}
