using System.Text.RegularExpressions;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The statements that ask about the vectors of one track or scene go straight to that owner's rows. Left to choose, SQLite takes the index
/// that starts with the module, and reads every vector the module ever made, once for each owner asked about.
/// </summary>
public sealed partial class VectorOwnerPlanTests
{
    public static TheoryData<string, string> Statements => new()
    {
        { "the sweep's tracks by hour", CatchUpStore.TrackHoursSql },
        { "the sweep's tracks to queue", CatchUpStore.MissingObjectsSql },
        { "the sweep's tracks read from the sub stream", CatchUpStore.SubReadObjectsSql },
        { "a track's vectors counted", EnrichmentStore.VectorCountSql },
        { "a track's vectors replaced", EnrichmentStore.DeleteVectorsSql },
        { "a track's sub stream vectors replaced", EnrichmentStore.DeleteVectorsSql + " AND stream = 'sub'" },
        { "the newest model of an owner", EmbeddingStore.NewestModelSql },
        { "a camera's described tracks at a mask change", MaskChangeHandler.DescribedSql },
        { "the faces of tracks", FaceSightingStore.FacesOfSql },
    };

    [Theory]
    [MemberData(nameof(Statements))]
    public void The_vectors_of_an_owner_are_found_by_the_owner(string what, string sql)
    {
        using var logs = new LogsHarness();

        string[] plan = Plan(logs, sql);

        string[] vectors = [.. plan.Where(step => step.Contains(" INDEX embeddings_", StringComparison.Ordinal) && !step.Contains("embeddings_from_sub", StringComparison.Ordinal))];
        Assert.True(vectors.Length > 0, $"{what}: no step reads the vectors by an index\n{string.Join('\n', plan)}");
        Assert.DoesNotContain(plan, step => VectorScan().IsMatch(step));
        Assert.All(vectors, step => Assert.Contains("embeddings_by_owner (owner_kind=? AND owner_id=?", step, StringComparison.Ordinal));
    }

    private static string[] Plan(LogsHarness logs, string sql)
    {
        using SqliteConnection connection = logs.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // The stores' own statements.
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
#pragma warning restore CA2100
        foreach (string name in Parameter().Matches(sql).Select(match => match.Value).Distinct())
        {
            command.Parameters.AddWithValue(name, name is "$labels" or "$objects" ? "[]" : 1L);
        }

        var steps = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            steps.Add(reader.GetString(3));
        }

        return [.. steps];
    }

    /// <summary>A walk over the whole vector table, by its name or by the name the statements give it.</summary>
    [GeneratedRegex(@"^SCAN (embeddings|e|v)\b")]
    private static partial Regex VectorScan();

    [GeneratedRegex(@"\$\w+")]
    private static partial Regex Parameter();
}
