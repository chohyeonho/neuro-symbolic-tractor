namespace Nst;

/// <summary>Improves capability: searches strategy weights for candidates that solve more than the current strategy.</summary>
/// <remarks>It writes no code and touches no criterion; a candidate is only weights, and the Verifier judges it on its own.</remarks>
public sealed class Producer(Consumer consumer, float step)
{
    /// <summary>Every weight split on a grid of the given step, scored on problems in one GPU pass; better ones first, nearest to current first among equals.</summary>
    public IReadOnlyList<Strategy> Propose(IReadOnlyList<Problem> problems, Strategy current)
    {
        var n = (int)Math.Round(1 / step);
        var grid = (from s in Enumerable.Range(0, n + 1) from k in Enumerable.Range(0, n + 1 - s)
                    select new Strategy(s / (float)n, k / (float)n, (n - s - k) / (float)n)).Prepend(current).ToList();
        var solved = consumer.Solved(problems, grid).Select(row => row.Count(x => x)).ToArray();
        float Distance(Strategy c) => c.Weights.Zip(current.Weights).Sum(w => Math.Abs(w.First - w.Second));
        return [.. grid.Select((c, i) => (c, n: solved[i])).Skip(1).Where(x => x.n > solved[0])
            .OrderByDescending(x => x.n).ThenBy(x => Distance(x.c)).Select(x => x.c)];
    }
}
