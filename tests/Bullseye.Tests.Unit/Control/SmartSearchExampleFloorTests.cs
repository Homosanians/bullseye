using System.Text.Json.Nodes;
using Bullseye.Control.Domain.SmartSearch;

namespace Bullseye.Tests.Unit.Control;

/// <summary>"Find similar": the floor over a search by an example, and what the catalogue's image bands may say.</summary>
public sealed class SmartSearchExampleFloorTests
{
    private static readonly ImageScoreBands Bands = new(0.875, 0.05, 0.90, 0.94);

    private static RankedOwner Owner(string id, float score) => new("object", id, "gate", score, DateTimeOffset.UnixEpoch);

    private static KindAnswer Answer(RankedOwner[] best, params RankedOwner[] top) =>
        new("object", ScoreSpread.Of([]), best, top);

    private static string[] Kept(KindAnswer answer) => [.. ExampleFloor.Keep(answer, Bands).Select(owner => owner.OwnerId)];

    [Fact]
    public void Results_are_kept_within_the_margin_of_the_best()
    {
        RankedOwner[] owners = [Owner("a", 0.96f), Owner("b", 0.92f), Owner("c", 0.90f)];
        Assert.Equal(["a", "b"], Kept(Answer(owners, owners[0])));
    }

    [Fact]
    public void Nothing_under_the_least_is_kept_however_near_the_best()
    {
        RankedOwner[] owners = [Owner("a", 0.88f), Owner("b", 0.87f)];
        Assert.Equal(["a"], Kept(Answer(owners, owners[0])));
    }

    [Fact]
    public void The_best_of_the_scope_sets_the_floor_though_a_filter_left_it_out()
    {
        Assert.Empty(Kept(Answer([Owner("b", 0.90f)], Owner("a", 0.96f))));
    }

    [Fact]
    public void No_scores_keep_nothing() => Assert.Empty(Kept(Answer([])));

    [Fact]
    public void The_sink_passes_objects_other_than_the_example()
    {
        var ranking = new VectorRanking(5);
        var sink = new ExampleSink(ranking, "source", "object");

        sink.Offer("object", "source", "gate", 1f, 0);
        sink.Offer("scene", "s", "gate", 0.99f, 0);
        sink.Offer("object", "other", "gate", 0.9f, 0);

        Assert.Equal("other", Assert.Single(ranking.Top()).OwnerId);
    }

    [Fact]
    public void The_sink_passes_only_the_objects_allowed()
    {
        var ranking = new VectorRanking(5);
        var sink = new ExampleSink(ranking, "source", "object", new HashSet<string> { "same" });

        sink.Offer("object", "other", "gate", 0.99f, 0);
        sink.Offer("object", "same", "gate", 0.9f, 0);

        Assert.Equal("same", Assert.Single(ranking.Top()).OwnerId);
    }

    [Theory]
    [InlineData("""{ "least": 0.8, "margin": 0.05, "good": 0.9, "strong": 0.95 }""", true)]
    [InlineData("""{ "least": 0.8, "margin": 0.05, "good": 0.9 }""", false)]
    [InlineData("""{ "least": 0.95, "margin": 0.05, "good": 0.9, "strong": 0.95 }""", false)]
    [InlineData("""{ "least": 0.8, "margin": 0.05, "good": 0.96, "strong": 0.95 }""", false)]
    [InlineData("""{ "least": 0.8, "margin": 0, "good": 0.9, "strong": 0.95 }""", false)]
    public void Bands_are_taken_only_whole_and_in_order(string json, bool taken) =>
        Assert.Equal(taken, ImageScoreBands.Parse(JsonNode.Parse(json)) is not null);
}
