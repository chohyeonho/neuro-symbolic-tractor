using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Exact search over text files: everything grep can do to find lines, so a session that rides nst never needs grep.</summary>
/// <remarks>Options are grep's own flags, so a session already knows them: -F fixed text, -i ignore case, -w whole words, -v lines
/// that do not match, -o only the matched part, -c count per file, -l files with a match, -L files without one, -h no file names,
/// -C N, -A N and -B N lines of context, -m N matches per file at most, --include=GLOB and --exclude=GLOB on file names,
/// --exclude-dir=GLOB on folder names. -n, -r, -R, -H, -E and -P are what nst search always does and are taken as is.
/// Recursion never enters .git. Output stays under the trusted caps and says how many lines it left out.</remarks>
public static partial class Search
{
    public enum Mode { Lines, Count, Files, FilesWithout }

    /// <summary>A search's options, as grep's flags set them.</summary>
    public sealed record Options
    {
        public bool Fixed, IgnoreCase, Word, Invert, Only, NoNames;
        public int Before, After, Max;
        public Mode Mode = Mode.Lines;
        public List<string> Include = [], Exclude = [], ExcludeDir = [];
    }

    /// <summary>The options grep's flags in text set; an unknown flag fails naming it and the flags nst search knows.</summary>
    public static Options Parse(string text)
    {
        var o = new Options();
        var flags = Split(text);
        for (var i = 0; i < flags.Count; i++)
        {
            var flag = flags[i];
            int Number()
            {
                var (name, value) = flag.StartsWith("--", StringComparison.Ordinal) ? (flag[..flag.IndexOf('=')], flag[(flag.IndexOf('=') + 1)..])
                    : flag.Length > 2 ? (flag[..2], flag[2..])
                    : (flag, i + 1 < flags.Count ? flags[++i] : "");
                return int.TryParse(value, out var n) && n >= 0 ? n : throw new InvalidOperationException($"nst search: {name} takes a whole number, not '{value}'");
            }
            string Glob() => flag.Contains('=') ? flag[(flag.IndexOf('=') + 1)..] : i + 1 < flags.Count ? flags[++i] : throw new InvalidOperationException($"nst search: {flag} takes a glob");
            if (flag.StartsWith("--", StringComparison.Ordinal))
            {
                var name = flag.Contains('=') ? flag[..flag.IndexOf('=')] : flag;
                switch (name)
                {
                    case "--fixed-strings": o.Fixed = true; break;
                    case "--ignore-case": o.IgnoreCase = true; break;
                    case "--word-regexp": o.Word = true; break;
                    case "--invert-match": o.Invert = true; break;
                    case "--only-matching": o.Only = true; break;
                    case "--count": o.Mode = Mode.Count; break;
                    case "--files-with-matches": o.Mode = Mode.Files; break;
                    case "--files-without-match": o.Mode = Mode.FilesWithout; break;
                    case "--no-filename": o.NoNames = true; break;
                    case "--context": o.Before = o.After = Number(); break;
                    case "--after-context": o.After = Number(); break;
                    case "--before-context": o.Before = Number(); break;
                    case "--max-count": o.Max = Number(); break;
                    case "--include" or "--glob": o.Include.Add(Glob()); break;
                    case "--exclude": o.Exclude.Add(Glob()); break;
                    case "--exclude-dir": o.ExcludeDir.Add(Glob()); break;
                    case "--line-number" or "--recursive" or "--with-filename" or "--extended-regexp" or "--perl-regexp": break;
                    default: throw Unknown(flag);
                }
                continue;
            }
            if (flag.Length < 2 || flag[0] != '-') throw Unknown(flag);
            for (var k = 1; k < flag.Length; k++)
            {
                var c = flag[k];
                if (c is 'C' or 'A' or 'B' or 'm')
                {
                    flag = "-" + flag[k..];
                    var n = Number();
                    if (c == 'C') o.Before = o.After = n; else if (c == 'A') o.After = n; else if (c == 'B') o.Before = n; else o.Max = n;
                    break;
                }
                switch (c)
                {
                    case 'F': o.Fixed = true; break;
                    case 'i': o.IgnoreCase = true; break;
                    case 'w': o.Word = true; break;
                    case 'v': o.Invert = true; break;
                    case 'o': o.Only = true; break;
                    case 'c': o.Mode = Mode.Count; break;
                    case 'l': o.Mode = Mode.Files; break;
                    case 'L': o.Mode = Mode.FilesWithout; break;
                    case 'h': o.NoNames = true; break;
                    case 'n' or 'r' or 'R' or 'H' or 'E' or 'P': break;
                    default: throw Unknown("-" + c);
                }
            }
        }
        return o;
    }

    static InvalidOperationException Unknown(string flag) =>
        new($"nst search does not know the option {flag}; it knows -F -i -w -v -o -c -l -L -h -C N -A N -B N -m N --include=GLOB --exclude=GLOB --exclude-dir=GLOB, and takes -n -r -R -H -E -P as given");

