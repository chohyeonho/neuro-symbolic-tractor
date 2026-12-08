namespace Nst;

/// <summary>This turn as the hippocampus is asked about it: his latest line, my last act, and the feeling I stated.</summary>
public sealed record Turn(string HisLine, string MyLastAct, Feeling MyFeeling)
{
    /// <summary>The three as one problem for the Consumer; a stated feeling is named by its keyword.</summary>
    public Problem Problem => new(string.Join('\n', [HisLine, MyLastAct, .. MyFeeling == Feeling.None ? Array.Empty<string>() : [Episode.Keyword(MyFeeling)]]), []);
}

/// <summary>An episode a turn recalled, with its score, and whether it came by a shared cause rather than by a cue of the turn.</summary>
public sealed record Recalled(Episode Episode, float Score, bool ByCause);

/// <summary>Recalls the episodes in the hippocampus that a turn calls up: those whose cue it names, then those linked to them.</summary>
/// <remarks>A cue is a word of the form of his line or my stated feeling; it calls an episode up only while the episode's score
/// under the strategy is above zero, so approved weights decide what is called up. Meaning orders the episodes but calls up
/// none, since multilingual-e5-small puts any two short Korean lines at a cosine of about 0.75 or more.</remarks>
public sealed class Recall(EpisodeStore store, ITextEmbedder embedder, Gpu gpu, int limit) : IRetrieval
{
    /// <summary>The episodes turn recalls under strategy, at most limit: each one a cue calls up, highest first, and right after it
    /// the episodes linked to it by a shared cause or by id.</summary>
    public IReadOnlyList<Recalled> For(Turn turn, Strategy strategy) => ForProblem(turn.Problem, strategy);

    /// <summary>The episodes the problem's text recalls under strategy, as For a turn whose problem it is.</summary>
    public IReadOnlyList<Recalled> ForProblem(Problem problem, Strategy strategy)
    {
        var episodes = store.All();
        if (episodes.Count == 0) return [];
        var links = Episode.Links(episodes);
        var byId = episodes.ToDictionary(e => e.Id);
        var ranked = new Consumer([.. episodes.Select(e => e.Passage(links[e.Id]))], embedder, gpu, limit).Rank(problem, strategy);
        var score = ranked.ToDictionary(r => r.Id, r => r.Score);
        var recalled = new List<Recalled>();
        foreach (var hit in ranked.Where(r => r.Keyword > 0 && r.Score > 0))
            foreach (var (id, byCause) in links[hit.Id].OrderByDescending(l => score[l]).Select(l => (l, true)).Prepend((hit.Id, false)))
                if (recalled.All(r => r.Episode.Id != id)) recalled.Add(new(byId[id], score[id], byCause));
        return [.. recalled.Take(limit)];
    }

    /// <summary>The ids of the episodes each strategy recalls for each problem: result[s][p] for strategy s and problem p.</summary>
    public string[][][] Retrieve(IReadOnlyList<Problem> problems, IReadOnlyList<Strategy> strategies) =>
        [.. strategies.Select(s => problems.Select(p => ForProblem(p, s).Select(r => r.Episode.Id).ToArray()).ToArray())];

    /// <summary>The episode with this id as the producer reads it in the recall hook's context; an id nobody kept throws.</summary>
    public string Text(string id) =>
        store.All().FirstOrDefault(e => e.Id == id) is { } episode ? RecallHook.Case(episode) : throw new KeyNotFoundException($"no episode {id} is kept");

    [NstAction("recall", "print the episodes his line, my last act and my feeling (None, Shame, Gratitude, Sadness or Anger) recall")]
    public static int Print(TextWriter output, string line, string act, string feeling)
    {
        using var embedder = new Embedder();
        return PrintWith(output, line, act, feeling, new EpisodeStore(), new Store(), embedder);
    }

    /// <summary>Prints each episode the turn recalls under the strategy strategies holds: its id and feeling, his line, the cause,
    /// and what I should have done.</summary>
    public static int PrintWith(TextWriter output, string line, string act, string feeling, EpisodeStore store, Store strategies, ITextEmbedder embedder)
    {
        var felt = Feelings.Named(feeling);
        if (felt is null)
        {
            output.WriteLine($"feeling {feeling} is not one of {string.Join(", ", Enum.GetNames<Feeling>())}");
            return 1;
        }
        var recall = new Recall(store, embedder, Gpu.Shared, Settings.Positive("RecallLimit"));
        foreach (var (episode, _, _) in recall.For(new(line, act, felt.Value), strategies.Strategy()))
        {
            output.WriteLine($"{episode.Id} ({episode.Feeling})");
            output.WriteLine($"  his line: {episode.Situation.Words}");
            output.WriteLine($"  cause: {episode.Cause}");
            output.WriteLine($"  instead: {episode.ShouldHaveDone}");
        }
        return 0;
    }
}
