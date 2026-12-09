namespace Nst;

/// <summary>Improves retrieval: proposes the grid weight splits that solve more known problems than the current strategy.</summary>
/// <remarks>A candidate is weights and nothing else; the Verifier judges it apart. See contracts/producer-loop.md.</remarks>
public sealed class Producer
{
    /// <summary>Distances to the current strategy this close count as equal.</summary>
    const double Tie = 1e-6;

    readonly IRetrieval retrieval;
    readonly IReadOnlyList<Strategy> grid;

    /// <summary>A Producer that scores through retrieval on the grid of step, which must divide 1.</summary>
    public Producer(IRetrieval retrieval, float step) => (this.retrieval, grid) = (retrieval, Grid(step));

    /// <summary>How many steps of step make 1; a step that does not divide 1 throws.</summary>
    public static int Divisions(float step)
    {
        var n = 1d / step;
        return float.IsFinite(step) && step > 0 && step <= 1 && Math.Abs(n - Math.Round(n)) <= 1e-4
            ? (int)Math.Round(n)
            : throw new ArgumentOutOfRangeException(nameof(step), step, "does not divide 1 into whole steps");
    }

    /// <summary>Every split of 1 into Strategy.Width weights on the grid of step, semantic and then keyword weight ascending.</summary>
    public static IReadOnlyList<Strategy> Grid(float step)
    {
        var n = Divisions(step);
        return [.. from s in Enumerable.Range(0, n + 1)
                   from k in Enumerable.Range(0, n + 1 - s)
                   select new Strategy((float)((double)s / n), (float)((double)k / n), (float)((double)(n - s - k) / n))];
    }

    /// <summary>The grid strategies that solve more of problems than current, most solved first, nearest to current among equals.</summary>
    public IReadOnlyList<Strategy> Propose(IReadOnlyList<Problem> problems, Strategy current)
    {
        // One call, so one GPU pass scores the current strategy and the whole grid.
        var retrieved = retrieval.Retrieve(problems, [current, .. grid]);
        if (retrieved.Length != grid.Count + 1 || retrieved.Any(s => s.Length != problems.Count))
            throw new InvalidOperationException("the retrieval did not answer one list per strategy and problem");
        var solved = retrieved.Select(s => problems.Where((p, i) => p.Relevant.All(s[i].Contains)).Count()).ToArray();
        double Distance(Strategy c) => c.Weights.Zip(current.Weights).Sum(w => Math.Abs((double)w.First - w.Second));
        var better = grid.Select((c, i) => (Candidate: c, Order: i, Solved: solved[i + 1], Distance: Distance(c)))
            .Where(x => x.Solved > solved[0]).ToList();
        // Within one solved count, distances within Tie of the first distance of a tier share that tier, so float error never splits a tie.
        var tiers = new Dictionary<int, int>();
        foreach (var level in better.GroupBy(x => x.Solved))
        {
            var (tier, start) = (-1, double.NegativeInfinity);
            foreach (var x in level.OrderBy(x => x.Distance))
            {
                if (x.Distance - start > Tie) (tier, start) = (tier + 1, x.Distance);
                tiers[x.Order] = tier;
            }
        }
        return [.. better.OrderByDescending(x => x.Solved).ThenBy(x => tiers[x.Order]).ThenBy(x => x.Order).Select(x => x.Candidate)];
    }
}
