using System.Text.Json;

namespace Nst;

/// <summary>Baked knowledge: what the Consumer retrieves from, and the problems its capability is measured on.</summary>
public sealed record Baked(Knowledge[] Knowledge, Problem[] Problems)
{
    public static Baked Load(string path) => JsonSerializer.Deserialize<Baked>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
}

/// <summary>The self-improvement loop: the Consumer runs, the Producer proposes, the Verifier judges, the store keeps what passed.</summary>
public sealed class Loop
{
    [NstAction("improve", "run the self-improvement loop once on baked knowledge, keeping a verified strategy for the next run")]
    public static int Improve(TextWriter output, string baked)
    {
        var (knowledge, problems) = Baked.Load(baked);
        using var embedder = new Embedder();
        var judge = new Jev(Settings.Value("JevUrl"), Settings.Value("JevModel"), Jev.Key(Settings.Full("~/.config/typesafe/api_key")));
        return Improve(output, knowledge, problems, new Store(), embedder, judge);
    }

    public static int Improve(TextWriter output, Knowledge[] knowledge, Problem[] problems, Store store, Embedder embedder, Jev judge)
    {
        var current = store.Strategy();
        var consumer = new Consumer(knowledge, embedder);
        var solved = consumer.Solved(problems, [current])[0].Count(x => x);
        output.WriteLine($"{current} solves {solved} of {problems.Length}");
        if (solved == problems.Length) return 0;
        var verifier = new Verifier(consumer, judge, Path.Combine(AppContext.BaseDirectory, "lean"), double.Parse(Settings.Value("JevFitFloor"), System.Globalization.CultureInfo.InvariantCulture));
        foreach (var candidate in Producer.Propose(consumer, problems, current).Take(int.Parse(Settings.Value("CandidatesVerified"))))
        {
            var (approved, evidence) = verifier.Verify(problems, knowledge, current, candidate);
            store.Record(candidate, approved, evidence);
            output.WriteLine($"{candidate} {(approved ? "approved" : "refused")}: {evidence.ToJsonString()}");
            if (approved) return 0;
        }
        output.WriteLine("no candidate passed verification; the strategy stays");
        return 1;
    }

    [NstAction("solve", "retrieve the knowledge a problem needs from baked knowledge, under the stored strategy")]
    public static int Solve(TextWriter output, string baked, string problem)
    {
        var (knowledge, _) = Baked.Load(baked);
        using var embedder = new Embedder();
        var consumer = new Consumer(knowledge, embedder);
        foreach (var id in consumer.Retrieve(consumer.Features([new Problem(problem, [])]), [new Store().Strategy()])[0][0]) output.WriteLine(id);
        return 0;
    }
}
