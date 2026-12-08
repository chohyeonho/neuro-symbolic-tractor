using System.Text.Json.Nodes;

namespace Nst;

/// <summary>What the Verifier needs of the Consumer: what each strategy retrieves for each problem, and a knowledge text.</summary>
public interface IRetrieval
{
    /// <summary>The ids each strategy retrieves for each problem: result[s][p] for strategy s and problem p.</summary>
    string[][][] Retrieve(IReadOnlyList<Problem> problems, IReadOnlyList<Strategy> strategies);

    /// <summary>The text of the knowledge with this id.</summary>
    string Text(string id);
}

/// <summary>A verdict on a candidate and the evidence it rests on.</summary>
public sealed record Verdict(bool Approved, JsonObject Evidence);

/// <summary>Verifies a Producer's candidate apart from the Producer: Article 0 in Lean, the regression gate, and Jev.</summary>
/// <remarks>The criteria come from this constructor only; a candidate is weights and carries none. See contracts/verification.md.</remarks>
public sealed class Verifier
{
    /// <summary>A Verifier whose criteria are the Lean file, the Lean runner, the judge and the fit floor given here.</summary>
    public Verifier(IRetrieval retrieval, Jev judge, ILeanRunner lean, string leanFile, double fitFloor) =>
        throw new NotImplementedException();

    /// <summary>Article 0's approval rule for a weights change: no regression, strictly more solved, and a fit.</summary>
    public static bool Approve(bool[] before, bool[] after, bool fits) => throw new NotImplementedException();

    /// <summary>Judges candidate against current on the known and held-out problems; never throws for a failed step.</summary>
    public Verdict Verify(IReadOnlyList<Problem> known, IReadOnlyList<Problem> heldOut, Strategy current, Strategy candidate) =>
        throw new NotImplementedException();
}
