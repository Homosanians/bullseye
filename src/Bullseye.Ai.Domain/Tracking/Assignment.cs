using System.Buffers;

namespace Bullseye.Ai.Domain.Tracking;

/// <summary>Assigns rows to columns at the least total cost; a pair costing more than the limit is never made.</summary>
public static class Assignment
{
    /// <summary>The largest side for which the exact (Hungarian) method is used; past it the greedy one is.</summary>
    public const int HungarianLimit = 64;

    /// <summary>
    /// The pairs (row, column) that minimise the total cost, up to 64 x 64 (Hungarian method); above that the
    /// cheapest pair is taken first (greedy). Pairs costing more than <paramref name="maxCost"/> are left unmatched.
    /// </summary>
    public static IReadOnlyList<(int Row, int Column)> Solve(float[,] cost, float maxCost)
    {
        var pairs = new List<(int Row, int Column)>();
        Solve(cost, cost.GetLength(0), cost.GetLength(1), maxCost, pairs);
        return pairs;
    }

    /// <summary>The same over the top left <paramref name="rows"/> x <paramref name="columns"/> of a larger, reusable matrix.</summary>
    internal static void Solve(float[,] cost, int rows, int columns, float maxCost, List<(int Row, int Column)> pairs)
    {
        pairs.Clear();
        if (rows == 0 || columns == 0)
        {
            return;
        }

        if (rows > HungarianLimit || columns > HungarianLimit)
        {
            Greedy(cost, rows, columns, maxCost, pairs);
        }
        else
        {
            Hungarian(cost, rows, columns, maxCost, pairs);
        }

        pairs.Sort(static (a, b) => a.Row.CompareTo(b.Row));
    }

    private static void Greedy(float[,] cost, int rows, int columns, float maxCost, List<(int Row, int Column)> pairs)
    {
        var candidates = new List<(float Cost, int Row, int Column)>();
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                if (cost[r, c] <= maxCost)
                {
                    candidates.Add((cost[r, c], r, c));
                }
            }
        }

        candidates.Sort(static (a, b) =>
        {
            int byCost = a.Cost.CompareTo(b.Cost);
            if (byCost != 0)
            {
                return byCost;
            }

            int byRow = a.Row.CompareTo(b.Row);
            return byRow != 0 ? byRow : a.Column.CompareTo(b.Column);
        });

        var rowTaken = new bool[rows];
        var columnTaken = new bool[columns];
        foreach ((_, int row, int column) in candidates)
        {
            if (!rowTaken[row] && !columnTaken[column])
            {
                rowTaken[row] = true;
                columnTaken[column] = true;
                pairs.Add((row, column));
            }
        }
    }

    // The shortest-augmenting-path form with potentials, O(n^3). The matrix is made square by one dummy
    // column per row and one dummy row per column, each costing half the limit: a real pair is then taken
    // exactly when it costs no more than its two unmatched sides together.
    private static void Hungarian(float[,] cost, int rows, int columns, float maxCost, List<(int Row, int Column)> pairs)
    {
        int n = rows + columns;
        double dummy = maxCost / 2.0;
        double forbidden = (2.0 * maxCost) + 1.0;
        var doubles = ArrayPool<double>.Shared;
        var ints = ArrayPool<int>.Shared;
        double[] u = doubles.Rent(n + 1);
        double[] v = doubles.Rent(n + 1);
        double[] minv = doubles.Rent(n + 1);
        int[] p = ints.Rent(n + 1);
        int[] way = ints.Rent(n + 1);
        bool[] used = ArrayPool<bool>.Shared.Rent(n + 1);
        try
        {
            Array.Clear(u, 0, n + 1);
            Array.Clear(v, 0, n + 1);
            Array.Clear(p, 0, n + 1);
            Array.Clear(way, 0, n + 1);

            for (int i = 1; i <= n; i++)
            {
                p[0] = i;
                int j0 = 0;
                Array.Fill(minv, double.PositiveInfinity, 0, n + 1);
                Array.Clear(used, 0, n + 1);
                do
                {
                    used[j0] = true;
                    int i0 = p[j0];
                    double delta = double.PositiveInfinity;
                    int j1 = 0;
                    for (int j = 1; j <= n; j++)
                    {
                        if (used[j])
                        {
                            continue;
                        }

                        double cur = Entry(cost, rows, columns, dummy, forbidden, i0 - 1, j - 1) - u[i0] - v[j];
                        if (cur < minv[j])
                        {
                            minv[j] = cur;
                            way[j] = j0;
                        }

                        if (minv[j] < delta)
                        {
                            delta = minv[j];
                            j1 = j;
                        }
                    }

                    for (int j = 0; j <= n; j++)
                    {
                        if (used[j])
                        {
                            u[p[j]] += delta;
                            v[j] -= delta;
                        }
                        else
                        {
                            minv[j] -= delta;
                        }
                    }

                    j0 = j1;
                }
                while (p[j0] != 0);

                do
                {
                    int j1 = way[j0];
                    p[j0] = p[j1];
                    j0 = j1;
                }
                while (j0 != 0);
            }

            for (int j = 1; j <= columns; j++)
            {
                int i = p[j] - 1;
                if (i >= 0 && i < rows && cost[i, j - 1] <= maxCost)
                {
                    pairs.Add((i, j - 1));
                }
            }
        }
        finally
        {
            doubles.Return(u);
            doubles.Return(v);
            doubles.Return(minv);
            ints.Return(p);
            ints.Return(way);
            ArrayPool<bool>.Shared.Return(used);
        }
    }

    private static double Entry(float[,] cost, int rows, int columns, double dummy, double forbidden, int i, int j)
    {
        if (i < rows)
        {
            if (j < columns)
            {
                float c = cost[i, j];
                return float.IsNaN(c) || c > forbidden ? forbidden : c;
            }

            return dummy;
        }

        return j < columns ? dummy : 0.0;
    }
}
