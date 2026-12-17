using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The test count of pr-check for a Dojuck PR, read from the .cs files.</summary>
public static class DojuckTests
{
    /// <summary>One test the PR adds, or the cases it adds to a test that already existed.</summary>
    public sealed record AddedTest(string Folder, string File, string Name, int Cases, bool Existing);

    /// <summary>One counted test method: its cases, and whether the count is a floor.</summary>
    public sealed record Counted(string Folder, string File, string Class, string Name, int Count, bool AtLeast, string Why);

    /// <summary>The total of one folder; AtLeast when a count cannot be known without running.</summary>
    public sealed record Total(int Count, bool AtLeast)
    {
        /// <summary>The total as printed: 189, or at least 189.</summary>
        public override string ToString() => AtLeast ? $"at least {Count}" : Count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>What the PR does to the tests: the tests it adds, the folder totals at the merge base and at the head, and the head's counted tests.</summary>
    public sealed record Result(IReadOnlyList<AddedTest> Added, IReadOnlyDictionary<string, Total> Before, IReadOnlyDictionary<string, Total> After, IReadOnlyList<Counted> Head)
    {
        /// <summary>The lines pr-check prints for the PR's tests, each starting with who.</summary>
        public IEnumerable<string> Notes(string who)
        {
            foreach (var a in Added)
                yield return $"{who}: adds {(a.Existing ? $"{a.Cases} cases to " : "")}{a.Folder} test {a.File}:{a.Name}{(!a.Existing && a.Cases > 1 ? $" ({a.Cases} cases)" : "")}";
            yield return $"{who}: " + string.Join("; ", Folders.Select(f => $"{f} tests: {Before[f]} -> {After[f]}")) + " (before = merge base, after = head)";
            var floor = Head.Where(c => c.AtLeast).Select(c => $"{c.Folder} {c.Class}.{c.Name} ({c.Why})").ToList();
            if (floor.Count > 0)
                yield return $"{who}: not known without running, each counted at least once: {string.Join("; ", floor)}";
        }
    }

    static readonly string[] Folders = ["EditMode", "PlayMode"];
    static readonly Regex TestCaseRx = new(@"(?<![\w])(?:NUnit\.Framework\.)?TestCase(?:Attribute)?\s*\(");
    static readonly Regex SourceRx = new(@"(?<![\w])(?:NUnit\.Framework\.)?TestCaseSource(?:Attribute)?\s*\(");
    static readonly Regex FixtureRx = new(@"(?<![\w])(?:NUnit\.Framework\.)?TestFixture(?:Attribute)?\s*\(\s*(?!\))");
    static readonly Regex FixtureSourceRx = new(@"(?<![\w])TestFixtureSource\b");
    static readonly Regex ParamAttrRx = new(@"\[\s*(?<n>Values|Range|Random|ValueSource)(?:Attribute)?(?![\w])");
    static readonly Regex ClassRx = new(@"\bclass\s+(?<name>\w+)\s*(?:<[^<>{;]*(?:<[^<>]*>[^<>{;]*)*>)?\s*(?::\s*(?<base>[^{;]+?))?\s*\{", RegexOptions.Singleline);
    static readonly Regex StringLiteral = new("\"(?:[^\"\\\\]|\\\\.)*\"");
    static readonly HashSet<string> NotAType = new(StringComparer.Ordinal) { "return", "new", "yield", "await", "in", "is", "as", "case", "throw" };

    /// <summary>Whether the repo's origin is the private game repo, whose PRs get the test count.</summary>
    public static bool Is(string repo) => Living.Slug(repo, (dir, args) => PrCheck.Tool("git", dir, args)) is { } slug && TestRecord.Local(slug);

    /// <summary>The folder a test file counts in: EditMode or PlayMode when a folder of its path has that name, else other.</summary>
    public static string FolderOf(string path) =>
        path.Replace('\\', '/').Split('/').SkipLast(1).FirstOrDefault(s => Folders.Contains(s)) ?? "other";

    /// <summary>The folder of a file named by its path, else by the assembly definition nearest above it.</summary>
    public static string FolderOf(string path, IReadOnlyList<(string Dir, string Folder)> assemblies)
    {
        var byPath = FolderOf(path);
        if (byPath != "other") return byPath;
        var p = path.Replace('\\', '/');
        return assemblies.Where(a => a.Dir.Length == 0 || p.StartsWith(a.Dir + "/", StringComparison.Ordinal))
            .OrderByDescending(a => a.Dir.Length).Select(a => a.Folder).FirstOrDefault() ?? "other";
    }

