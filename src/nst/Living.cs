using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Keeps Blk's tests alive per PR by checking only what the PR's diff touches.</summary>
/// <remarks>Tests: reports a changed test contained in another's calls and asserts, and tests calling removed code.</remarks>
public static class Living
{
    /// <summary>The repositories the test check runs in: Blk only.</summary>
    public static readonly HashSet<string> Repos = new(StringComparer.OrdinalIgnoreCase) { "chohyeonho/NUNBORA-Blindcraft" };

    /// <summary>A file the PR deleted, moved or rewrote, with the lines it removed.</summary>
    public record Touched(string Path, string? OldPath, string Kind, List<string> RemovedLines);

    /// <summary>A test method with its source and its normalized calls and asserts.</summary>
    public record Test(string File, string Name, string Source, HashSet<string> Calls, HashSet<string> Asserts);

    static readonly Regex Remote = new(@"github\.com[:/]([\w.-]+/[\w.-]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase);

    /// <summary>The owner/name of the folder's origin on GitHub, or null when it has none.</summary>
    public static string? Slug(string dir, Func<string, string[], (int, string)> git)
    {
        var (rc, url) = git(dir, ["remote", "get-url", "origin"]);
        var m = rc == 0 ? Remote.Match(url.Trim()) : Match.Empty;
        return m.Success ? m.Groups[1].Value : null;
    }

    static (int, string) Git(string dir, string[] args) => PrCheck.Tool("git", dir, args);

    // ---------- diffs ----------

    static readonly Regex DeclType = new(@"\b(?:class|struct|record|interface|enum)\s+([A-Z]\w*)");

    /// <summary>Files the PR deleted, moved or rewrote (has removed lines), from a git diff -M style diff.</summary>
    public static List<Touched> TouchedCode(string diff)
    {
        var list = new List<Touched>();
        foreach (var block in Regex.Split(diff.Replace("\r\n", "\n"), @"^(?=diff --git )", RegexOptions.Multiline))
        {
            if (!block.StartsWith("diff --git ")) continue;
            var lines = block.Split('\n');
            string? oldPath = null, newPath = null; var deleted = false; var renamed = false;
            var removed = new List<string>();
            var inHunk = false;
            foreach (var l in lines)
            {
                if (!inHunk)
                {
                    if (l.StartsWith("deleted file mode")) deleted = true;
                    else if (l.StartsWith("rename from ")) { oldPath = l[12..]; renamed = true; }
                    else if (l.StartsWith("rename to ")) newPath = l[10..];
                    else if (l.StartsWith("--- ")) oldPath = l == "--- /dev/null" ? oldPath : StripPrefix(l[4..]);
                    else if (l.StartsWith("+++ ")) newPath = l == "+++ /dev/null" ? newPath : StripPrefix(l[4..]);
                    else if (l.StartsWith("@@")) inHunk = true;
                    continue;
                }
                if (l.StartsWith('-')) removed.Add(l[1..]);
            }
            if (oldPath is null && newPath is null)
            {
                var m = Regex.Match(lines[0], @"^diff --git a/(.+) b/(.+)$");
                if (m.Success) { oldPath = m.Groups[1].Value; newPath = m.Groups[2].Value; }
            }
            var kind = deleted ? "deleted" : renamed ? "moved" : removed.Count > 0 && oldPath is not null ? "rewritten" : null;
            if (kind is null) continue;
            var path = deleted ? oldPath! : newPath ?? oldPath!;
            list.Add(new Touched(path, oldPath != path ? oldPath : null, kind, removed));
        }
        return list;
    }

    /// <summary>A diff header's path without its quotes and its a/ or b/ prefix.</summary>
    static string StripPrefix(string p)
    {
        p = p.Trim();
        if (p.Length > 1 && p[0] == '"' && p[^1] == '"') p = p[1..^1];
        return p.StartsWith("a/") || p.StartsWith("b/") ? p[2..] : p;
    }

    // ---------- tests ----------

    /// <summary>An attribute that makes a method a test, NUnit or xUnit.</summary>
    internal static readonly Regex TestAttr = new(@"\[\s*(?:NUnit\.Framework\.)?(?:Test|TestCase|TestCaseSource|UnityTest|Fact|Theory)\b");

    /// <summary>The attributes and signature of a method up to its opening parenthesis, its name in the group name.</summary>
    internal static readonly Regex TestHead = new(@"(?:\[[^\[\]]*(?:\[[^\[\]]*\][^\[\]]*)*\]\s*)+(?:(?:public|internal|private|protected|static|async)\s+)*(?:void|Task|IEnumerator|ValueTask)\s+(?<name>\w+)\s*\(", RegexOptions.Singleline);

    // A receiver called through a variable (c.Add, _world.Damage) is named differently per test, so it becomes _.
    static readonly Regex LocalReceiver = new(@"(?<![\w.])[a-z_]\w*(?=\.)");
    static readonly Regex CallRx = new(@"(?:(?<new>\bnew\s+)(?<t>[A-Z][\w.]*(?:<[^<>()]*>)?)|(?:(?<recv>[A-Za-z_]\w*)\s*\.\s*)?(?<m>[A-Za-z_]\w*))\s*\(");
    static readonly Regex AssertRx = new(@"\bAssert\s*\.\s*(?<a>\w+)\s*(?<g><[^<>()]*>)?\s*\(");

    // Keywords, assertion and LINQ names: calls that say nothing about which product code a test guards.
    static readonly HashSet<string> NotProduction = new(StringComparer.Ordinal)
    {
        "if", "for", "foreach", "while", "switch", "using", "return", "lock", "catch", "nameof", "typeof", "sizeof", "default", "checked", "unchecked", "when",
        "Assert", "Is", "Has", "Does", "Throws", "Contains", "Iz", "Multiple", "Pass", "Fail", "Ignore", "Inconclusive", "Warn",
        "Select", "Where", "Single", "SingleOrDefault", "First", "FirstOrDefault", "Last", "LastOrDefault", "Count", "Any", "All", "ToList", "ToArray",
        "ToDictionary", "OrderBy", "OrderByDescending", "ThenBy", "Sum", "Min", "Max", "Skip", "Take", "Distinct", "SequenceEqual", "Concat", "ElementAt",
        "Equals", "ToString", "GetHashCode", "GetType", "EqualTo", "Within", "And", "Or", "AddRange",
    };

    /// <summary>Test methods in a file with their calls and asserts, normalized including arguments.</summary>
    public static List<Test> TestsIn(string file, string text)
    {
        var tests = new List<Test>();
        text = BlankComments(text.Replace("\r\n", "\n")); // a commented-out [Test] method is no test
        var heads = BlankLiterals(text); // an attribute inside a string literal is no test
        foreach (Match h in TestHead.Matches(heads))
        {
            if (!TestAttr.IsMatch(h.Value)) continue;
            var open = text.IndexOf('{', h.Index + h.Length);
            var arrow = text.IndexOf("=>", h.Index + h.Length, StringComparison.Ordinal);
            string src;
            if (arrow >= 0 && (open < 0 || arrow < open))
            {
                var end = text.IndexOf(';', arrow);
                src = text[(h.Index + h.Length)..(end < 0 ? text.Length : end + 1)];
            }
            else
            {
                if (open < 0) continue;
                var close = Matching(text, open, '{', '}');
                src = text[(h.Index + h.Length)..(close < 0 ? text.Length : close + 1)];
            }
            var bodyStart = src.IndexOf(')') is var p && p >= 0 ? p + 1 : 0;
            var body = StripComments(src[bodyStart..]);
            tests.Add(new Test(file, h.Groups["name"].Value, text[h.Index..(h.Index + h.Length)] + src, Calls(body), Asserts(body)));
        }
        return tests;
    }

    /// <summary>Comments turned to spaces, same length.</summary>
    internal static string BlankComments(string s)
    {
        var sb = new StringBuilder(s);
        for (var i = 0; i < s.Length; i++)
        {
            if (SkipLiteral(s, i) is not (var end and >= 0)) continue;
            if (s[i] == '/')
                for (var j = i; j <= end && j < s.Length; j++) if (s[j] != '\n') sb[j] = ' ';
            i = end;
        }
        return sb.ToString();
    }

    /// <summary>The end index when a comment, char or string starts at i, else -1.</summary>
    /// <remarks>A char literal is read only in its short shapes, so that an apostrophe inside a comment does not stretch a body to the end of the file.</remarks>
    internal static int SkipLiteral(string s, int i)
    {
        var ch = s[i];
        if (ch == '/' && i + 1 < s.Length && s[i + 1] == '/') return s.IndexOf('\n', i) is var nl && nl < 0 ? s.Length - 1 : nl - 1;
        if (ch == '/' && i + 1 < s.Length && s[i + 1] == '*') return s.IndexOf("*/", i + 2, StringComparison.Ordinal) is var e && e < 0 ? s.Length - 1 : e + 1;
        if (ch == '\'') return Regex.Match(s[i..Math.Min(s.Length, i + 8)], @"^'(?:\\[^']{1,6}|[^'\\])'") is { Success: true } lit ? i + lit.Length - 1 : -1;
        if (ch != '"') return -1;
        return SkipString(s, i);
    }

    /// <summary>The end index of the string whose first quote is at i: regular, verbatim, interpolated (holes may hold quotes and braces) or raw.</summary>
    static int SkipString(string s, int i)
    {
        var k = i - 1;
        var dollars = 0;
        var verbatim = false;
        while (k >= 0 && s[k] is '$' or '@') { if (s[k] == '$') dollars++; else verbatim = true; k--; }
        var run = 1;
        while (i + run < s.Length && s[i + run] == '"') run++;
        if (run >= 3 && !verbatim)
        {
            var close = s.IndexOf(new string('"', run), i + run, StringComparison.Ordinal);
            if (close < 0) return s.Length - 1;
            var last = close;
            while (last + 1 < s.Length && s[last + 1] == '"') last++;
            return last;
        }
        for (var j = i + 1; j < s.Length; j++)
        {
            if (!verbatim && s[j] == '\\') { j++; continue; }
            if (dollars > 0 && s[j] == '{')
            {
                if (j + 1 < s.Length && s[j + 1] == '{') { j++; continue; }
                j = HoleEnd(s, j);
                continue;
            }
            if (s[j] == '"') { if (verbatim && j + 1 < s.Length && s[j + 1] == '"') { j++; continue; } return j; }
        }
        return s.Length - 1;
    }

    /// <summary>The index of the brace that closes the interpolation hole opened at open.</summary>
    static int HoleEnd(string s, int open)
    {
        var depth = 0;
        for (var j = open; j < s.Length; j++)
        {
            if (s[j] is '"' or '\'' && SkipLiteral(s, j) is var end && end >= 0) { j = end; continue; }
            if (s[j] == '{') depth++;
            else if (s[j] == '}' && --depth == 0) return j;
        }
        return s.Length - 1;
    }

    /// <summary>Comments and the contents of string literals turned to spaces, same length, newlines and the quotes kept.</summary>
    internal static string BlankLiterals(string s)
    {
        var sb = new StringBuilder(s);
        for (var i = 0; i < s.Length; i++)
        {
            if (SkipLiteral(s, i) is not (var end and >= 0)) continue;
            if (s[i] != '\'')
                for (var j = s[i] == '"' ? i + 1 : i; j <= end && j < s.Length; j++) if (s[j] != '\n' && !(s[i] == '"' && s[j] == '"' && j == end)) sb[j] = ' ';
            i = end;
        }
        return sb.ToString();
    }

    /// <summary>The index of the bracket c that closes the bracket o at open, skipping literals and comments; -1 when it never closes.</summary>
    internal static int Matching(string s, int open, char o, char c)
    {
        var depth = 0;
        for (var i = open; i < s.Length; i++)
        {
            if (SkipLiteral(s, i) is var end && end >= 0) { i = end; continue; }
            if (s[i] == o) depth++;
            else if (s[i] == c && --depth == 0) return i;
        }
        return -1;
    }

    /// <summary>The text with its comments removed; // inside a string stays.</summary>
    static string StripComments(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (SkipLiteral(s, i) is var end && end >= 0)
            {
                sb.Append(s[i] == '/' ? " " : s[i..(end + 1)]);
                i = end;
                continue;
            }
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// <summary>The product calls in a test body, each with its arguments, so that tests calling the same code alike compare equal.</summary>
    static HashSet<string> Calls(string body)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in CallRx.Matches(body))
        {
            var paren = m.Index + m.Length - 1;
            var close = Matching(body, paren, '(', ')');
            var args = close < 0 ? "" : LocalReceiver.Replace(Regex.Replace(body[(paren + 1)..close], @"\s+", ""), "_");
            if (m.Groups["new"].Success) { set.Add($"new {m.Groups["t"].Value}({args})"); continue; }
            var name = m.Groups["m"].Value;
            var recv = m.Groups["recv"].Success ? m.Groups["recv"].Value : null;
            if (NotProduction.Contains(name) || (recv is not null && NotProduction.Contains(recv))) continue;
            // A call on a type (capitalized receiver) keeps the type; a call on a variable keeps only the method,
            // because variable names differ between tests.
            set.Add(recv is not null && char.IsUpper(recv[0]) ? $"{recv}.{name}({args})" : $"{name}({args})");
        }
        return set;
    }

