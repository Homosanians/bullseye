using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Unit.AiDomain;

public sealed class AssignmentTests
{
    [Fact]
    public void The_hungarian_result_is_the_minimum_cost_on_a_known_matrix()
    {
        // The classic 3 x 3: the minimum is 0->1 (1), 1->0 (2), 2->2 (2) = 5, while the row by row choice costs more.
        float[,] cost =
        {
            { 4f, 1f, 3f },
            { 2f, 0f, 5f },
            { 3f, 2f, 2f },
        };

        var pairs = Assignment.Solve(cost, maxCost: 100f);

        Assert.Equal(3, pairs.Count);
        Assert.Equal(5f, pairs.Sum(p => cost[p.Row, p.Column]));
        Assert.Equal([(0, 1), (1, 0), (2, 2)], pairs);
    }

    [Fact]
    public void A_rectangular_matrix_matches_as_many_as_the_smaller_side()
    {
        float[,] cost =
        {
            { 1f, 9f, 9f, 9f },
            { 9f, 1f, 9f, 9f },
        };

        var pairs = Assignment.Solve(cost, maxCost: 100f);

        Assert.Equal([(0, 0), (1, 1)], pairs);
    }

    [Fact]
    public void Pairs_over_the_maximum_cost_are_left_unmatched()
    {
        float[,] cost =
        {
            { 0.1f, 0.9f },
            { 0.9f, 0.95f },
        };

        var pairs = Assignment.Solve(cost, maxCost: 0.8f);

        Assert.Equal([(0, 0)], pairs);
    }

    [Fact]
    public void An_empty_matrix_gives_no_pairs()
    {
        Assert.Empty(Assignment.Solve(new float[0, 3], maxCost: 1f));
        Assert.Empty(Assignment.Solve(new float[3, 0], maxCost: 1f));
    }

    [Fact]
    public void Equal_costs_give_the_same_pairs_every_time()
    {
        float[,] cost = { { 0.5f, 0.5f }, { 0.5f, 0.5f } };
        var big = new float[65, 65];
        for (int r = 0; r < 65; r++)
        {
            for (int c = 0; c < 65; c++)
            {
                big[r, c] = 0.5f;
            }
        }

        Assert.Equal(Assignment.Solve(cost, 1f), Assignment.Solve(cost, 1f));
        Assert.Equal(2, Assignment.Solve(cost, 1f).Count);
        Assert.Equal(Enumerable.Range(0, 65).Select(i => (i, i)), Assignment.Solve(big, 1f));
    }

    [Fact]
    public void A_nan_or_infinite_cost_is_never_matched()
    {
        float[,] cost =
        {
            { float.NaN, 0.1f },
            { 0.1f, float.PositiveInfinity },
        };

        Assert.Equal([(0, 1), (1, 0)], Assignment.Solve(cost, 0.8f));
        Assert.Empty(Assignment.Solve(new float[,] { { float.NaN, float.PositiveInfinity } }, 0.8f));

        var big = new float[65, 65];
        for (int r = 0; r < 65; r++)
        {
            for (int c = 0; c < 65; c++)
            {
                big[r, c] = float.NaN;
            }
        }

        Assert.Empty(Assignment.Solve(big, 0.8f));
    }

    [Fact]
    public void Past_sixty_four_rows_the_greedy_result_is_used()
    {
        // Rows 0 and 1 are a trap for greedy: it takes the cheapest pair (0,0) and is left with (1,1) at 100,
        // where the minimum is (0,1) + (1,0) = 4. Every other row has its own cheap column.
        float[,] Build(int size)
        {
            var cost = new float[size, size];
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++)
                {
                    cost[r, c] = r >= 2 && r == c ? 1f : 150f;
                }
            }

            cost[0, 0] = 1f;
            cost[0, 1] = 2f;
            cost[1, 0] = 2f;
            cost[1, 1] = 100f;
            return cost;
        }

        var exact = Assignment.Solve(Build(64), maxCost: 200f);
        var greedy = Assignment.Solve(Build(65), maxCost: 200f);

        Assert.Contains((0, 1), exact);
        Assert.Contains((1, 0), exact);
        Assert.Contains((0, 0), greedy);
        Assert.Contains((1, 1), greedy);
        Assert.Equal(65, greedy.Count);
    }
}
