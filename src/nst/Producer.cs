namespace Nst;

/// <summary>Improves capability: searches strategy weights for candidates that solve more than the current strategy.</summary>
/// <remarks>It writes no code and touches no criterion; a candidate is only weights, and the Verifier judges it on its own.</remarks>
public static class Producer
{
    /// <summary>Every weight split on a grid of tenths, scored on all problems in one GPU pass; better ones first, nearest to current first among equals.</summary>
    public static IReadOnlyList<Strategy> Propose(Consumer consumer, IReadOnlyList<Problem> problems, Strategy current)
    {
        var grid = (from s in Enumerable.Range(0, 11) from k in Enumerable.Range(0, 11 - s)
                    select new Strategy(s / 10f, k / 10f, (10 - s - k) / 10f)).Prepend(current).ToList();
        var solved = consumer.Solved(problems, grid).Select(row => row.Count(x => x)).ToArray();
        float Distance(Strategy c) => Math.Abs(c.Semantic - current.Semantic) + Math.Abs(c.Keyword - current.Keyword) + Math.Abs(c.Relation - current.Relation);
        return [.. grid.Select((c, i) => (c, n: solved[i])).Skip(1).Where(x => x.n > solved[0])
            .OrderByDescending(x => x.n).ThenBy(x => Distance(x.c)).Select(x => x.c)];
    }
}
