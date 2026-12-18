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
    /// the episodes linked to it by a shared cause or by id. Only episodes in force take part, so one a later episode corrects is
    /// neither called up nor brought by a link.</summary>
    public IReadOnlyList<Recalled> For(Turn turn, Strategy strategy)
    {
        var episodes = Episode.InForce(store.All());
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

    [NstAction("recall", "print for his line, first the theory and October rule lines on its point, then his own earlier lines on it with their dates, then the dated episodes it, my last act and my feeling (None, Shame, Gratitude, Sadness or Anger) recall, leaving out one a later episode corrects, then the lines of the text files under the work roots they recall", 2)]
    public static int Print(TextWriter output, string line, string act = "", string feeling = "None")
    {
        if (Feelings.Named(feeling) is null) return PrintWith(output, line, act, feeling, new EpisodeStore(), new Store(), null!);
        PrintPoints(output, line);
        output.WriteLine("Episodes, each dated as it was remembered:");
        using var embedder = new Embedder();
        var code = PrintWith(output, line, act, feeling, new EpisodeStore(), new Store(), embedder);
        if (code != 0) return code;
        output.WriteLine("Lines under the work roots:");
        var index = CorpusIndex.Shared();
        index.RefreshBehind(TimeSpan.FromMilliseconds(Settings.Positive("CorpusFreshMs")));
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
            output.WriteLine($"{episode.Id} ({episode.Feeling}), {episode.At.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}");
            output.WriteLine($"  his line: {episode.Situation.Words}");
            output.WriteLine($"  cause: {episode.Cause}");
            output.WriteLine($"  instead: {episode.ShouldHaveDone}");
            if (episode.Broke is { } broke) output.WriteLine($"  broke: {broke}");
        }
        return 0;
    }

    /// <summary>Gives the memory a long session's recall or search used back to the system once it is done: the GC compacts every
    /// heap, the large object heap too, so the pages the corpus index and the embedding's buffers took are released, and an idle
    /// producer holds only what it keeps between his lines.</summary>
    public static T Released<T>(Func<T> work)
    {
        try { return work(); }
        finally
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
    }

    /// <summary>What nst hands the engine with his line, under the theory: each episode his line, my last act and my feeling recall,
    /// with its date, what I wrote, his line, the principle line it broke, the cause and what I should have done; empty when the
    /// hippocampus recalls none.</summary>
    /// <remarks>Recall picks the episodes by their cues, so no model judges which to hand, and hands none a later episode
    /// corrects. A recall that cannot run says why in
    /// what it hands, so the turn still goes on.</remarks>
    public static string Handed(string line, string act, Feeling feeling, EpisodeStore store)
    {
        try
        {
            if (store.All().Count == 0) return "";
            // The model is opened for this recall and closed after it, as nst recall does: a session kept for a producer's whole life
            // kept the DirectML buffers of every batch shape it had run, which grew it to gigabytes.
            using var embedder = new Embedder();
            var recalled = new Recall(store, embedder, Gpu.Shared, Settings.Positive("RecallLimit")).For(new(line, act, feeling), new Store().Strategy());
            if (recalled.Count == 0) return "";
            var text = new System.Text.StringBuilder("nst recalled these episodes for the line below; each is a slip of mine he pointed out, a means dated as it was remembered, which may have gone stale where theory seldom does:\n");
            foreach (var (e, _, byCause) in recalled)
            {
                text.AppendLine($"- {e.Id} ({e.Feeling}), {e.At.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}{(byCause ? ", linked by its cause" : "")}");
                text.AppendLine($"  I wrote: {e.Act}");
                text.AppendLine($"  his line: {e.Situation.Words}");
                if (e.Broke is { } broke) text.AppendLine($"  the principle line it broke: {broke}");
                text.AppendLine($"  cause: {e.Cause}");
                text.AppendLine($"  instead: {e.ShouldHaveDone}");
            }
            return text.ToString();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return $"nst could not recall episodes for the line below: {e.Message}\n";
        }
    }

    /// <summary>What nst hands the engine with his line beside the episodes: the lines of nst's own rule notes his words name, then the sections of the theory and proven practice notes in
    /// Home's wiki, its folders the TheoryFolders setting names, whose lines nst search ranks highest for his line, each with its
    /// path, line and heading; empty when none names a word of it.</summary>
    /// <remarks>The search ranking picks them by his words, so no model judges which to hand. One that cannot run says why in what it
    /// hands, so the turn still goes on.</remarks>
    public static string Grounds(string line)
    {
        try
        {
            var wiki = HomeWiki();
            var folders = Settings.Value("TheoryFolders").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var index = CorpusIndex.Shared();
            index.RefreshBehind(TimeSpan.FromMilliseconds(Settings.Positive("CorpusFreshMs")));
            var found = Lines(index, line, null, Settings.Positive("TheoryLimit"), path => Theory(path, wiki, folders));
            // nst's own rule notes, such as his three kinds of fixes, come before the wiki's, as recall prints them first.
            var own = Points(line, OwnRuleLines(), Settings.Positive("TheoryLimit"), least: 1);
            if (found.Count == 0 && own.Count == 0) return "";
            var text = new System.Text.StringBuilder("nst found these sections of the theory and proven practice in the wiki for the line below:\n");
            foreach (var r in own) text.AppendLine($"- {r.Where}\n  {r.Text}");
            foreach (var l in found)
            {
                text.AppendLine($"- {l.Path}:{l.Line}{(Heading(l.Path, l.Line) is { } heading ? $", under {heading}" : "")}");
                text.AppendLine($"  {l.Text}");
            }
            return text.ToString();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return $"nst could not find the wiki's theory sections for the line below: {e.Message}\n";
        }
    }

    /// <summary>Home's wiki folder, which the HomeWiki setting names under Home.</summary>
    static string HomeWiki() => Path.GetFullPath(Path.Combine(AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory), Settings.Value("HomeWiki")));

    /// <summary>The full path of the list in Home's wiki where the owner decides by ticking an option, as the DecisionList setting names it.</summary>
    public static string DecisionList() => Path.GetFullPath(Path.Combine(HomeWiki(), Settings.Value("DecisionList")));

    /// <summary>Whether path is a note in wiki inside a folder one of folders names, at any depth, as engineering/wiki/decisions.</summary>
    static bool Theory(string path, string wiki, string[] folders)
    {
        var relative = Path.GetRelativePath(wiki, path);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)) return false;
        var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        return parts[..^1].Any(p => folders.Contains(p, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The last Markdown heading at or above line number at in the file at path, the section that line is in; null when none.</summary>
    static string? Heading(string path, int at)
    {
        string? heading = null;
        try
        {
            foreach (var text in File.ReadLines(path).Take(at))
                if (text.StartsWith('#') && text.TrimStart('#').StartsWith(' ')) heading = text.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        return heading;
    }
}