    /// <summary>The test result of a Dojuck PR, or null for any other repo or when git cannot read the range.</summary>
    public static Result? Read(string repo, string baseRef, string head)
    {
        if (!Is(repo)) return null;
        var (mc, mergeBase) = PrCheck.Tool("git", repo, ["merge-base", baseRef, head]);
        if (mc != 0) return null;
        var before = At(repo, mergeBase.Trim());
        var after = At(repo, head);
        var was = ByName(before);
        var added = ByName(after).Where(n => n.Value.Count > was.GetValueOrDefault(n.Key).Count)
            .Select(n => new AddedTest(n.Key.Folder, n.Value.File, n.Key.Name, n.Value.Count - was.GetValueOrDefault(n.Key).Count, was.ContainsKey(n.Key)))
            .OrderBy(a => a.Folder).ThenBy(a => a.File, StringComparer.Ordinal).ThenBy(a => a.Name, StringComparer.Ordinal).ToList();
        return new(added, Totals(before), Totals(after), after);
    }

    /// <summary>The test cases of one revision of a repo, as far as the source tells what the editor runs.</summary>
    /// <remarks>Starts from the files holding a test attribute, then follows classes deriving from the ones found, up to four rounds.</remarks>
    public static List<Counted> At(string repo, string rev)
    {
        var (c, list) = PrCheck.Tool("git", repo, ["grep", "-l", "-E", @"\[\s*(NUnit\.Framework\.)?(Test|TestCase|TestCaseSource|UnityTest)\b", rev, "--", "*.cs"]);
        if (c != 0) return [];
        var queue = list.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[(rev.Length + 1)..]).ToList();
        var scanned = new Dictionary<string, FileScan>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var round = 0; round < 4 && queue.Count > 0; round++)
        {
            foreach (var p in queue)
            {
                var text = PrCheck.Tool("git", repo, ["show", $"{rev}:{p}"]) is (0, var s) ? Living.BlankComments(s.Replace("\r\n", "\n")) : "";
                scanned[p] = Scan(p, text);
                names.UnionWith(scanned[p].Methods.Select(m => m.ClassName));
                if (round > 0) names.UnionWith(scanned[p].Classes.Select(k => k.Name));
            }
            var (gc, deriving) = PrCheck.Tool("git", repo, ["grep", "-l", "-E", @"class\s+\w+[^{;]*:[^{;]*\b(" + string.Join("|", names.Select(Regex.Escape)) + @")\b", rev, "--", "*.cs"]);
            queue = gc == 0 ? deriving.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[(rev.Length + 1)..]).Where(p => !scanned.ContainsKey(p)).ToList() : [];
        }
        var assemblies = new Lazy<IReadOnlyList<(string Dir, string Folder)>>(() => Assemblies(repo, rev));
        return Expand(scanned.Values.ToList(), p => FolderOf(p) is var f && f != "other" ? f : FolderOf(p, assemblies.Value));
    }

    /// <summary>Every assembly definition of the revision: its folder, and the test folder its tests count in.</summary>
    static IReadOnlyList<(string Dir, string Folder)> Assemblies(string repo, string rev)
    {
        var result = new List<(string, string)>();
        if (PrCheck.Tool("git", repo, ["ls-tree", "-r", "--name-only", rev]) is (0, var names))
            foreach (var p in names.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(n => n.EndsWith(".asmdef", StringComparison.Ordinal)))
                if (PrCheck.Tool("git", repo, ["show", $"{rev}:{p}"]) is (0, var json))
                    result.Add((p.Contains('/') ? p[..p.LastIndexOf('/')] : "", AssemblyFolder(json)));
        return result;
    }

    /// <summary>EditMode for an Editor-only assembly, PlayMode for any other assembly that holds tests, other when its JSON does not parse.</summary>
    static string AssemblyFolder(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            var only = doc.RootElement.TryGetProperty("includePlatforms", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(e => e.GetString()).ToList() : [];
            return only.Count == 1 && only[0] == "Editor" ? "EditMode" : "PlayMode";
        }
        catch (JsonException) { return "other"; }
    }

    /// <summary>The total of each test folder, a floor when any of its counts is one.</summary>
    static Dictionary<string, Total> Totals(List<Counted> tests) =>
        Folders.ToDictionary(f => f, f => new Total(tests.Where(t => t.Folder == f).Sum(t => t.Count), tests.Any(t => t.Folder == f && t.AtLeast)));

    /// <summary>The cases of each test by folder and name, with the first file that holds it, to compare two revisions.</summary>
    static Dictionary<(string Folder, string Name), (int Count, string File)> ByName(List<Counted> tests) =>
        tests.GroupBy(t => (t.Folder, t.Name)).ToDictionary(g => g.Key, g => (g.Sum(t => t.Count), g.OrderBy(t => t.File, StringComparer.Ordinal).First().File));

    /// <summary>A class declared in a file: its modifiers, first base type, fixture attributes and the span of its body.</summary>
    sealed record ClassDecl(string File, string Name, bool Abstract, bool Partial, string? Base, int Fixtures, bool FixtureSource, int Open, int Close)
    {
        /// <summary>The key that joins the parts of a partial class across files, and keeps other classes of the same name apart.</summary>
        public string Key => Partial ? "p:" + Name : "f:" + File + ":" + Name;
    }

    /// <summary>A test method declared in a class, with the cases one run of its fixture gives.</summary>
    sealed record MethodDecl(string File, string ClassKey, string ClassName, string Name, int Count, bool AtLeast, string Why);

    /// <summary>The classes and test methods of one file.</summary>
    sealed record FileScan(List<ClassDecl> Classes, List<MethodDecl> Methods);

    /// <summary>The classes and NUnit test methods of a file whose comments are blanked; shapes are matched with string contents blanked too, so a class or test written inside a string literal is none.</summary>
    static FileScan Scan(string file, string text)
    {
        var classes = new List<ClassDecl>();
        var shape = Living.BlankLiterals(text);
        foreach (Match m in ClassRx.Matches(shape))
        {
            var open = m.Index + m.Length - 1;
            var close = Living.Matching(text, open, '{', '}');
            var prefixStart = m.Index == 0 ? 0 : text.LastIndexOfAny([';', '{', '}'], m.Index - 1) + 1;
            var prefix = text[prefixStart..m.Index];
            var baseList = m.Groups["base"].Success ? Regex.Replace(m.Groups["base"].Value, @"\bwhere\b.*", "", RegexOptions.Singleline) : "";
            var first = Regex.Replace(TopLevel(baseList)[0], @"<.*>", "", RegexOptions.Singleline).Trim();
            first = first[(first.LastIndexOf('.') + 1)..];
            classes.Add(new(file, m.Groups["name"].Value, Regex.IsMatch(prefix, @"\babstract\b"), Regex.IsMatch(prefix, @"\bpartial\b"),
                first.Length == 0 ? null : first, FixtureRx.Matches(prefix).Count, FixtureSourceRx.IsMatch(prefix), open, close < 0 ? text.Length : close));
        }
        var methods = new List<MethodDecl>();
        foreach (Match h in Living.TestHead.Matches(shape))
        {
            var attrs = text[h.Index..h.Groups["name"].Index];
            if (!Living.NUnitAttr.IsMatch(attrs)) continue;
            if (classes.Where(k => k.Open < h.Index && h.Index < k.Close).OrderByDescending(k => k.Open).FirstOrDefault() is not { } owner) continue;
            var parenOpen = h.Index + h.Length - 1;
            var parenClose = Living.Matching(text, parenOpen, '(', ')');
            var (count, atLeast, why) = CasesOf(attrs, parenClose < 0 ? "" : text[(parenOpen + 1)..parenClose], text, owner);
            methods.Add(new(file, owner.Key, owner.Name, h.Groups["name"].Value, count, atLeast, why));
        }
        return new(classes, methods);
    }

    /// <summary>Splits at the commas outside brackets, braces, parentheses and literals.</summary>
    static List<string> TopLevel(string s)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (Living.SkipLiteral(s, i) is var end and >= 0) { i = end; continue; }
            if (s[i] is '(' or '{' or '[') depth++;
            else if (s[i] is ')' or '}' or ']') depth--;
            else if (s[i] == ',' && depth == 0) { parts.Add(s[start..i]); start = i + 1; }
        }
        parts.Add(s[start..]);
        return parts;
    }

    /// <summary>The end of the statement that starts at from: the first semicolon outside brackets and literals, else -1.</summary>
    static int StatementEnd(string s, int from)
    {
        var depth = 0;
        for (var i = from; i < s.Length; i++)
        {
            if (Living.SkipLiteral(s, i) is var end and >= 0) { i = end; continue; }
            if (s[i] is '(' or '{' or '[') depth++;
            else if (s[i] is ')' or '}' or ']') depth--;
            else if (s[i] == ';' && depth <= 0) return i;
        }
        return -1;
    }

    /// <summary>The cases of one test method from its attributes and parameters: TestCase and TestCaseSource rows, else the product of its parameters' values, with why when the count is a floor.</summary>
    static (int Count, bool AtLeast, string Why) CasesOf(string attrs, string parameters, string text, ClassDecl owner)
    {
        var plain = StringLiteral.Replace(attrs, "\"\"");
        var cases = TestCaseRx.Matches(plain).Count;
        var atLeast = false;
        var why = "";
        foreach (Match s in SourceRx.Matches(attrs))
        {
            var open = s.Index + s.Length - 1;
            var close = Living.Matching(attrs, open, '(', ')');
            var args = close < 0 ? "" : attrs[(open + 1)..close];
            var (n, known) = SourceCount(args, text, owner);
            cases += n;
            if (!known) { atLeast = true; why = $"[TestCaseSource({SourceMember(args)})] is built at runtime"; }
        }
        if (cases > 0) return (cases, atLeast, why);
        var product = 1;
        var sequential = Regex.IsMatch(plain, @"(?<![\w])Sequential\b");
        var pairwise = Regex.IsMatch(plain, @"(?<![\w])Pairwise\b");
        foreach (var p in TopLevel(parameters))
        {
            var (n, known, reason) = ParameterCases(p);
            if (!known) { atLeast = true; why = reason; }
            product = sequential || pairwise ? Math.Max(product, n) : product * n;
        }
        if (pairwise && product > 1) { atLeast = true; why = "[Pairwise] picks its pairs at run time"; }
        return (Math.Max(1, product), atLeast, why);
    }

    /// <summary>The values one parameter gives through Values, Range, Random or ValueSource; when they cannot be read from the source, one, not known, and why.</summary>
    static (int Count, bool Known, string Why) ParameterCases(string param)
    {
        if (ParamAttrRx.Match(param) is not { Success: true } m) return (1, true, "");
        var kind = m.Groups["n"].Value;
        var after = m.Index + m.Length;
        var args = "";
        var hasArgs = false;
        if (Regex.Match(param[after..], @"^\s*\(") is { Success: true } lead)
        {
            var paren = after + lead.Length - 1;
            var close = Living.Matching(param, paren, '(', ')');
            if (close > 0) { args = param[(paren + 1)..close]; hasArgs = true; }
        }
        var parts = TopLevel(args).Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        static bool Number(string x, out double v) => double.TryParse(x.TrimEnd('f', 'F', 'd', 'D', 'm', 'M', 'L', 'l'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        switch (kind)
        {
            case "Values":
                if (!hasArgs || parts.Count == 0)
                    return Regex.IsMatch(param, @"\bbool\??\s+\w+\s*$") ? (2, true, "") : (1, false, "[Values] without a list, on a type other than bool");
                if (parts.Count == 1 && parts[0].StartsWith("new", StringComparison.Ordinal) && parts[0].IndexOf('{') is var b and >= 0 && Living.Matching(parts[0], b, '{', '}') is var e and > 0)
                    return (Math.Max(1, TopLevel(parts[0][(b + 1)..e]).Count(x => x.Trim().Length > 0)), true, "");
                return (parts.Count, true, "");
            case "Range" when parts.Count is 2 or 3 && parts.All(x => Number(x, out _)):
                Number(parts[0], out var from);
                Number(parts[1], out var to);
                var step = 1.0;
                if (parts.Count == 3) Number(parts[2], out step);
                return step == 0 ? (1, false, "[Range] with a step of zero") : (Math.Max(1, (int)Math.Floor((to - from) / step + 1e-9) + 1), true, "");
            case "Random" when parts.Count is 1 or 3 && int.TryParse(parts[^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count):
                return (Math.Max(1, count), true, "");
            default:
                return (1, false, $"[{kind}] is read at run time");
        }
    }

    /// <summary>The member a TestCaseSource names, by nameof or by string, else its arguments as written.</summary>
    static string SourceMember(string args)
    {
        var m = Regex.Match(args, @"nameof\s*\(\s*(?:[\w.]*\.)?(?<n>\w+)\s*\)|""(?<n>\w+)""");
        return m.Success ? m.Groups["n"].Value : args.Trim();
    }

    /// <summary>The cases of a TestCaseSource in the same class: plain yield returns, or a literal collection; one and not known for anything else.</summary>
    static (int Count, bool Known) SourceCount(string args, string text, ClassDecl owner)
    {
        var member = SourceMember(args);
        if (Regex.Match(args, @"typeof\s*\(\s*(?:[\w.]*\.)?(?<t>\w+)") is { Success: true } other && other.Groups["t"].Value != owner.Name) return (1, false);
        var body = text[owner.Open..Math.Min(text.Length, owner.Close + 1)];
        var decl = new Regex(@"(?<![\w.])(?<type>[\w.?]+(?:<[^<>;{}()]*(?:<[^<>]*>)*>)?(?:\[,*\])*)\s+" + Regex.Escape(member) + @"\s*(?<kind>\(|=>|=(?!=))");
        if (decl.Matches(body).FirstOrDefault(x => !NotAType.Contains(x.Groups["type"].Value)) is not { } d) return (1, false);
        var at = d.Index + d.Length;
        if (d.Groups["kind"].Value != "(")
            return StatementEnd(body, at) is var semi and >= 0 ? Initializer(body[at..semi]) : (1, false);
        var close = Living.Matching(body, at - 1, '(', ')');
        if (close < 0 || Regex.Match(body[(close + 1)..], @"^\s*(?<k>\{|=>)") is not { Success: true } start) return (1, false);
        var bodyStart = close + 1 + start.Length;
        if (start.Groups["k"].Value == "=>")
            return StatementEnd(body, bodyStart) is var stop and >= 0 ? Initializer(body[bodyStart..stop]) : (1, false);
        var end = Living.Matching(body, bodyStart - 1, '{', '}');
        if (end < 0) return (1, false);
        var block = StringLiteral.Replace(body[bodyStart..end], "\"\"");
        var yields = Regex.Matches(block, @"\byield\s+return\b").Count;
        if (yields > 0) return (yields, !Regex.IsMatch(block, @"\b(for|foreach|while|do|if|switch)\b"));
        var ret = Regex.Match(block, @"^\s*return\s+(?<e>[^;]+);\s*$", RegexOptions.Singleline);
        return ret.Success ? Initializer(ret.Groups["e"].Value) : (1, false);
    }

    /// <summary>The items of a literal collection such as new T[] { a, b }; anything else is built at run time, so one and not known.</summary>
    static (int Count, bool Known) Initializer(string expr)
    {
        var b = expr.IndexOf('{');
        if (b < 0 || !Regex.IsMatch(expr[..b], @"^\s*(?:new\b[\w\s.<>,?\[\]]*(?:\(\s*\))?)?\s*$")) return (1, false);
        var e = Living.Matching(expr, b, '{', '}');
        if (e < 0 || expr[(e + 1)..].Trim().Length > 0) return (1, false);
        var n = TopLevel(expr[(b + 1)..e]).Count(x => x.Trim().Length > 0);
        return n == 0 ? (1, false) : (n, true);
    }

    /// <summary>The counted tests of the scanned files: a concrete fixture runs its own tests and its bases' once per [TestFixture(args)]; an abstract one runs none.</summary>
    static List<Counted> Expand(List<FileScan> scans, Func<string, string> folderOf)
    {
        var groups = scans.SelectMany(s => s.Classes).GroupBy(d => d.Key).ToList();
        var byName = groups.GroupBy(g => g.First().Name).ToDictionary(g => g.Key, g => g.First());
        var methodsOf = scans.SelectMany(s => s.Methods).GroupBy(m => m.ClassKey).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<Counted>();
        foreach (var g in groups)
        {
            if (g.Any(d => d.Abstract)) continue;
            var fixtures = Math.Max(1, g.Max(d => d.Fixtures));
            var fixtureSource = g.Any(d => d.FixtureSource);
            var chain = new List<(string Key, bool Inherited)> { (g.Key, false) };
            var current = g.Select(d => d.Base).FirstOrDefault(b => b is not null);
            for (var depth = 0; current is not null && depth < 10 && byName.TryGetValue(current, out var parent) && chain.All(c => c.Key != parent.Key); depth++)
            {
                chain.Add((parent.Key, true));
                current = parent.Select(d => d.Base).FirstOrDefault(b => b is not null);
            }
            var home = g.First().File;
            foreach (var (key, inherited) in chain)
                foreach (var m in methodsOf.GetValueOrDefault(key) ?? [])
                {
                    var file = inherited ? home : m.File;
                    result.Add(new(folderOf(file), file, g.First().Name, m.Name, m.Count * fixtures, m.AtLeast || fixtureSource,
                        m.AtLeast ? m.Why : fixtureSource ? "[TestFixtureSource] is built at runtime" : ""));
                }
        }
        return result;
    }
}
