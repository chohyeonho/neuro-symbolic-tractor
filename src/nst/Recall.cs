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
/// <remarks>A cue is a word of the form of his line or my stated feeling. Meaning orders the episodes but calls up none, since
/// multilingual-e5-small puts any two short Korean lines at a cosine of about 0.75 or more.</remarks>
public sealed partial class Recall(EpisodeStore store, ITextEmbedder embedder, Gpu gpu, int limit)
{
    /// <summary>The episodes turn recalls under strategy, at most limit: each one a cue calls up, highest first, and right after it
    /// the episodes linked to it by a shared cause or by id.</summary>
    public IReadOnlyList<Recalled> For(Turn turn, Strategy strategy)
    {
        var episodes = store.All();
        if (episodes.Count == 0) return [];
        var links = Episode.Links(episodes);
        var byId = episodes.ToDictionary(e => e.Id);
        var ranked = new Consumer([.. episodes.Select(e => e.Passage(links[e.Id]))], embedder, gpu, limit).Rank(turn.Problem, strategy);
        var score = ranked.ToDictionary(r => r.Id, r => r.Score);
        var recalled = new List<Recalled>();
        foreach (var hit in ranked.Where(r => r.Keyword > 0))
            foreach (var (id, byCause) in links[hit.Id].OrderByDescending(l => score[l]).Select(l => (l, true)).Prepend((hit.Id, false)))
                if (recalled.All(r => r.Episode.Id != id)) recalled.Add(new(byId[id], score[id], byCause));
        return [.. recalled.Take(limit)];
    }

    [NstAction("recall", "print the episodes his line, my last act and my feeling (None, Shame, Gratitude, Sadness or Anger) recall, then the lines of the text files under the work roots they recall", 2)]
    public static int Print(TextWriter output, string line, string act = "", string feeling = "None")
    {
        using var embedder = new Embedder();
        var code = PrintWith(output, line, act, feeling, new EpisodeStore(), new Store(), embedder);
        if (code != 0) return code;
        var index = CorpusIndex.Shared();
        index.Refresh(TimeSpan.FromMilliseconds(Settings.Positive("CorpusFreshMs")), output);
        PrintLines(output, index, $"{line} {act}".Trim(), embedder, Settings.Positive("CorpusQuotes"));
        return 0;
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
