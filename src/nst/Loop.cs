using System.Globalization;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Judges a Producer's candidate apart from the Producer, on the known and the held-out problems.</summary>
public interface ICandidateJudge
{
    Verdict Judge(IReadOnlyList<Problem> known, IReadOnlyList<Problem> heldOut, Strategy current, Strategy candidate);
}

/// <summary>The judge nst runs: the Verifier of contracts/verification.md.</summary>
public sealed class VerifierJudge : ICandidateJudge
{
    readonly Verifier verifier;

    /// <summary>A judge that asks verifier.</summary>
    public VerifierJudge(Verifier verifier) => this.verifier = verifier;

    public Verdict Judge(IReadOnlyList<Problem> known, IReadOnlyList<Problem> heldOut, Strategy current, Strategy candidate) =>
        verifier.Verify(known, heldOut, current, candidate);
}

/// <summary>One turn of self-improvement: count, propose, judge, record, and keep what passed for the next run.</summary>
/// <remarks>See contracts/producer-loop.md.</remarks>
public sealed class Loop
{
    /// <summary>The last line of a loop in which no candidate passed.</summary>
    const string Stays = "no candidate passed verification; the strategy stays";

    readonly IRetrieval retrieval;
    readonly ICandidateJudge judge;
    readonly Store store;
    readonly Producer producer;
    readonly int candidates;

    /// <summary>A loop that scores through retrieval on the grid of step and judges at most candidates of the Producer's.</summary>
    public Loop(IRetrieval retrieval, ICandidateJudge judge, Store store, float step, int candidates)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(candidates, 1);
        (this.retrieval, this.judge, this.store, this.candidates) = (retrieval, judge, store, candidates);
        producer = new Producer(retrieval, step);
    }

    /// <summary>Runs the loop once on baked: 0 when nothing is left to solve or a candidate is approved, 1 otherwise.</summary>
    /// <remarks>A fault is printed and returns 1; the store's strategy then stays the one the loop started from.</remarks>
    public int Run(TextWriter output, Baked baked)
    {
        if (baked.Overlap() is { } both) return Stop(output, Baked.Both + both);
        Problem[] known = baked.Problems ?? [], heldOut = baked.HeldOut ?? [];

        Strategy current;
        int solved;
        try
        {
            current = store.Strategy();
            solved = known.Length == 0 ? 0 : Solved(known, retrieval.Retrieve(known, [current])[0]);
        }
        catch (Exception e) { return Stop(output, $"counting what the current strategy solves failed: {e.Message}"); }
        output.WriteLine($"the current strategy {current} solves {solved} of {known.Length} known problems");
        if (solved == known.Length) return 0;
        if (heldOut.Length == 0) output.WriteLine("there are no held-out problems; candidates are judged on the known problems alone");

        IReadOnlyList<Strategy> proposed;
        try { proposed = producer.Propose(known, current); }
        catch (Exception e) { return Stop(output, $"the Producer failed: {e.Message}"); }
        if (proposed.Count == 0) output.WriteLine("no grid strategy solves more known problems");

        foreach (var candidate in proposed.Take(candidates))
        {
            Verdict verdict;
            try { verdict = judge.Judge(known, heldOut, current, candidate); }
            catch (Exception e) { return Stop(output, $"judging {candidate} failed: {e.Message}"); }
            output.WriteLine($"{candidate} {(verdict.Approved ? "approved" : "refused")}: {verdict.Evidence.ToJsonString()}");
            // A verdict is recorded before the next candidate is judged, and one that cannot be recorded stops the loop.
            try { store.Record(candidate, verdict.Approved, verdict.Evidence); }
            catch (Exception e) { return Stop(output, $"the store could not record the verdict on {candidate}: {e.Message}"); }
            // The Verifier reports a failed retrieval as a refusal; a GPU that failed while judging ends the turn as C12 says.
            if (verdict.Evidence["failed"] is JsonArray failed && failed.Any(f => (string?)f == "consumer"))
                return Stop(output, $"the retrieval failed while judging {candidate}");
            if (!verdict.Approved) continue;
            output.WriteLine($"{candidate} is the strategy the next run starts from");
            return 0;
        }
        output.WriteLine(Stays);
        return 1;
    }

    /// <summary>How many problems one strategy's retrieval solves: every id that solves a problem is among what it retrieved.</summary>
    static int Solved(Problem[] problems, string[][] retrieved) =>
        retrieved.Length == problems.Length
            ? problems.Where((p, i) => p.Relevant.All(retrieved[i].Contains)).Count()
            : throw new InvalidOperationException("the retrieval did not answer one list per problem");

    static int Stop(TextWriter output, string why)
    {
        output.WriteLine(why);
        output.WriteLine("the loop stopped; the strategy stays");
        return 1;
    }

    [NstAction("improve", "run the self-improvement loop once on the baked knowledge file, keeping an approved strategy for the next run")]
    public static int Improve(TextWriter output, string baked)
    {
        // The settings are checked before the model loads, so a bad step stops nst before any work.
        var step = float.Parse(Settings.Value("ProducerGridStep"), CultureInfo.InvariantCulture);
        _ = Producer.Divisions(step);
        var count = Settings.Positive("CandidatesVerified");
        var floor = double.Parse(Settings.Value("JevFitFloor"), CultureInfo.InvariantCulture);
        var input = Baked.Load(baked);
        using var embedder = new Embedder();
        var gpu = Gpu.Shared;
        output.WriteLine(gpu.Fallback is { } why ? $"scoring on the CPU: {why}" : "scoring on the GPU");
        var consumer = new Consumer(input.Knowledge, embedder, gpu, Settings.Positive("RetrievalLimit"));
        var jev = new Jev(new JevHttp(Settings.Value("JevUrl"), Settings.Positive("JevTimeoutMs")), Settings.Value("JevModel"), Jev.Key);
        var lean = new LeanRunner(Settings.Positive("LeanTimeoutMs"));
        var verifier = new Verifier(consumer, jev, lean, Path.Combine(AppContext.BaseDirectory, "lean", "Article0.lean"), floor);
        return new Loop(consumer, new VerifierJudge(verifier), new Store(), step, count).Run(output, input);
    }
}
