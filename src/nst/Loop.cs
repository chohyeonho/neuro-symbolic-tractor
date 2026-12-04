using System.Globalization;

namespace Nst;

/// <summary>The self-improvement loop: the Consumer runs, the Producer proposes, the Verifier judges, the store keeps what passed.</summary>
public sealed class Loop
{
    [NstAction("improve", "run the self-improvement loop once on baked knowledge, keeping a verified strategy for the next run")]
    public static int Improve(TextWriter output, string baked)
    {
        using var embedder = new Embedder();
        var judge = new Jev(Settings.Value("JevUrl"), Settings.Value("JevModel"), Jev.Key(Settings.Full("~/.config/typesafe/api_key")));
        return Improve(output, Baked.Load(baked), new Store(), embedder, judge);
    }

    /// <summary>One loop: the Producer proposes on the baked problems, and the Verifier measures each candidate on the held-out ones.</summary>
    public static int Improve(TextWriter output, Baked baked, Store store, Embedder embedder, IJudge judge)
    {
        var (knowledge, problems, heldOut) = baked;
        var current = store.Strategy();
        var consumer = new Consumer(knowledge, embedder);
        var solved = consumer.Solved(problems, [current])[0].Count(x => x);
        output.WriteLine($"{current} solves {solved} of {problems.Length} problems");
        if (solved == problems.Length) return 0;
        var verifier = new Verifier(consumer, judge, Path.Combine(AppContext.BaseDirectory, "lean"), double.Parse(Settings.Value("JevFitFloor"), CultureInfo.InvariantCulture));
        var producer = new Producer(consumer, float.Parse(Settings.Value("ProducerGridStep"), CultureInfo.InvariantCulture));
        foreach (var candidate in producer.Propose(problems, current).Take(int.Parse(Settings.Value("CandidatesVerified"), CultureInfo.InvariantCulture)))
        {
            var (approved, evidence) = verifier.Verify(heldOut, knowledge, current, candidate);
            store.Record(candidate, approved, evidence);
            output.WriteLine($"{candidate} {(approved ? "approved" : "refused")} on the held-out problems: {evidence.ToJsonString()}");
            if (approved) return 0;
        }
        output.WriteLine("no candidate passed verification; the strategy stays");
        return 1;
    }
}
