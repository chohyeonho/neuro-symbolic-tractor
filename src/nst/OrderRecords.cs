namespace Nst;

/// <summary>The earlier records an order's task ends with: the places under Home's .wiki and its tmp, such as earlier orders' result
/// documents and decision files, that name the order's purpose and fixes best, as file:line: the line, so the consumer starts from
/// how the same kind of work was done and agreed before, not from what the producer remembered.</summary>
/// <remarks>The places come from the index search reads, through Recall.Lines, each file at most once. Only record places are kept:
/// a Markdown file under Home's .wiki, or under Home's tmp outside clones of outside repositories, scratch folders, test homes'
/// .nst folders and files a worktree left; and a line must itself name at least two of the order's words. A search that fails
/// or outlasts Wait leaves the task without the section, so an order is never held up by it.</remarks>
public static class OrderRecords
{
    /// <summary>How many records the section holds at most.</summary>
    public const int Most = 5;

    /// <summary>How long the order waits on the search before it goes out without the section.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>The section's heading line.</summary>
    public const string Heading = "예전 기록:";

    /// <summary>The line under the heading, telling the consumer what to do with the records.</summary>
    public const string Lead = "소비는 이 기록을 먼저 읽고, 기록과 다르게 할 때는 까닭을 결과 문서에 적는다.";

    /// <summary>Words of an order that name nothing of its kind of work, as the parts of a path every order writes.</summary>
    static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "src", "nst", "cs", "md", "json", "tests", "test", "the", "and", "for", "with", "from", "that", "this", "into", "line",
        "order", "file", "files", "한다", "하고", "있는", "없는", "그리고", "그", "이", "것", "수",
    };

    /// <summary>The words the records are looked up by: the words of purpose then fixes, in the order written, each once, leaving
    /// out a word of one character, a number and a stop word, at most 32, as many as Corpus.Named counts.</summary>
    public static List<string> Words(string purpose, string fixes) =>
        [.. Recall.QueryWords(purpose + "\n" + fixes).Where(w => w.Length >= 2 && !w.All(char.IsDigit) && !Stop.Contains(w)).Take(32)];

    /// <summary>The section the task of an order of purpose and fixes ends with, from the index search reads; empty when no
    /// record names it, when the index is not baked, or when the search fails or outlasts Wait.</summary>
    public static string Section(string home, string purpose, string fixes)
    {
        try
        {
            var search = Task.Run(() =>
            {
                var index = CorpusIndex.Shared();
                // As search does: a missing or stale index is baked behind the call, for the orders after this one.
                index.RefreshBehind(TimeSpan.FromMilliseconds(Settings.Positive("CorpusFreshMs")));
                return Section(index, home, purpose, fixes);
            });
            return search.Wait(Wait) ? search.Result : "";
        }
        // A search that fails is no record to give; the order goes out without the section.
        catch (Exception) { return ""; }
    }

    /// <summary>The section from index: at most most lines, each file once, each line a record place that itself names at least two
    /// of the order's words (one when the order has one), best first as Recall.Lines ranks them; skip names files left out, such as
    /// the order's own result document. Empty when there is none.</summary>
    public static string Section(CorpusIndex index, string home, string purpose, string fixes, int most = Most, IReadOnlyCollection<string>? skip = null)
    {
        if (index.Baked is null) return "";
        var words = Words(purpose, fixes);
        if (words.Count == 0) return "";
        var least = Math.Min(2, words.Count);
        var left = new HashSet<string>((skip ?? []).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var found = Recall.Lines(index, string.Join(' ', words), null, most * 4, p => Record(home, p) && !left.Contains(Path.GetFullPath(p)))
            .Where(l => Corpus.Score(Corpus.Named(Corpus.Words(l.Text), words) & 0xFFFF_FFFFul) >= least)
            .DistinctBy(l => l.Path, StringComparer.OrdinalIgnoreCase).Take(most).ToList();
        if (found.Count == 0) return "";
        return string.Join('\n', [Heading, Lead, .. found.Select(l => $"{l.Path}:{l.Line}: {ChatWindow.Line(l.Text.Trim())}")]);
    }

    /// <summary>Whether path is a record place: a Markdown file under Home's .wiki, or under Home's tmp outside clones, scratch-
    /// folders, artifact-publish and nst-paste, any folder whose name starts with a dot, such as a test home's .nst, and the
    /// files a worktree left (a folder ending in _left, or editor_rewrites).</summary>
    public static bool Record(string home, string path)
    {
        if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) return false;
        var full = Path.GetFullPath(path);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
        foreach (var place in new[] { ".wiki", "tmp" })
        {
            var under = Path.Combine(root, place) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(under, StringComparison.OrdinalIgnoreCase)) continue;
            var folders = full[under.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)[..^1];
            if (place == "tmp" && folders.Length > 0 && (folders[0].Equals("clones", StringComparison.OrdinalIgnoreCase)
                || folders[0].StartsWith("scratch-", StringComparison.OrdinalIgnoreCase)
                || folders[0].Equals("artifact-publish", StringComparison.OrdinalIgnoreCase)
                || folders[0].Equals("nst-paste", StringComparison.OrdinalIgnoreCase))) return false;
            return !folders.Any(f => f.StartsWith('.') || f.EndsWith("_left", StringComparison.OrdinalIgnoreCase)
                || f.Equals("editor_rewrites", StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }
}
