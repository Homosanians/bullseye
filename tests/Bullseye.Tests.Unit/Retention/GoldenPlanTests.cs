using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// The plans of 400 seeds under each strategy, recorded on the planner as it was before the cell caps
/// (<c>Golden/plans-before-cells.txt</c>): a camera that sets no cap plans exactly as it did, deletion for deletion, alert for alert.
/// <para>
/// The file is written, in the source tree, only when <c>BULLSEYE_WRITE_GOLDEN=1</c>; otherwise it is read, and a missing file fails.
/// Writing it again is for a planner change that means to change what is deleted, and that change must say so.
/// </para>
/// </summary>
public class GoldenPlanTests
{
    private const int Seeds = 400;
    private const string FileName = "plans-before-cells.txt";

    private static readonly Lazy<Dictionary<(int Seed, string Strategy), string>> GoldenFile = new(Load);

    public static TheoryData<int, string> Cases
    {
        get
        {
            var data = new TheoryData<int, string>();
            foreach (string strategy in Strategies)
            {
                for (int seed = 1; seed <= Seeds; seed++)
                {
                    data.Add(seed, strategy);
                }
            }

            return data;
        }
    }

    private static string[] Strategies => ["days", "space"];

    private static Dictionary<(int Seed, string Strategy), string> Golden => GoldenFile.Value;

    [Theory]
    [MemberData(nameof(Cases))]
    public void Plans_with_every_cell_cap_unset_match_the_recorded_golden(int seed, string strategy)
    {
        Assert.Equal(Golden[(seed, strategy)], Fingerprint(PlanOf(seed, strategy)));
    }

    [Fact]
    public void The_space_seeds_reach_expiry_pressure_and_event_footage()
    {
        // A golden of plans that delete nothing would prove nothing.
        var reasons = new Dictionary<DeletionReason, int>();
        int eventDeletions = 0;
        int deleting = 0;
        for (int seed = 1; seed <= Seeds; seed++)
        {
            RetentionPlan plan = PlanOf(seed, "space");
            deleting += plan.Deletions.Count > 0 ? 1 : 0;
            eventDeletions += plan.Deletions.Any(d => d.Class == FootageClass.Event) ? 1 : 0;
            foreach (DeletionReason reason in plan.Deletions.Select(d => d.Reason).Distinct())
            {
                reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
            }
        }

        Assert.True(deleting >= 300, $"space plans that delete: {deleting}");
        Assert.True(reasons.GetValueOrDefault(DeletionReason.Expired) >= 50, $"space plans that expire: {reasons.GetValueOrDefault(DeletionReason.Expired)}");
        Assert.True(reasons.GetValueOrDefault(DeletionReason.SpacePressure) + reasons.GetValueOrDefault(DeletionReason.OverBudget) >= 100, "space plans under pressure");
        Assert.True(eventDeletions >= 20, $"space plans that delete event footage: {eventDeletions}");
    }

    /// <summary>The SHA-256, in hex, of the plan's deletions, alerts and summary as JSON.</summary>
    internal static string Fingerprint(RetentionPlan plan) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(plan.Deletions) + JsonSerializer.Serialize(plan.Alerts) + JsonSerializer.Serialize(plan.Summary))));

    private static RetentionPlan PlanOf(int seed, string strategy)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy) = strategy == "space" ? PlanFixtures.GenerateSpace(seed) : PlanFixtures.Generate(seed);
        return RetentionPlanner.Plan(snapshot, policy, Footage.Now);
    }

    private static Dictionary<(int Seed, string Strategy), string> Load()
    {
        if (Environment.GetEnvironmentVariable("BULLSEYE_WRITE_GOLDEN") == "1")
        {
            var lines = new StringBuilder();
            foreach (string strategy in Strategies)
            {
                for (int seed = 1; seed <= Seeds; seed++)
                {
                    lines.Append(seed).Append(' ').Append(strategy).Append(' ').Append(Fingerprint(PlanOf(seed, strategy))).Append('\n');
                }
            }

            File.WriteAllText(SourcePath(), lines.ToString());
        }

        string path = Path.Combine(AppContext.BaseDirectory, "Retention", "Golden", FileName);
        string text = Environment.GetEnvironmentVariable("BULLSEYE_WRITE_GOLDEN") == "1" ? File.ReadAllText(SourcePath()) : File.ReadAllText(path);
        var golden = new Dictionary<(int, string), string>();
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = line.Split(' ');
            golden.Add((int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), parts[1]), parts[2]);
        }

        Assert.Equal(Seeds * Strategies.Length, golden.Count);
        return golden;
    }

    private static string SourcePath([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "Golden", FileName);
}
