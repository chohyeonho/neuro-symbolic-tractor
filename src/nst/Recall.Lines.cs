using System.Text;

namespace Nst;

/// <summary>A line of a text file under the work roots that a turn recalls: the file, the line's number and text, how many words of
/// the turn it names, whether it holds the turn's words as written, how close it is in meaning, and whether it only quotes the
/// turn whole, as a line asking it does.</summary>
public sealed record RecalledLine(string Path, int Line, string Text, int Named, bool Phrase, float Meaning, bool Mention = false);

public sealed partial class Recall
{
    /// <summary>How many files with the most of the query's words are read for their best line.</summary>
    public const int Candidates = 200;

    /// <summary>The words of query in the order written, each once.</summary>
    public static List<string> QueryWords(string query) =>
        [.. query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).SelectMany(w => Corpus.Words(w)).Distinct()];

    /// <summary>The lines of the indexed text files that query recalls, at most limit: words first, as exact words are what call a
    /// line up, then a line that answers before one that only quotes the query, then the query as written, then meaning, which
    /// orders lines but calls none up.</summary>
    /// <remarks>Meaning alone cannot call a line up: multilingual-e5-small puts any two short Korean lines at a cosine of about 0.75
    /// or more. So the index picks the files that hold the most words, each file gives its best line, and meaning breaks ties.</remarks>
    public static IReadOnlyList<RecalledLine> Lines(CorpusIndex index, string query, ITextEmbedder embedder, int limit)
    {
        var words = QueryWords(query);
        if (words.Count == 0) return [];
        var phrase = query.Trim();
        var best = new List<RecalledLine>();
        foreach (var (path, _) in index.Candidates(words, Candidates))
            if (BestLine(path, words, phrase) is { } line) best.Add(line);
        if (best.Count > 1)
        {
            var vectors = embedder.Embed([.. best.Select(b => b.Text)], query: false);
            var q = embedder.Embed([phrase], query: true)[0];
            for (var i = 0; i < best.Count; i++)
                best[i] = best[i] with { Meaning = vectors[i].Zip(q, (a, b) => a * b).Sum() };
        }
        return [.. best.OrderByDescending(b => b.Named).ThenBy(b => b.Mention).ThenByDescending(b => b.Phrase).ThenByDescending(b => b.Meaning).Take(limit)];
    }

    /// <summary>The line of the file at path that names the most query words, with those its path names counted too; null when no
    /// line names one. A tie goes to a line that does not only quote the query, then to one holding it as written, then to the first.</summary>
    static RecalledLine? BestLine(string path, List<string> words, string phrase)
    {
        var byPath = CorpusIndex.PathBits(path, words);
        RecalledLine? best = null;
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string? text;
            var no = 0;
            while ((text = reader.ReadLine()) is not null)
            {
                no++;
                var held = Corpus.Words(text);
                uint named = 0;
                for (var q = 0; q < words.Count && q < 32; q++)
                    if (held.Any(w => Corpus.Names(words[q], w))) named |= 1u << q;
                if (named == 0) continue;
                var count = System.Numerics.BitOperations.PopCount(named | byPath);
                var written = text.Contains(phrase, StringComparison.OrdinalIgnoreCase);
                var mention = written && Quotes(text, phrase);
                if (best is null || (count, !mention, written).CompareTo((best.Named, !best.Mention, best.Phrase)) > 0)
                {
                    var at = words.Select(w => text.IndexOf(w, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
                    best = new(path, no, Corpus.Snippet(text, at), count, written, 0, mention);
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
