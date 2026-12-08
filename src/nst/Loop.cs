namespace Nst;

/// <summary>Judges a Producer's candidate apart from the Producer, on the known and the held-out problems.</summary>
public interface ICandidateJudge
{
    Verdict Judge(IReadOnlyList<Problem> known, IReadOnlyList<Problem> heldOut, Strategy current, Strategy candidate);
}

/// <summary>The judge nst runs: the Verifier of contracts/verification.md.</summary>
public sealed class VerifierJudge : ICandidateJudge
{
    /// <summary>A judge that asks verifier.</summary>
    public VerifierJudge(Verifier verifier) => throw new NotImplementedException();

    public Verdict Judge(IReadOnlyList<Problem> known, IReadOnlyList<Problem> heldOut, Strategy current, Strategy candidate) =>
        throw new NotImplementedException();
}

/// <summary>One turn of self-improvement: count, propose, judge, record, and keep what passed for the next run.</summary>
/// <remarks>See contracts/producer-loop.md.</remarks>
public sealed class Loop
{
    /// <summary>A loop that scores through retrieval on the grid of step and judges at most candidates of the Producer's.</summary>
    public Loop(IRetrieval retrieval, ICandidateJudge judge, Store store, float step, int candidates) =>
        throw new NotImplementedException();

    /// <summary>Runs the loop once on baked: 0 when nothing is left to solve or a candidate is approved, 1 otherwise.</summary>
    public int Run(TextWriter output, Baked baked) => throw new NotImplementedException();

    [NstAction("improve", "run the self-improvement loop once on the baked knowledge file, keeping an approved strategy for the next run")]
    public static int Improve(TextWriter output, string baked) => throw new NotImplementedException();
}
