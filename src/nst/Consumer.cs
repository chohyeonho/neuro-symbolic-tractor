using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Turns text into unit vectors, a query and the passages it should find each their own way.</summary>
public interface ITextEmbedder
{
    float[][] Embed(IReadOnlyList<string> texts, bool query);
}

/// <summary>One piece of knowledge as ranked for a problem: its score under the strategy and the three features it weighed.</summary>
public sealed record Ranked(string Id, float Score, float Semantic, float Keyword, float Relation);

/// <summary>Uses the current capability: retrieves the knowledge a problem needs under a strategy.</summary>
/// <remarks>Keywords and relations are scored on the CPU, cosines and strategy scores by Gpu, which falls back to the CPU.
/// Each strategy keeps at most limit pieces of knowledge whose score is above zero, highest first.</remarks>
public sealed partial class Consumer : IRetrieval
{
    readonly IReadOnlyList<Knowledge> knowledge;
    readonly ITextEmbedder embedder;
    readonly Gpu gpu;
    readonly int limit;
    readonly float[] passages;
    readonly int width;
    readonly Dictionary<string, int> index;

    public Consumer(IReadOnlyList<Knowledge> knowledge, ITextEmbedder embedder, Gpu gpu, int limit)
    {
        (this.knowledge, this.embedder, this.gpu, this.limit) = (knowledge, embedder, gpu, limit);
        var vectors = embedder.Embed([.. knowledge.Select(k => k.Text)], query: false);
        width = vectors.FirstOrDefault()?.Length ?? 1;
        passages = [.. vectors.SelectMany(v => v)];
        index = knowledge.Select((k, i) => (k.Id, i)).ToDictionary(x => x.Id, x => x.i);
    }

    /// <summary>A word: letters, digits and '_', joined by '.' or '-' inside it, as in sha-256, but not ending in either, so the
    /// period that ends a sentence is not part of its last word.</summary>
    [GeneratedRegex(@"[\p{L}\p{N}_]+(?:[.-][\p{L}\p{N}_]+)*")]
    private static partial Regex Word();

    /// <summary>The features of every (problem, knowledge) pair, problem after problem, Strategy.Width floats each:
    /// semantic, keyword, relation.</summary>
    public float[] Features(IReadOnlyList<Problem> problems)
    {
        int n = knowledge.Count;
        var queries = embedder.Embed([.. problems.Select(p => p.Text)], query: true);
        // Unit vectors, so the dot product of a query with a passage is their cosine: cosines[p * n + i].
        var cosines = gpu.Score(passages, [.. queries.SelectMany(v => v)], width);
        var features = new float[problems.Count * n * Strategy.Width];
        for (var p = 0; p < problems.Count; p++)
        {
            var words = Word().Matches(problems[p].Text.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
            // Keyword: the share of a piece's keywords that the problem names.
            var keyword = knowledge.Select(k => k.Keywords.Length == 0 ? 0f : k.Keywords.Count(w => words.Contains(w.ToLowerInvariant())) / (float)k.Keywords.Length).ToArray();
            for (var i = 0; i < n; i++)
            {
                // Relation: the best keyword score among the knowledge this piece relates to, or that relates to it.
                var relation = knowledge[i].Related.Where(index.ContainsKey).Select(r => keyword[index[r]])
                    .Concat(knowledge.Where(k => k.Related.Contains(knowledge[i].Id)).Select(k => keyword[index[k.Id]])).DefaultIfEmpty(0f).Max();
                var at = (p * n + i) * Strategy.Width;
                (features[at], features[at + 1], features[at + 2]) = (cosines[p * n + i], keyword[i], relation);
            }
        }
        return features;
    }

    /// <summary>The ids each strategy retrieves for each problem: result[s][p] for strategy s and problem p.</summary>
    public string[][][] Retrieve(float[] features, IReadOnlyList<Strategy> strategies)
    {
        int n = knowledge.Count, problems = n == 0 ? 0 : features.Length / Strategy.Width / n;
        var scores = gpu.Score(features, [.. strategies.SelectMany(s => s.Weights)], Strategy.Width);
        float Score(int s, int p, int i) => scores[(s * problems + p) * n + i];
        return [.. Enumerable.Range(0, strategies.Count).Select(s => Enumerable.Range(0, problems).Select(p =>
            Enumerable.Range(0, n).Where(i => Score(s, p, i) > 0).OrderByDescending(i => Score(s, p, i)).Take(limit).Select(i => knowledge[i].Id).ToArray()).ToArray())];
    }

    /// <summary>Every piece of knowledge for one problem under one strategy, highest score first, with the features it was scored on.</summary>
    /// <remarks>Unlike Retrieve it keeps every piece, so a caller can choose by a feature as well as by the score.</remarks>
    public Ranked[] Rank(Problem problem, Strategy strategy)
    {
        var features = Features([problem]);
        var scores = gpu.Score(features, strategy.Weights, Strategy.Width);
        return [.. knowledge.Select((k, i) => new Ranked(k.Id, scores[i], features[i * Strategy.Width], features[i * Strategy.Width + 1], features[i * Strategy.Width + 2]))
            .OrderByDescending(r => r.Score)];
    }

    /// <summary>The ids each strategy retrieves for each problem: result[s][p] for strategy s and problem p.</summary>
    public string[][][] Retrieve(IReadOnlyList<Problem> problems, IReadOnlyList<Strategy> strategies) => Retrieve(Features(problems), strategies);

    /// <summary>The text of the knowledge with this id; an id nobody wrote throws.</summary>
    public string Text(string id) => knowledge[index[id]].Text;

    /// <summary>Whether each strategy solves each problem: every id that solves it is among what it retrieved, and no misfit id is.</summary>
    public bool[][] Solved(IReadOnlyList<Problem> problems, IReadOnlyList<Strategy> strategies) =>
        [.. Retrieve(problems, strategies).Select(s => s.Select((ids, p) => problems[p].SolvedBy(ids)).ToArray())];

    [NstAction("retrieve", "retrieve the knowledge a problem needs from the baked knowledge file, under the stored strategy")]
    public static int Retrieve(TextWriter output, string baked, string problem)
    {
        using var embedder = new Embedder();
        return RetrieveWith(output, baked, problem, new Store(), embedder);
    }

    /// <summary>Prints the ids retrieved for problem from the baked knowledge, under the strategy store holds.</summary>
    public static int RetrieveWith(TextWriter output, string baked, string problem, Store store, ITextEmbedder embedder)
    {
        var consumer = new Consumer(Baked.Load(baked).Knowledge, embedder, Gpu.Shared, Settings.Positive("RetrievalLimit"));
        foreach (var id in consumer.Retrieve(consumer.Features([new Problem(problem, [])]), [store.Strategy()])[0][0]) output.WriteLine(id);
        return 0;
    }
}