    /// <summary>text split at spaces, keeping what single or double quotes hold together.</summary>
    static List<string> Split(string text)
    {
        var parts = new List<string>();
        var part = new StringBuilder();
        char quote = '\0';
        var any = false;
        foreach (var c in text)
        {
            if (quote != '\0') { if (c == quote) quote = '\0'; else part.Append(c); }
            else if (c is '"' or '\'') { quote = c; any = true; }
            else if (char.IsWhiteSpace(c)) { if (part.Length > 0 || any) parts.Add(part.ToString()); part.Clear(); any = false; }
            else part.Append(c);
        }
        if (part.Length > 0 || any) parts.Add(part.ToString());
        return parts;
    }

    /// <summary>The pattern as the regular expression the options make of it.</summary>
    public static Regex Pattern(string pattern, Options o)
    {
        var body = o.Fixed ? Regex.Escape(pattern) : pattern;
        if (o.Word) body = $@"(?<![\p{{L}}\p{{N}}_])(?:{body})(?![\p{{L}}\p{{N}}_])";
        try { return new Regex(body, (o.IgnoreCase ? RegexOptions.IgnoreCase : 0) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)); }
        catch (ArgumentException e) { throw new InvalidOperationException($"nst search: {pattern} is not a regular expression ({e.Message}); add -F to search for it as fixed text", e); }
    }

    [NstAction("search", "search text files for a regular expression, or fixed text with -F: where is a file or folder, or every work root when left out; options are grep's flags, such as \"-i -C 2 --include=*.md\"", 2)]
    public static int Find(TextWriter output, string pattern, string where = "", string options = "")
    {
        var o = Parse(options);
        var index = where.Length > 0 ? null : CorpusIndex.Shared();
        var files = (index is null ? Files(Settings.Full(where), o) : Files(index, o)).ToList();
        IReadOnlyList<string> roots = index is null ? [Settings.Full(where)] : index.Roots;
        var regex = Pattern(pattern, o);
        // A word that names only a folder or a file, such as a project's folder, is found by its name too.
        var named = o.Mode == Mode.Lines ? Named(files, roots, regex) : [];
        foreach (var path in named) output.WriteLine($"{path} (its name matches)");
        var code = Print(output, files, regex, o, $"{pattern} in {(where.Length > 0 ? where : "the work roots")}",
            Actions.MaxOutputLines - Actions.ReasonLines - named.Count, Actions.MaxOutputChars - Actions.ReasonChars - named.Sum(n => n.Length + 40));
        return named.Count > 0 ? 0 : code;
    }

    /// <summary>The most folder and file names one search prints.</summary>
    const int NamedMax = 10;

    /// <summary>The folders and files among files and the folders above them, below roots, whose own name regex matches, shortest path first.</summary>
    public static List<string> Named(IReadOnlyList<string> files, IReadOnlyList<string> roots, Regex regex)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
            for (var path = file; !string.IsNullOrEmpty(path) && !roots.Any(r => string.Equals(Path.TrimEndingDirectorySeparator(r), path, StringComparison.OrdinalIgnoreCase))
                && Path.GetFileName(path) is { Length: > 0 } name; path = Path.GetDirectoryName(path))
                if (regex.IsMatch(name)) found.Add(path);
        return found.OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).Take(NamedMax).ToList();
    }

    /// <summary>The text files under where, a file or folder: like grep -r, only .git is left out, and what the globs leave out.</summary>
    public static IEnumerable<string> Files(string where, Options o)
    {
        if (!File.Exists(where) && !Directory.Exists(where)) throw new InvalidOperationException($"nst search: {where} is neither a file nor a folder");
        return Corpus.Walk(where, leaveOut: false).Where(f => Wanted(f.Path, where, o) && Corpus.IsText(f.Path)).Select(f => f.Path);
    }

    /// <summary>The text files under the index's roots, leaving out what the index leaves out; a file whose stamp the index holds is
    /// judged text or not as the index judged it, without opening it.</summary>
    public static IEnumerable<string> Files(CorpusIndex index, Options o)
    {
        var known = index.Load(withWords: false).Entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
        foreach (var root in index.Roots)
            foreach (var f in Corpus.Walk(root, leaveOut: true))
                if (Wanted(f.Path, root, o)
                    && (known.TryGetValue(f.Path, out var e) && e.Length == f.Length && e.Ticks == f.Ticks ? e.Text : Corpus.IsText(f.Path)))
                    yield return f.Path;
    }

    /// <summary>Whether the globs let the file at path, under root, be searched.</summary>
    static bool Wanted(string path, string root, Options o)
    {
        var name = Path.GetFileName(path);
        if (o.Include.Count > 0 && !o.Include.Any(g => FileSystemName.MatchesSimpleExpression(g, name))) return false;
        if (o.Exclude.Any(g => FileSystemName.MatchesSimpleExpression(g, name))) return false;
        if (o.ExcludeDir.Count == 0) return true;
        var folder = Path.GetDirectoryName(Path.GetRelativePath(root, path)) ?? "";
        return !folder.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
            .Any(part => o.ExcludeDir.Any(g => FileSystemName.MatchesSimpleExpression(g, part)));
    }

    /// <summary>One file's result: its matches, and the lines it prints, of which only the first are kept.</summary>
    sealed record Result(string Path, int Matches, List<string> Lines, int Unkept);

    /// <summary>Searches files and prints what grep would, in the order of the paths, within maxLines lines and maxChars characters;
    /// when the caps cut it, the last line says how many lines were left out. No match prints so and returns 1, as grep does.</summary>
    public static int Print(TextWriter output, IEnumerable<string> files, Regex regex, Options o, string asked, int maxLines, int maxChars)
    {
        var results = new ConcurrentBag<Result>();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, path =>
        {
            if (Scan(path, regex, o, maxLines) is { } result) results.Add(result);
        });
        var printed = results.OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase).SelectMany(r => Printed(r, o));
        var (lines, chars, left) = (0, 0, 0);
        var newline = output.NewLine.Length;
        const int NoteRoom = 200;
        foreach (var (line, unkept) in printed)
        {
            // The -- that parts one file's context groups from the last file's has nothing before it in the first file.
            if (line == "--" && lines == 0 && left == 0) continue;
            if (left == 0 && lines < maxLines - 1 && chars + line.Length + newline <= maxChars - NoteRoom)
            {
                output.WriteLine(line);
                (lines, chars) = (lines + 1, chars + line.Length + newline);
            }
            else left++;
            left += unkept;
        }
        if (left > 0) output.WriteLine($"[{left} more lines left out by the output cap; narrow where, the pattern or --include, or count with -c or list files with -l]");
        if (lines + left > 0) return 0;
        output.WriteLine(o.Mode == Mode.FilesWithout ? $"every file matches {asked}" : $"no line matches {asked}");
        return 1;
    }

    /// <summary>The lines a file's result prints, each with how many lines after it were not kept.</summary>
    static IEnumerable<(string Line, int Unkept)> Printed(Result r, Options o) => o.Mode switch
    {
        Mode.Count => [(o.NoNames ? $"{r.Matches}" : $"{r.Path}:{r.Matches}", 0)],
        Mode.Files or Mode.FilesWithout => [(r.Path, 0)],
        _ => r.Lines.Select((l, i) => (l, i == r.Lines.Count - 1 ? r.Unkept : 0)),
    };

    /// <summary>Reads the file at path once and finds its matches; null when it prints nothing. Lines past keep are counted, not kept.</summary>
    static Result? Scan(string path, Regex regex, Options o, int keep)
    {
        var lines = new List<string>();
        var unkept = 0;
        var name = o.NoNames ? "" : path;
        void Emit(string line) { if (lines.Count < keep) lines.Add(line); else unkept++; }
        var before = new Queue<(int No, string Text)>();
        int no = 0, matches = 0, after = 0, last = 0;
        var context = o.Before > 0 || o.After > 0;
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string? text;
            while ((text = reader.ReadLine()) is not null)
            {
                no++;
                if (o.Max > 0 && matches >= o.Max)
                {
                    if (after-- > 0) { Emit(Line(name, no, '-', text, null)); last = no; continue; }
                    break;
                }
                bool hit;
                try { hit = regex.IsMatch(text) != o.Invert; }
                catch (RegexMatchTimeoutException) { hit = false; }
                if (hit)
                {
                    matches++;
                    if (o.Mode is Mode.Files or Mode.FilesWithout) break;
                    if (o.Mode != Mode.Lines) continue;
                    if (context && last > 0 && no - before.Count > last + 1) Emit("--");
                    foreach (var (n, t) in before) Emit(Line(name, n, '-', t, null));
                    before.Clear();
                    if (o.Only && !o.Invert)
                        foreach (Match m in regex.Matches(text)) Emit(Line(name, no, ':', m.Value, null));
                    else Emit(Line(name, no, ':', text, o.Invert ? null : regex));
                    (last, after) = (no, o.After);
                }
                else if (o.Mode == Mode.Lines)
                {
                    if (after > 0) { after--; Emit(Line(name, no, '-', text, null)); last = no; }
                    else if (o.Before > 0) { before.Enqueue((no, text)); if (before.Count > o.Before) before.Dequeue(); }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        if (o.Mode == Mode.FilesWithout) return matches == 0 ? new(path, 0, [], 0) : null;
        if (matches == 0) return null;
        // grep puts -- between the context groups of different files too.
        if (context && o.Mode == Mode.Lines) lines.Insert(0, "--");
        return new(path, matches, lines, unkept);
    }

    /// <summary>A printed line, grep's way: path, line number and text joined by ':' for a match and '-' for context. A line wider
    /// than Corpus.Wide shows the part around its first match, or its start, and says where it was cut.</summary>
    static string Line(string name, int no, char sep, string text, Regex? regex)
    {
        var head = name.Length > 0 ? $"{name}{sep}{no}{sep}" : $"{no}{sep}";
        return head + Corpus.Snippet(text, regex?.Match(text) is { Success: true } m ? m.Index : 0);
    }
}
