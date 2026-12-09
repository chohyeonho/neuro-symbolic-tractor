using System.Text;

namespace Nst;

/// <summary>A line of a text file under the work roots that a turn recalls: the file, the line's number and text, its score (each
/// word of the turn it or its path names counts one, one more when named by the word itself, and again when the path names it, as
/// a file named by a word is about it), whether it only quotes the turn
/// whole, as a line asking it does, how many words the path names, whether it holds the turn as written, the file's length, and
/// how close it is in meaning.</summary>
public sealed record RecalledLine(string Path, int Line, string Text, int Named, bool Mention, int ByPath, bool Phrase, long Length, float Meaning);

public sealed partial class Recall
{
    /// <summary>How many files that name the query best are read for their best line.</summary>
    public const int Candidates = 200;

    /// <summary>The words of query in the order written, each once.</summary>
    public static List<string> QueryWords(string query) =>
        [.. query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).SelectMany(w => Corpus.Words(w)).Distinct()];

    /// <summary>The lines of the indexed text files that query recalls, at most limit, best first: by score, as exact words are what
    /// call a line up; then a line that answers before one that only quotes the query; then a line holding the query as written;
    /// then a file whose path names more of it, as it is about it; then the shorter file; then meaning, which orders lines but
    /// calls none up. A line that several files hold word for word is one piece of knowledge and comes once, from the newest file.</summary>
    /// <remarks>Meaning alone cannot call a line up: multilingual-e5-small puts any two short Korean lines at a cosine of about 0.75
    /// or more. So the index picks the files that name the query best, each file gives its best line, and meaning breaks ties.
    /// within, when given, keeps only the files whose path it holds true for.</remarks>
    public static IReadOnlyList<RecalledLine> Lines(CorpusIndex index, string query, ITextEmbedder? embedder, int limit, Func<string, bool>? within = null)
    {
        var words = QueryWords(query);
        if (words.Count == 0) return [];
        var phrase = query.Trim();
        var best = new List<RecalledLine>();
        foreach (var (path, _) in index.Candidates(words, Candidates, within))
            if (BestLine(path, words, phrase) is { } line) best.Add(line);
        static IOrderedEnumerable<RecalledLine> Rank(IEnumerable<RecalledLine> lines) =>
            lines.OrderByDescending(b => b.Named).ThenBy(b => b.Mention).ThenByDescending(b => b.Phrase)
                .ThenByDescending(b => b.ByPath).ThenBy(b => b.Length);
        // Of the files that hold one line word for word, the newest stands for them all, at the place of the best of them.
        var ranked = Rank(best).GroupBy(b => b.Text).Select(g => g.MaxBy(b => File.GetLastWriteTimeUtc(b.Path))!).ToList();
        // Meaning orders only the lines that tie on all the rest, among those that could still be shown.
        var shown = ranked.Take(limit).ToList();
        if (shown.Count == 0) return [];
        var last = shown[^1];
        var tied = ranked.Where(b => (b.Named, b.Mention, b.Phrase, b.ByPath, b.Length) == (last.Named, last.Mention, last.Phrase, last.ByPath, last.Length)).ToList();
        if (tied.Count > 1 && embedder is not null)
        {
            var vectors = embedder.Embed([.. tied.Select(b => b.Text)], query: false);
            var q = embedder.Embed([phrase], query: true)[0];
            var meaning = tied.Select((b, i) => (b, m: vectors[i].Zip(q, (x, y) => x * y).Sum())).ToDictionary(t => (t.b.Path, t.b.Line), t => t.m);
            ranked = [.. Rank(ranked.Select(b => meaning.TryGetValue((b.Path, b.Line), out var m) ? b with { Meaning = m } : b)).ThenByDescending(b => b.Meaning)];
        }
        return [.. ranked.Take(limit)];
    }

    /// <summary>The line of the file at path with the best score, its path's words counted with its own; null when no line names a
    /// query word. A tie goes to a line that does not only quote the query, then to one holding it as written, then to the first.</summary>
    static RecalledLine? BestLine(string path, List<string> words, string phrase)
    {
        var byPath = CorpusIndex.PathBits(path, words);
        RecalledLine? best = null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            var length = file.Length;
            using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string? text;
            var no = 0;
            while ((text = reader.ReadLine()) is not null)
            {
                no++;
                // A long line, such as one line of a JSON log, holds every word somewhere, so it is judged by its parts as wide
                // as a line is shown: the words of the query must stand together.
                for (var start = 0; start == 0 || start + Corpus.Wide / 2 < text.Length; start += Corpus.Wide / 2)
                {
                    var part = text.Length <= Corpus.Wide ? text : text.Substring(start, Math.Min(Corpus.Wide, text.Length - start));
                    var named = Corpus.Named(Corpus.Words(part), words);
                    if (named == 0) continue;
                    var score = Corpus.Score(named | byPath) + Corpus.Score(byPath);
                    var written = part.Contains(phrase, StringComparison.OrdinalIgnoreCase);
                    var mention = written && Quotes(part, phrase);
                    if (best is null || (score, !mention, written).CompareTo((best.Named, !best.Mention, best.Phrase)) > 0)
                    {
                        var at = start + words.Select(w => part.IndexOf(w, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
                        best = new(path, no, Corpus.Snippet(text, at), score, mention, Corpus.Score(byPath), written, length, 0);
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        return best;
    }

    static readonly (char Open, char Close)[] QuoteMarks = [('"', '"'), ('\'', '\''), ('`', '`'), ('“', '”'), ('‘', '’'), ('「', '」'), ('『', '』')];

    /// <summary>Whether text holds phrase whole between a pair of quote marks, a JSON-escaped pair among them: a line that asks for
    /// the query or names it does so, while a line that answers it rarely quotes the question word for word.</summary>
    static bool Quotes(string text, string phrase)
    {
        var plain = text.Replace("\\\"", "\"");
        return QuoteMarks.Any(q => plain.Contains($"{q.Open}{phrase}{q.Close}", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Prints each line query recalls from the text files under the index's roots as path:line: text.</summary>
    public static void PrintLines(TextWriter output, CorpusIndex index, string query, ITextEmbedder embedder, int limit)
    {
        var lines = Lines(index, query, embedder, limit);
        if (lines.Count == 0) { output.WriteLine("no line under the work roots names a word of it"); return; }
        foreach (var line in lines) output.WriteLine($"{line.Path}:{line.Line}: {line.Text}");
    }
}
