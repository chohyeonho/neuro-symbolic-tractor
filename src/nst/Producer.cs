namespace Nst;

/// <summary>Improves retrieval: proposes the grid weight splits that solve more known problems than the current strategy.</summary>
/// <remarks>A candidate is weights and nothing else; the Verifier judges it apart. See contracts/producer-loop.md.</remarks>
public sealed class Producer
{
    /// <summary>A Producer that scores through retrieval on the grid of step, which must divide 1.</summary>
    public Producer(IRetrieval retrieval, float step) => throw new NotImplementedException();

    /// <summary>Every split of 1 into Strategy.Width weights on the grid of step, semantic and then keyword weight ascending.</summary>
    public static IReadOnlyList<Strategy> Grid(float step) => throw new NotImplementedException();

    /// <summary>The grid strategies that solve more of problems than current, most solved first, nearest to current among equals.</summary>
    public IReadOnlyList<Strategy> Propose(IReadOnlyList<Problem> problems, Strategy current) => throw new NotImplementedException();
}