    /// <summary>The asserts in a test body, each as actual value plus constraint, so that tests checking different values stay apart.</summary>
    static HashSet<string> Asserts(string body)
    {
        // An assert counts as actual value plus constraint (classic form: name and args), without the trailing message.
        // Counting only the constraint's shape (Is.EqualTo) would make tests that check different values look redundant.
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in AssertRx.Matches(body))
        {
            var name = m.Groups["a"].Value;
            if (name is "Multiple" or "Pass" or "Ignore" or "Inconclusive" or "Warn") continue;
            var paren = m.Index + m.Length - 1;
            var close = Matching(body, paren, '(', ')');
            if (close < 0) continue;
            var args = TopLevelArgs(body[(paren + 1)..close]).Select(a => LocalReceiver.Replace(Regex.Replace(a, @"\s+", ""), "_")).ToList();
            while (args.Count > 1 && Regex.IsMatch(args[^1], @"^\$?@?""")) args.RemoveAt(args.Count - 1);
            set.Add(name == "That" && args.Count >= 2 ? $"{args[0]}::{args[1]}" : $"Assert.{name}{m.Groups["g"].Value}({string.Join(",", args)})");
        }
        return set;
    }

    /// <summary>The non-empty arguments of an argument list, split at the commas outside brackets and literals.</summary>
    static List<string> TopLevelArgs(string s)
    {
        var args = new List<string>();
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (SkipLiteral(s, i) is var end && end >= 0) { i = end; continue; }
            if (ch is '(' or '[' or '{') { var c = Matching(s, i, ch, ch == '(' ? ')' : ch == '[' ? ']' : '}'); if (c > i) i = c; continue; }
            if (ch == ',') { args.Add(s[start..i]); start = i + 1; }
        }
        args.Add(s[start..]);
        return args.Where(a => a.Trim().Length > 0).ToList();
    }

    /// <summary>Whether a's calls and asserts are all in b's (b already guards what a guards).</summary>
    public static bool Covered(Test a, Test b) =>
        a.Calls.Count > 0 && a.Asserts.Count > 0 && a.Calls.IsSubsetOf(b.Calls) && a.Asserts.IsSubsetOf(b.Asserts);

    /// <summary>Overlapping pairs for the changed tests: Redundant is the one to delete, Other contains it.</summary>
    public static List<(Test Redundant, Test Other)> Overlaps(IReadOnlyList<Test> changed, IReadOnlyList<Test> compared)
    {
        var pairs = new List<(Test, Test)>();
        var seen = new HashSet<string>();
        string Key(Test t) => t.File + ":" + t.Name;
        foreach (var a in changed)
            foreach (var b in compared)
            {
                if (Key(a) == Key(b)) continue;
                var pair = string.CompareOrdinal(Key(a), Key(b)) < 0 ? Key(a) + "|" + Key(b) : Key(b) + "|" + Key(a);
                if (Covered(a, b) && seen.Add(pair)) pairs.Add((a, b));
                else if (Covered(b, a) && seen.Add(pair)) pairs.Add((b, a));
            }
        return pairs;
    }

    /// <summary>Whether the body justifies keeping both tests with 'keeps A B: reason' (either order).</summary>
    public static bool Keeps(string body, params string[] names) =>
        body.Replace("\r\n", "\n").Split('\n').Any(l =>
            Regex.Match(l, @"\bkeeps\b(?<names>[^:]*):[ \t]*(?<why>\S.*)$", RegexOptions.IgnoreCase) is { Success: true } k
            && names.All(n => Regex.IsMatch(k.Groups["names"].Value, $@"(?<![\w]){Regex.Escape(n)}(?![\w])")));

    /// <summary>Whether a folder of the path is a Test or Tests folder, so that its files count as fixtures and not as product code.</summary>
    static bool IsFixtureDir(string path) =>
        path.Replace('\\', '/').Split('/').SkipLast(1).Any(s => Regex.IsMatch(s, @"^Tests?$|\.Tests?$", RegexOptions.IgnoreCase));

    /// <summary>The test check of pr-check; with judge, Jev can clear overlapping pairs.</summary>
    public static IEnumerable<string> TestFindings(string who, string repo, string from, string head, string body, bool judge)
    {
        if (Slug(repo, Git) is not { } slug || !Repos.Contains(slug)) yield break;
        var (nc, status) = Git(repo, ["diff", "-M", "--name-status", "--no-color", $"{from}...{head}", "--", "*.cs"]);
        if (nc != 0) yield break;
        var rows = status.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).ToList();
        var (fc, fixtureList) = Git(repo, ["grep", "-l", "-E", @"\[\s*(NUnit\.Framework\.)?(Test|TestCase|TestCaseSource|UnityTest|Fact|Theory)\b", head, "--", "*.cs"]);
        var fixtures = fc == 0 ? fixtureList.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[(head.Length + 1)..]).ToHashSet() : [];
        string Show(string rev, string path) { var (c, t) = Git(repo, ["show", $"{rev}:{path}"]); return c == 0 ? t : ""; }
        bool Production(string path) => !fixtures.Contains(path) && !IsFixtureDir(path);
        // Fixtures that use any of the names as a word. With no fixtures git is not called, since an empty path list
        // means the whole repository; paths are chunked to stay under the command-line limit.
        IEnumerable<string> FixturesUsing(IEnumerable<string> names)
        {
            var pattern = string.Join("|", names);
            if (pattern.Length == 0) yield break;
            foreach (var part in fixtures.Chunk(40))
            {
                var (gc, files) = Git(repo, ["grep", "-l", "-w", "-E", pattern, head, "--", .. part]);
                if (gc == 0) foreach (var l in files.Split('\n', StringSplitOptions.RemoveEmptyEntries)) yield return l[(head.Length + 1)..];
            }
        }

        // 1. Changed tests: tests in touched fixtures whose body differs from the base.
        var changed = new List<Test>();
        var touchedFixtures = new List<string>();
        foreach (var r in rows)
        {
            var path = r[^1];
            if (r[0] == "D" || !fixtures.Contains(path)) continue;
            touchedFixtures.Add(path);
            var oldPath = r[0].StartsWith('R') ? r[1] : path;
            var before = TestsIn(oldPath, Show(from, oldPath)).ToDictionary(t => t.Name, t => Regex.Replace(t.Source, @"\s+", ""));
            changed.AddRange(TestsIn(path, Show(head, path)).Where(t => !before.TryGetValue(t.Name, out var b) || b != Regex.Replace(t.Source, @"\s+", "")));
        }
        if (changed.Count > 0)
        {
            // 2. Fixtures to compare: the touched ones, plus fixtures using the product types those use.
            var idents = touchedFixtures.SelectMany(p => Regex.Matches(Show(head, p), @"\b[A-Z]\w{2,}\b").Select(m => m.Value)).ToHashSet();
            var types = new HashSet<string>(StringComparer.Ordinal);
            foreach (var chunk in idents.Chunk(150))
            {
                var (gc, decl) = Git(repo, ["grep", "-h", "-o", "-E", $@"\b(class|struct|record|interface|enum)\s+({string.Join("|", chunk)})\b", head, "--", "*.cs"]);
                if (gc != 0) continue;
                foreach (var l in decl.Split('\n', StringSplitOptions.RemoveEmptyEntries)) types.Add(l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1]);
            }
            // Type names alone mix in the fixtures themselves and fake types, so keep only those declared in product files.
            var production = new HashSet<string>(StringComparer.Ordinal);
            foreach (var chunk in types.Chunk(150))
            {
                var (gc, decl) = Git(repo, ["grep", "-n", "-E", $@"\b(class|struct|record|interface|enum)\s+({string.Join("|", chunk)})\b", head, "--", "*.cs"]);
                if (gc != 0) continue;
                foreach (var l in decl.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = l[(head.Length + 1)..].Split(':', 3);
                    if (parts.Length == 3 && Production(parts[0]) && DeclType.Match(parts[2]) is { Success: true } d) production.Add(d.Groups[1].Value);
                }
            }
            var compareFiles = touchedFixtures.ToHashSet();
            foreach (var chunk in production.Chunk(150)) compareFiles.UnionWith(FixturesUsing(chunk));
            var compared = compareFiles.SelectMany(p => TestsIn(p, Show(head, p))).ToList();
            var pairs = Overlaps(changed, compared).Where(x => !Keeps(body, x.Redundant.Name, x.Other.Name)).ToList();
            if (judge && pairs.Count > 0)
            {
                var (kept, error) = JudgePairs(pairs);
                if (error is not null) yield return $"{who}: {error}";
                else pairs = kept;
            }
            foreach (var (red, other) in pairs)
                yield return $"{who}: test {other.File}:{other.Name} already guards every call and assertion that test {red.File}:{red.Name} guards. "
                           + $"Delete {red.Name} or write one line 'keeps {red.Name} {other.Name}: <why both stay>' in the body";
        }

        // 3. Removed product code: tests still calling types or methods declared on removed lines and gone from the head.
        var removedNames = new HashSet<string>(StringComparer.Ordinal);
        var prodRows = rows.Where(r => r[0] != "A" && Production(r[0].StartsWith('R') ? r[1] : r[^1])).Select(r => r[0].StartsWith('R') ? r[1] : r[^1]).ToList();
        if (prodRows.Count == 0) yield break;
        foreach (var chunk in prodRows.Chunk(40))
        {
            var (dc, diff) = Git(repo, ["diff", "-M", "--no-color", $"{from}...{head}", "--", .. chunk]);
            if (dc != 0) continue;
            foreach (var t in TouchedCode(diff))
                foreach (var l in t.RemovedLines)
                {
                    foreach (Match d in DeclType.Matches(l)) removedNames.Add(d.Groups[1].Value);
                    if (MethodDecl.Match(l) is { Success: true } md) removedNames.Add(md.Groups["n"].Value);
                }
        }
        if (removedNames.Count == 0) yield break;
        var gone = new HashSet<string>(removedNames, StringComparer.Ordinal);
        foreach (var chunk in removedNames.Chunk(150))
        {
            var (gc, hits) = Git(repo, ["grep", "-o", "-w", "-E", string.Join("|", chunk), head, "--", "*.cs"]);
            if (gc != 0) continue;
            foreach (var l in hits.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = l[(head.Length + 1)..].Split(':');
                if (parts.Length >= 2 && Production(parts[0])) gone.Remove(parts[^1]);
            }
        }
        if (gone.Count == 0) yield break;
        foreach (var path in gone.Chunk(150).SelectMany(FixturesUsing).Distinct())
            foreach (var t in TestsIn(path, Show(head, path)))
            {
                var used = gone.Where(g => Regex.IsMatch(t.Source, $@"\b{Regex.Escape(g)}\b")).ToList();
                if (used.Count == 0 || Keeps(body, t.Name)) continue;
                yield return $"{who}: test {path}:{t.Name} still calls {string.Join(", ", used)}, which this PR deleted. If it only guarded the deleted code, delete it too; if it stays, write 'keeps {t.Name}: <reason>' in the body";
            }
    }

    /// <summary>An NUnit or Unity test attribute, the ones the Unity editor runs.</summary>
    internal static readonly Regex NUnitAttr = new(@"\[\s*(?:NUnit\.Framework\.)?(?:Test|TestCase|TestCaseSource|UnityTest)\b");

    // A method declaration line with an access modifier, its name in the group n.
    static readonly Regex MethodDecl = new(@"^\s*(?:(?:public|internal|protected|private)\s+)(?:(?:static|virtual|override|sealed|abstract|async|readonly|unsafe|extern|new|partial)\s+)*[\w<>\[\],.?]+(?:\s*<[^>]*>)?\s+(?<n>[A-Za-z_]\w*)\s*(?:<[^>]*>)?\s*\(");

    /// <summary>For --judge: asks Jev only about the overlapping pairs and drops those it sees as not overlapping (below 0.5).</summary>
    static (List<(Test Redundant, Test Other)> Kept, string? Error) JudgePairs(List<(Test Redundant, Test Other)> pairs)
    {
        var key = Jev.Key();
        if (key is null) return (pairs, "no Jev key, so overlapping test pairs were not asked");
        var state = new StringBuilder("Pairs of unit tests from one Unity project. Each pair shares the same production calls and assertion kinds.\n");
        var questions = new JsonObject();
        for (var i = 0; i < pairs.Count; i++)
        {
            var (a, b) = pairs[i];
            state.Append($"\n--- pair p{i}, test A {a.File}:{a.Name}\n{Cut(a.Source)}\n--- pair p{i}, test B {b.File}:{b.Name}\n{Cut(b.Source)}\n");
            questions[$"p{i}"] = Jev.Noul(
                $"In pair p{i}, does test B already guard every behaviour that test A guards, so that deleting A loses no guarded behaviour? " +
                "Different inputs, boundaries, or states that the code treats differently are different behaviours.",
                "Test B already guards everything test A guards.",
                "Test A guards a behaviour test B does not.");
        }
        if (state.Length > 90_000) return (pairs, $"overlapping test pairs are {state.Length} chars, so Jev was not asked");
        var (answers, error) = Jev.Ask(key, state.ToString(), questions);
        if (error is not null) return (pairs, error);
        return (pairs.Where((_, i) => Jev.P(answers, $"p{i}") is not { } p || p >= 0.5).ToList(), null);
    }

    /// <summary>A test's source cut to 3000 characters, to keep the request to Jev small.</summary>
    static string Cut(string s) => s.Length <= 3000 ? s : s[..3000];
}
