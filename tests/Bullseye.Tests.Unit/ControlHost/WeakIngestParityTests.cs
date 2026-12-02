using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Weak detections at the ingest: the same changes of the camera's tracks, with weak tracks' changes interleaved or not, make the same review items,
/// alerts, pushes and object links. A weak track here enters the alert zone and stands where the strong one walks.
/// </summary>
public sealed class WeakIngestParityTests
{
    private static TrackChange[][] Steps(AlertWalk walk, bool withWeak)
    {
        TrackChange Weak(string phase, int n, string[]? entered = null, bool ended = false)
        {
            TrackChange change = walk.Track(phase, n, entered: entered, ended: ended);
            change.Weak = true;
            change.MaxScore = 0.25;
            return change;
        }

        TrackChange[][] strong =
        [
            [walk.Track("confirmed", 1)],
            [walk.Track("updated", 1, entered: [AlertWalk.GateZone])],
            [walk.Track("confirmed", 2, label: "vehicle", entered: [AlertWalk.DriveZone])],
            [walk.Track("updated", 1), walk.Track("ended", 2, label: "vehicle", ended: true)],
            [walk.Track("ended", 1, ended: true)],
        ];
        TrackChange[][] weak =
        [
            [Weak("confirmed", 1_000_001)],
            [Weak("updated", 1_000_001, entered: [AlertWalk.GateZone]), Weak("confirmed", 1_000_002, entered: [AlertWalk.PorchZone])],
            [Weak("updated", 1_000_001)],
            [Weak("ended", 1_000_002, ended: true)],
            [Weak("ended", 1_000_001, ended: true)],
        ];
        return withWeak ? [.. strong.Zip(weak, (s, w) => (TrackChange[])[.. w, .. s])] : strong;
    }

    private static async Task<string[]> Run(bool withWeak)
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        foreach (TrackChange[] step in Steps(walk, withWeak))
        {
            await walk.WalkAsync(step);
            walk.Host.Time.Advance(TimeSpan.FromSeconds(2));
        }

        LogDatabase logs = walk.Host.Services.GetRequiredService<LogDatabase>();
        string[] Read(string sql)
        {
            using SqliteConnection connection = logs.Connect();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            using SqliteDataReader reader = command.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add(string.Join('|', values));
            }

            return [.. rows];
        }

        return
        [
            .. Read("SELECT start_ms, end_ms, severity FROM review_items ORDER BY start_ms, id;").Select(row => "item " + row),
            .. Read("SELECT m.rule_name, m.trigger, m.zones, m.pushed, substr(o.track_id, -10) FROM alert_matches m JOIN objects o ON o.id = m.object_id ORDER BY m.start_ms, m.rule_name;").Select(row => "alert " + row),
            .. Read("SELECT substr(a.track_id, -10), substr(b.track_id, -10), l.reason FROM object_links l JOIN objects a ON a.id = l.object_id_a JOIN objects b ON b.id = l.object_id_b ORDER BY 1, 2;").Select(row => "link " + row),
            .. Read("SELECT substr(track_id, -10), label, start_ms, end_ms, zones_entered, review_item_id IS NOT NULL FROM objects WHERE weak = 0 ORDER BY track_id;").Select(row => "object " + row),
            .. walk.Push.Calls.Select(call => $"push {call.Notice.Phase} {call.Notice.Title}"),
        ];
    }

    [Fact]
    public async Task The_same_strong_changes_make_the_same_items_alerts_pushes_and_links_with_weak_ones_between_them_or_not()
    {
        string[] without = await Run(withWeak: false);
        string[] with = await Run(withWeak: true);

        Assert.Contains(without, row => row.StartsWith("alert ", StringComparison.Ordinal));
        Assert.Contains(without, row => row.StartsWith("push ", StringComparison.Ordinal));
        Assert.Equal(without, with);
    }
}
