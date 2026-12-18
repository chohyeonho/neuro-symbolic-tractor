using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The owner's reading list, wiki/안 읽은 문서.md of the .wiki a report lies in: tell puts each report it takes there,
/// so a report that is done is listed for him though no session remembers to list it.</summary>
/// <remarks>His words 2026-11-27 19:33 and 2026-12-18 21:28: a finished report was missing from the list. An entry is the list's own
/// form: an unchecked task line "- [ ] [title](&lt;../path&gt;)", its gist indented two spaces under it, two blank lines between entries,
/// a new one at the bottom just before the hidden layer. A link to the report already there, checked or not, leaves the list as it is,
/// and no other line is ever changed, since he checks a box himself and a session never does.</remarks>
public static partial class ReadingList
{
    /// <summary>The list's file name, in the wiki folder of a .wiki.</summary>
    public const string Page = "안 읽은 문서.md";

    [GeneratedRegex(@"\]\(<(?<path>[^>]+)>\)|\]\((?<path>[^)<>\s]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"^\d{4}_")]
    private static partial Regex DatePrefix();

    [GeneratedRegex(@"(?<=[.!?。])\s")]
    private static partial Regex SentenceEnd();

    /// <summary>The reading list of the .wiki report lies in: the first folder named .wiki above it, then wiki/안 읽은 문서.md; null when
    /// no .wiki folder is above it.</summary>
    public static string? Of(string report)
    {
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(report)); folder is not null; folder = Path.GetDirectoryName(folder))
            if (Path.GetFileName(folder).Equals(".wiki", StringComparison.OrdinalIgnoreCase)) return Path.Combine(folder, "wiki", Page);
        return null;
    }

    /// <summary>Puts report into its reading list when no link there names it yet, and says in one line what it did; never throws, so a
    /// list that cannot be written never stops tell.</summary>
    public static string Add(string report)
    {
        try
        {
            var path = Path.GetFullPath(report);
            if (Of(path) is not { } list) return $"nst: {ChatWindow.Line(path)} lies in no .wiki folder, so no reading list took it";
            if (!File.Exists(list)) return $"nst: no reading list at {ChatWindow.Line(list)}, so the report was not listed";
            var body = TextFile.Load(path).Text;
            var link = Path.GetRelativePath(Path.GetDirectoryName(list)!, path).Replace('\\', '/');
            var entry = $"- [ ] [{Title(body, path)}](<{link}>)";
            if (Gist(body) is { Length: > 0 } gist) entry += "\n  " + gist;
            // Read and written while this process alone holds the list's lock, as the decision list is, so a report another tell
            // listed meanwhile is kept; the write replaces the file whole, so he never sees it half written.
            return ListLock.Hold(list, () =>
            {
                var file = TextFile.Load(list);
                if (Holds(file.Text, list, path)) return $"already in the reading list {list}";
                file.Replace(Insert(file.Text, entry));
                return $"listed in the reading list {list}: {entry.Split('\n')[0]}";
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return $"nst: the reading list was not changed: {ChatWindow.Line(e.Message)}";
        }
    }

    /// <summary>Whether a link in text, the list at list, names the file report, resolved against the list's folder.</summary>
    public static bool Holds(string text, string list, string report)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(list))!;
        var target = Path.GetFullPath(report);
        foreach (Match m in Link().Matches(text))
        {
            var written = m.Groups["path"].Value;
            if (written.Contains("://", StringComparison.Ordinal)) continue;
            foreach (var candidate in new[] { written, Unescape(written) })
            {
                string full;
                try { full = Path.GetFullPath(Path.Combine(folder, candidate.Split('#')[0])); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
                if (string.Equals(full, target, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;

        static string Unescape(string s)
        {
            try { return Uri.UnescapeDataString(s); }
            catch (UriFormatException) { return s; }
        }
    }

    /// <summary>The report's title: its first # line, else its file name without the date prefix, as 1218_ in 1218_제목.md.</summary>
    public static string Title(string text, string path)
    {
        foreach (var line in Shown(text))
            if (line.StartsWith("# ", StringComparison.Ordinal) && line[2..].Trim().Length > 0) return line[2..].Trim();
        return DatePrefix().Replace(Path.GetFileNameWithoutExtension(path), "");
    }

    /// <summary>The report's gist in one line: the first > quote line after its title, else the first sentence of its first body
    /// paragraph; whole, however long; empty when it has neither.</summary>
    public static string Gist(string text)
    {
        var lines = Shown(text).ToList();
        var title = lines.FindIndex(l => l.StartsWith("# ", StringComparison.Ordinal));
        var after = lines.Skip(title + 1).ToList();
        var cut = after.FindIndex(l => l.StartsWith("## ", StringComparison.Ordinal));
        var head = cut < 0 ? after : after.Take(cut).ToList();
        foreach (var line in head)
        {
            var t = line.Trim();
            if (t.StartsWith(">", StringComparison.Ordinal) && !t.StartsWith("> [!", StringComparison.Ordinal) && t.TrimStart('>').Trim().Length > 0)
                return OneLine(t.TrimStart('>').Trim());
        }
        var paragraph = new List<string>();
        foreach (var line in after)
        {
            var t = line.Trim();
            if (t.Length == 0) { if (paragraph.Count > 0) break; continue; }
            if (t.StartsWith('#') || t.StartsWith('>') || t.StartsWith('|') || t.StartsWith("```", StringComparison.Ordinal) || t.StartsWith("---", StringComparison.Ordinal))
            {
                if (paragraph.Count > 0) break;
                continue;
            }
            paragraph.Add(t);
        }
        if (paragraph.Count == 0) return "";
        var body = OneLine(string.Join(" ", paragraph));
        return SentenceEnd().Split(body, 2)[0].Trim();

        static string OneLine(string s) => Regex.Replace(s, @"\s+", " ").Trim();
    }

    /// <summary>text's lines outside its %% hidden blocks, as ReportShape counts them.</summary>
    static IEnumerable<string> Shown(string text)
    {
        var hidden = false;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            var marks = Regex.Matches(line, "%%").Count;
            if (!hidden && marks == 0) yield return line;
            if (marks % 2 == 1) hidden = !hidden;
        }
    }

    /// <summary>text, the list, with entry added at its bottom: two blank lines after the last entry, then entry, then one blank line
    /// before the hidden layer that ends the page, or at the end when it has none; every other line as it was, in the list's line end.</summary>
    public static string Insert(string text, string entry)
    {
        var end = TextFile.EndingOf(text) ?? "\n";
        var lines = TextFile.Lines(text);
        // The line that opens the last hidden block, kept only when nothing but blank lines follows the block's close.
        int? open = null;
        var hidden = false;
        var trailing = true;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = text.Substring(lines[i].Start, lines[i].Length);
            var marks = Regex.Matches(line, "%%").Count;
            if (!hidden && marks % 2 == 1) { open = i; trailing = false; }
            else if (!hidden && marks == 0 && line.Trim().Length > 0) { open = null; }
            if (marks % 2 == 1) { hidden = !hidden; if (!hidden) trailing = true; }
        }
        var block = TextFile.WithEnding(entry, end);
        // A block still open at the end hides the rest of the page, so the entry goes before it too.
        if (open is { } at && (trailing || hidden))
        {
            var start = lines[at].Start;
            return text[..start].TrimEnd('\r', '\n') + end + end + end + block + end + end + text[start..];
        }
        return text.TrimEnd('\r', '\n') + end + end + end + block + end;
    }
}
