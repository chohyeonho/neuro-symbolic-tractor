using System.Text.RegularExpressions;

namespace Nst;

/// <summary>A piece of knowledge: its text, the keywords that name it, and the ids of the knowledge it relates to.</summary>
public sealed record Knowledge(string Id, string Text, string[] Keywords, string[] Related);

/// <summary>A problem and the ids of the knowledge that solves it.</summary>
public sealed record Problem(string Text, string[] Relevant);

/// <summary>A retrieval strategy: how much each feature (semantic, keyword, relation) counts.
/// The Producer may change these weights and nothing else.</summary>
public sealed record Strategy(params float[] Weights)
{
    public const int Width = 3;

    /// <summary>Equal when every weight is equal, not when the arrays are the same object.</summary>
    public bool Equals(Strategy? other) => other is not null && Weights.AsSpan().SequenceEqual(other.Weights);

    public override int GetHashCode() => Weights.Aggregate(0, (hash, weight) => HashCode.Combine(hash, weight));

    public override string ToString() => $"semantic {Weights[0]} keyword {Weights[1]} relation {Weights[2]}";
}

/// <summary>Uses the current capability: retrieves the knowledge a problem needs under a strategy.</summary>
/// <remarks>Symbolic features (keywords, relations) run on the CPU; semantic cosines and the scoring of every strategy run on the GPU.</remarks>
public sealed class Consumer(IReadOnlyList<Knowledge> knowledge, Embedder embedder)
{
    static int Top => int.Parse(Settings.Value("RetrievalTop"));

    readonly float[] passages = embedder.Embed([.. knowledge.Select(k => k.Text)], query: false).SelectMany(v => v).ToArray();

    /// <summary>The features of every (problem, knowledge) pair, problem after problem: semantic, keyword, relation.</summary>
    public float[] Features(IReadOnlyList<Problem> problems)
    {
        int n = knowledge.Count;
        var queries = embedder.Embed([.. problems.Select(p => p.Text)], query: true);
        // Unit vectors, so the GPU dot product of a query with a passage is their cosine.
        var cosines = Gpu.Score(passages, queries.SelectMany(v => v).ToArray(), queries.FirstOrDefault()?.Length ?? 1);
        var features = new float[problems.Count * n * Strategy.Width];
        for (var p = 0; p < problems.Count; p++)
        {
            var words = Regex.Matches(problems[p].Text.ToLowerInvariant(), @"[\p{L}\p{N}_.-]+").Select(m => m.Value).ToHashSet();
            var keyword = knowledge.Select(k => k.Keywords.Length == 0 ? 0f : k.Keywords.Count(w => words.Contains(w.ToLowerInvariant())) / (float)k.Keywords.Length).ToArray();
            var byId = knowledge.Select((k, i) => (k.Id, i)).ToDictionary(x => x.Id, x => x.i);
            for (var i = 0; i < n; i++)
            {
                // Relation: the strongest keyword hit among the knowledge this one is related to, either way round.
                var relation = knowledge[i].Related.Where(byId.ContainsKey).Select(r => keyword[byId[r]])
                    .Concat(knowledge.Where(k => k.Related.Contains(knowledge[i].Id)).Select(k => keyword[byId[k.Id]])).DefaultIfEmpty(0f).Max();
                var at = (p * n + i) * Strategy.Width;
                (features[at], features[at + 1], features[at + 2]) = (cosines[p * n + i], keyword[i], relation);
            }
        }
        return features;
    }

    /// <summary>The ids each strategy retrieves for each problem: result[s][p] is the top of problem p under strategy s.</summary>
    public string[][][] Retrieve(float[] features, IReadOnlyList<Strategy> strategies)
    {
        int n = knowledge.Count, problems = features.Length / Strategy.Width / Math.Max(n, 1);
        var scores = Gpu.Score(features, strategies.SelectMany(s => s.Weights).ToArray(), Strategy.Width);
        return [.. Enumerable.Range(0, strategies.Count).Select(s => Enumerable.Range(0, problems).Select(p =>
            Enumerable.Range(0, n).Where(i => scores[(s * problems + p) * n + i] > 0).OrderByDescending(i => scores[(s * problems + p) * n + i]).Take(Top).Select(i => knowledge[i].Id).ToArray()).ToArray())];
    }

    /// <summary>Prints the ids retrieved for problem from the baked knowledge, under the stored strategy.</summary>
    [NstAction("retrieve", "retrieve the knowledge a problem needs from the baked knowledge file, under the stored strategy")]
    public static int Retrieve(TextWriter output, string baked, string problem)
    {
        using var embedder = new Embedder();
        var consumer = new Consumer(Baked.Load(baked).Knowledge, embedder);
        foreach (var id in consumer.Retrieve(consumer.Features([new Problem(problem, [])]), [new Store().Strategy()])[0][0]) output.WriteLine(id);
        return 0;
    }

    /// <summary>Whether each strategy solves each problem: every relevant id is among what it retrieved.</summary>
    public bool[][] Solved(IReadOnlyList<Problem> problems, IReadOnlyList<Strategy> strategies) => Solved(problems, Retrieve(Features(problems), strategies));

    /// <summary>Whether each retrieval solves each problem: retrieved[s][p] holds every relevant id of problem p.</summary>
    public static bool[][] Solved(IReadOnlyList<Problem> problems, string[][][] retrieved) =>
        [.. retrieved.Select(s => s.Select((ids, p) => problems[p].Relevant.All(ids.Contains)).ToArray())];

    /// <summary>The text of the knowledge with this id.</summary>
    public string Text(string id) => knowledge.First(k => k.Id == id).Text;
}
