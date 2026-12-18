using System.Globalization;

namespace Nst;

/// <summary>A line his line recalls from the rules or from his own earlier lines: where it is, its text, when it was written
/// when known, and its score.</summary>
public sealed record PointLine(string Where, string Text, DateTime? At, double Score);

public sealed partial class Recall
{
    /// <summary>Whether word w of a text is akin to word q of his line: Corpus.Match names it, or both are one Korean stem of at
    /// least two characters, Korean or a number and its counter, with a Korean ending of at most two syllables each or the copula
    /// 이라 and one more, as 소넷이야 and 소넷이랑, 워커가 and 워커는, or 2번이라서 and 2번보다.</summary>
    public static bool Akin(string q, string w)
    {
        if (Corpus.Match(q, w) > 0) return true;
        var shared = 0;
        while (shared < q.Length && shared < w.Length && q[shared] == w[shared]) shared++;
        return shared >= 2 && Stem(q.AsSpan(0, shared)) && Ending(q.AsSpan(shared)) && Ending(w.AsSpan(shared));
    }

    /// <summary>Whether text is a Korean stem: Korean, or a number and its Korean counter, as 2번 in 2번이라서 and 2번보다.</summary>
    static bool Stem(ReadOnlySpan<char> text)
    {
        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits])) digits++;
        return digits < text.Length && Hangul(text[digits..]);
    }

    /// <summary>Whether text is a Korean ending a stem takes: at most two syllables, as 은 or 이랑, or the copula 이라 and at most
    /// one more, as 이라서 or 이라는.</summary>
    static bool Ending(ReadOnlySpan<char> text) =>
        Hangul(text) && (text.Length <= 2 || (text.Length == 3 && text.StartsWith("이라")));

    static bool Hangul(ReadOnlySpan<char> text)
    {
        foreach (var c in text) if (c is < '가' or > '힣') return false;
        return true;
    }

    /// <summary>The lines of texts his line names best, at most limit, best first. Each word of his line counts by how rare it is
    /// among texts, so a word few of them hold, as 소넷 among his lines, outweighs one most of them hold, as nst or 워커; a line
    /// must name at least two of his words, or his only word, and his line itself, quoted back, is no recall of it. A tie goes to
    /// the newer line.</summary>
    public static List<PointLine> Points(string line, IReadOnlyList<PointLine> texts, int limit, int least = 2)
    {
        var query = QueryWords(line);
        if (query.Count == 0 || texts.Count == 0) return [];
        var named = Named(query, texts);
        var weight = Weights(query, named);
        least = Math.Min(least, query.Count);
        var plain = line.Trim();
        return [.. texts.Select((t, i) => (t, count: System.Numerics.BitOperations.PopCount(named[i]), score: Score(named[i], weight)))
            .Where(x => x.count >= least && x.t.Text.Trim() != plain)
            .OrderByDescending(x => x.score).ThenByDescending(x => x.t.At ?? DateTime.MinValue)
            .Take(limit).Select(x => x.t with { Score = x.score })];
    }

    /// <summary>For each text, which words of query it names, one bit a word. Each distinct word of the texts is weighed against
    /// query once, so thousands of his lines are read in a moment.</summary>
    static ulong[] Named(IReadOnlyList<string> query, IReadOnlyList<PointLine> texts)
    {
        var akin = new Dictionary<string, ulong>(StringComparer.Ordinal);
        return [.. texts.Select(t =>
        {
            ulong bits = 0;
            foreach (var w in Corpus.Words(t.Text))
            {
                if (!akin.TryGetValue(w, out var b))
                {
                    b = 0;
                    for (var q = 0; q < query.Count && q < 64; q++) if (Akin(query[q], w)) b |= 1ul << q;
                    akin[w] = b;
                }
                bits |= b;
            }
            return bits;
        })];
    }

    /// <summary>How much each word of query counts: the fewer texts name it, the more.</summary>
    static double[] Weights(IReadOnlyList<string> query, ulong[] named) =>
        [.. query.Select((_, q) => Math.Log((named.Length + 1.0) / (named.Count(b => (b >> q & 1) != 0) + 1.0)))];

    static double Score(ulong bits, double[] weight) => weight.Select((w, q) => (bits >> q & 1) != 0 ? w : 0).Sum();

    /// <summary>His earlier lines on line's point: the best his words call up, and right after the best one, the lines of his
    /// written within ExchangeMinutes of it that name one of the rarer words of line, one weighed at least the mean, since what he said around the same question bears on it as much,
    /// though it may name only one word, such as 소넷 two minutes before he asked why the workers are Sonnet.</summary>
    public static List<PointLine> HisPoints(string line, IReadOnlyList<PointLine> his, int limit)
    {
        var best = Points(line, his, limit);
        if (best.Count == 0 || best[0].At is not { } at) return best;
        var query = QueryWords(line);
        var named = Named(query, his);
        var weight = Weights(query, named);
        var mean = weight.Average();
        var rare = Enumerable.Range(0, Math.Min(query.Count, 64)).Where(q => weight[q] >= mean).Aggregate(0ul, (b, q) => b | 1ul << q);
        var plain = line.Trim();
        var exchange = his.Select((h, i) => (h, bits: named[i]))
            .Where(x => (x.bits & rare) != 0 && x.h.At is { } t && Math.Abs((t - at).TotalMinutes) <= ExchangeMinutes && x.h.Text.Trim() != plain && best.All(b => b.Where != x.h.Where || b.Text != x.h.Text))
            .OrderBy(x => x.h.At).Select(x => x.h with { Where = x.h.Where + ", in the same exchange" }).ToList();
        return [best[0], .. exchange, .. best.Skip(1)];
    }

    /// <summary>How many minutes around his best matching earlier line the lines of the same exchange are taken from.</summary>
    const int ExchangeMinutes = 10;

    /// <summary>Every line of the rule notes: the Markdown files of Home's wiki inside a folder TheoryFolders names, and of each
    /// folder RuleFolders names, Home-relative or from ~, such as the October rules kept in the wiki's raw folder.</summary>
    public static List<PointLine> RuleLines(bool withOwn = true)
    {
        var home = AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory);
        var wiki = HomeWiki();
        var theory = Settings.Value("TheoryFolders").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var files = new List<string>();
        if (Directory.Exists(wiki))
            files.AddRange(Directory.EnumerateFiles(wiki, "*.md", SearchOption.AllDirectories).Where(f => Theory(f, wiki, theory)));
        foreach (var folder in Settings.Value("RuleFolders").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var full = folder.StartsWith('~') ? Settings.Full(folder) : Path.GetFullPath(Path.Combine(home, folder));
            if (Directory.Exists(full)) files.AddRange(Directory.EnumerateFiles(full, "*.md", SearchOption.AllDirectories));
        }
        var lines = withOwn ? OwnRuleLines() : [];
        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] text;
            try { text = File.ReadAllLines(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            Add(lines, file, text);
        }
        return lines;
    }

    /// <summary>Adds each line of a rule note that holds text, with where it is and the heading it stands under.</summary>
    static void Add(List<PointLine> lines, string where, string[] text)
    {
        string? heading = null;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i].StartsWith('#') && text[i].TrimStart('#').StartsWith(' ')) { heading = text[i].Trim(); continue; }
            if (text[i].Trim().Length > 0) lines.Add(new($"{where}:{i + 1}{(heading is null ? "" : $", under {heading}")}", text[i].Trim(), null, 0));
        }
    }

    /// <summary>Every line of nst's own rule notes, such as his three kinds of fixes, with where each stands: read live from nst's
    /// checkout, else from the copy built into nst (RuleNotes); recall reads them first, so a session or skim finds them whatever
    /// its Home holds, and a note written a moment ago.</summary>
    public static List<PointLine> OwnRuleLines()
    {
        var lines = new List<PointLine>();
        foreach (var (where, text) in RuleNotes.All()) Add(lines, where, text);
        return lines;
    }

    /// <summary>Every line of his in the chat windows: nst's own, and each folder the machine file's HisWindows lists, kept in the
    /// same shape, such as skim's reply_window; each with when he wrote it.</summary>
    public static List<PointLine> HisEarlierLines()
    {
        var machine = Settings.Machine();
        var owner = machine.TryGetValue("OwnerName", out var name) && name.Count == 1 ? name[0] : "";
        var windows = new List<string> { HisLines.Own(Environment.CurrentDirectory) };
        if (HisLines.Given() is { } given) windows.Add(given);
        if (machine.TryGetValue("HisWindows", out var more)) windows.AddRange(more.Select(Settings.Full));
        return [.. windows.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(w => HisLines.Since(w, DateTime.UnixEpoch.AddDays(1), hisOnly: true))
            .Where(m => m.His && Written(m.Who, owner)).Select(m => new PointLine(m.At.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), m.Text, m.At, 0))];
    }

    /// <summary>Whether who, as a window names a message's writer, is the owner: his name alone, as nst's chat posts it, or his name
    /// and whom he wrote to, as 현호님 → 생산; any writer when the machine file names no owner.</summary>
    static bool Written(string who, string owner) =>
        owner.Length == 0 || who == owner || who.StartsWith(owner + " ", StringComparison.Ordinal);

    /// <summary>Prints the rule lines, then his earlier lines, that line recalls, each under its head; a head with none says so.</summary>
    static void PrintPoints(TextWriter output, string line)
    {
        // nst's principles come first, as theory that bears on any line, so every reader of recall, skim's window too, has them.
        output.WriteLine("Principles:");
        foreach (var principle in PrincipleLines.Shown(Actions.Principles)) output.WriteLine("- " + PrincipleLines.Title(principle));
        output.WriteLine("Theory and October rules on this point:");
        // nst's own rule notes are ranked among themselves and come first: they are few and all theory, so one word of his line
        // that one of them names is enough, as 1번 in 그거 1번 아냐; the lines of the wiki and the rule folders fill the places left.
        var limit = Settings.Positive("TheoryLimit");
        var own = Points(line, OwnRuleLines(), limit, least: 1);
        List<PointLine> rules = [.. own, .. Points(line, RuleLines(withOwn: false), limit - own.Count)];
        if (rules.Count == 0) output.WriteLine("  (none names his words)");
        IReadOnlyList<Episode> cases = rules.Count == 0 ? [] : Cases(output);
        foreach (var r in rules)
        {
            output.WriteLine($"- {r.Where}\n  {Corpus.Snippet(r.Text, First(line, r.Text))}");
            WriteCases(output, r.Text, cases);
        }
        output.WriteLine("His own earlier lines on it:");
        var his = HisPoints(line, HisEarlierLines(), Settings.Positive("HisLinesLimit"));
        if (his.Count == 0) output.WriteLine("  (none names his words)");
        foreach (var h in his) output.WriteLine($"- [{h.Where}] {Corpus.Snippet(ChatWindow.Line(h.Text), First(line, ChatWindow.Line(h.Text)))}");
    }

    /// <summary>The episodes in force in the hippocampus, the cases rule lines are backed by; none, with a line to output saying
    /// why, when it cannot be read.</summary>
    static IReadOnlyList<Episode> Cases(TextWriter output)
    {
        try { return Episode.InForce(new EpisodeStore().All()); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"  (no case is shown under these lines: {e.Message})");
            return [];
        }
    }

    /// <summary>Writes under the rule line rule each episode kept as its case: its id, feeling and date, his line, the cause and
    /// what I should have done.</summary>
    static void WriteCases(TextWriter output, string rule, IReadOnlyList<Episode> episodes)
    {
        foreach (var e in Backing(rule, episodes))
        {
            output.WriteLine($"  case {e.Id} ({e.Feeling}), {e.At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}, his line: {e.Situation.Words}");
            output.WriteLine($"    cause: {e.Cause}");
            output.WriteLine($"    instead: {e.ShouldHaveDone}");
        }
    }

    /// <summary>The episodes among episodes kept as cases of the rule line rule: those whose broke is that line, or a part of it
    /// or the line a part of broke, read without Markdown marks, so a case comes only under the theory it backs.</summary>
    public static IEnumerable<Episode> Backing(string rule, IReadOnlyList<Episode> episodes)
    {
        var line = Plain(rule);
        if (line.Length == 0) return [];
        return episodes.Where(e => e.Broke is { } broke && Plain(broke) is { Length: > 0 } b
            && (b == line || (b.Length >= MinQuote && line.Contains(b, StringComparison.Ordinal)) || (line.Length >= MinQuote && b.Contains(line, StringComparison.Ordinal))));
    }

    /// <summary>How many characters a broke or a rule line holds at least to count as a quote of the other.</summary>
    const int MinQuote = 8;

    /// <summary>text without Markdown's bold and code marks and a leading list mark, its spaces one each.</summary>
    static string Plain(string text)
    {
        var words = text.Replace("*", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var mark = words.Length > 0 && (words[0] is "-" or ">" || (words[0].Length > 1 && words[0].EndsWith('.') && words[0][..^1].All(char.IsAsciiDigit)));
        return string.Join(' ', words.Skip(mark ? 1 : 0));
    }

    /// <summary>Where in text the first word akin to a word of line stands, so a long line is shown around it.</summary>
    static int First(string line, string text)
    {
        var query = QueryWords(line);
        var at = text.Length;
        foreach (var word in Corpus.Words(text).Where(w => query.Any(q => Akin(q, w))))
            if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) is var i and >= 0 && i < at) at = i;
        return at == text.Length ? 0 : at;
    }
}
