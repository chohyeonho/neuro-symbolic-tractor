using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The one place the end of a report is defined and checked: a report under an output/reports/ folder ends with a ## 문제
/// section of numbered comprehension questions and their answers in a folded callout, as the PR explanation documents do.</summary>
/// <remarks>nst states the form where it hands out work and refuses a report without it in tell and report-check, so skim and
/// every other caller check through report-check rather than keeping a copy of the rule.</remarks>
public static partial class ReportShape
{
    /// <summary>The form the section takes, as nst states it to the engine.</summary>
    public const string Required = "A report under an output/reports/ folder ends with a ## 문제 section, the document's last ## section, just before its hidden layer (the %% lines and footnotes): comprehension questions about the report grouped under (가) 왜, (나) ... and numbered 1., 2., ..., then their answers in a folded callout that starts with the line > [!question]- 답 and numbers each answer as its question, then a hidden line %% 답의 근거: ... %% naming where each answer comes from. It is a question and answer section for the reader, not a list of decisions for the owner. In a report, label each option with its own four-character key from nst option-key next to its name, never with letters that repeat across questions; and " + HashNumbers.Rule + ".";

    /// <summary>The heading of the section a report ends with.</summary>
    const string Section = "## 문제";

    /// <summary>The line the folded answers callout starts with.</summary>
    const string Answers = "> [!question]- 답";

    [GeneratedRegex(@"^\d+\.\s+\S")]
    private static partial Regex Question();

    /// <summary>An option labeled with a capital letter and a period, as A. or B., at the start of what follows: a table cell, or a
    /// line after an optional list mark.</summary>
    [GeneratedRegex(@"^(?:[-*+]\s+)?(?:\*\*)?(?<label>[A-Z])\.\s")]
    private static partial Regex Lettered();

    /// <summary>The rule a letter label breaks, as nst says it when it refuses one.</summary>
    const string Keys = "label each option with its own four-character key from nst option-key next to its name, never with letters that repeat across questions";

    /// <summary>Why a line of text labels an option with a letter, A. at the start of a table cell or of an option line, naming the
    /// line and the label; null when none does.</summary>
    public static string? Lettering(IEnumerable<(int Number, string Text)> lines)
    {
        foreach (var (number, line) in lines)
        {
            var trimmed = line.Trim();
            var starts = trimmed.StartsWith('|') ? trimmed.Trim('|').Split('|').Select(c => c.Trim()) : [trimmed];
            if (starts.Select(s => Lettered().Match(s)).FirstOrDefault(m => m.Success) is { } hit)
                return $"line {number} labels an option {hit.Groups["label"].Value}. ({ChatWindow.Line(trimmed.Length > 80 ? trimmed[..80] + "…" : trimmed)}); {Keys}";
        }
        return null;
    }

    /// <summary>The fewest and the most lines a report's top holds, its title and blank lines not counted: the template's gist line
    /// and a line per branch, down to two branches and up to a dozen lines.</summary>
    const int TopLeast = 3;
    const int TopMost = 12;

    /// <summary>What a report's top holds, as nst says it when it refuses one.</summary>
    const string Top = "put there what he must know or choose, about three lines, each branch by its key, its name and one line of meaning, as the report template has it (nst document-form lays one)";

    /// <summary>Where a work name goes, as nst says it when it refuses one in the body.</summary>
    const string WorkNames = "a commit id or an order number goes in the hidden layer, a %% ... %% line, or in a code span, and the body says what he sees instead";

    /// <summary>A link, a wiki link, a code span or an address: places a commit id or an order number may stand.</summary>
    [GeneratedRegex(@"!?\[[^\]]*\]\([^)]*\)|\[\[[^\]]*\]\]|`[^`]*`|<https?://[^>]*>|https?://\S+")]
    private static partial Regex Aside();

    /// <summary>A bare commit id, seven to forty lower-case hex digits holding both a digit and a letter, or an order by its number,
    /// order 273 or 주문 273, a count such as 주문 12건 left alone.</summary>
    [GeneratedRegex(@"(?<![0-9A-Za-z_#/.\-])(?=[0-9a-f]*[a-f])(?=[0-9a-f]*[0-9])[0-9a-f]{7,40}(?![0-9A-Za-z_])|(?<![A-Za-z])[Oo]rder\s+\d+(?![0-9A-Za-z])|주문\s?\d{2,}(?![\d.,]*\s?(?:개|건|번|가지|차례|회|종|명|곳|분|시간|일|주|달|년|쪽|줄|장|%))")]
    private static partial Regex Work();

    /// <summary>The first commit id or order number text shows outside a link, a code span and an address; null when none.</summary>
    static string? WorkName(string text) => Work().Match(Aside().Replace(text, " ")) is { Success: true } m ? m.Value : null;

    /// <summary>Whether path is a report: a file inside a folder reports directly under a folder output, at any depth.</summary>
    public static bool IsReport(string path)
    {
        var parts = Path.GetFullPath(path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 2 < parts.Length; i++)
            if (parts[i].Equals("output", StringComparison.OrdinalIgnoreCase) && parts[i + 1].Equals("reports", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Why text, a report, is not done, in one English line: an option labeled with a letter, or no final section; null when neither.</summary>
    /// <remarks>Lines inside a %% hidden block do not count, so a heading in the hidden layer is never the last section.</remarks>
    public static string? Refusal(string text) => Refusal(text, earlier: true, added: true);

    /// <summary>Refusal by the checks a report had before the report form alone: a letter label, a bare #number, no final section.
    /// tell runs these before the stranger's read, which fixes what the form's own checks would refuse.</summary>
    public static string? Earlier(string text) => Refusal(text, earlier: true, added: false);

    /// <summary>Every refusal of the report form's own checks text holds, the ones the stranger's read is told to fix: a 틀 hint
    /// left in, a commit id or order number in the body, a top of too few or too many lines; none when it holds none.</summary>
    public static IReadOnlyList<string> Added(string text) => [.. AddedIn(text, Shown(text))];

    /// <summary>The lines of text outside its %% hidden blocks, each with its number.</summary>
    static List<(int Number, string Text)> Shown(string text)
    {
        var shown = new List<(int Number, string Text)>();
        var hidden = false;
        var number = 0;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            number++;
            var marks = Regex.Matches(line, "%%").Count;
            if (!hidden && marks == 0) shown.Add((number, line));
            if (marks % 2 == 1) hidden = !hidden;
        }
        return shown;
    }

    /// <summary>Refusal, by the earlier checks, the report form's added ones, or both, in the order the full check has them.</summary>
    static string? Refusal(string text, bool earlier, bool added)
    {
        var shown = Shown(text);
        if (earlier && Lettering(shown) is { } lettered) return lettered;
        if (earlier && shown.Select(l => (l.Number, Found: HashNumbers.First(l.Text))).FirstOrDefault(l => l.Found is not null) is { Found: { } bare } at)
            return $"line {at.Number} writes {bare} bare, which Obsidian shows as a tag; {HashNumbers.Rule}";
        if (added && AddedIn(text, shown).FirstOrDefault() is { } held) return held;
        return earlier ? Ending(shown) : null;
    }

    /// <summary>Each refusal of the report form's added checks that text holds, in the order the full check gives them.</summary>
    static IEnumerable<string> AddedIn(string text, List<(int Number, string Text)> shown)
    {
        if (text.Contains(DocumentForm.Hint, StringComparison.Ordinal) || text.Contains(DocumentForm.HiddenHint, StringComparison.Ordinal))
            yield return "a 틀 hint of the report template is left in it: fill each place and take its hint out, the hidden %% 틀: line too";
        if (shown.Select(l => (l.Number, Found: WorkName(l.Text))).FirstOrDefault(l => l.Found is not null) is { Found: { } name } named)
            yield return $"line {named.Number} writes {name} in the body, a name of the work he does not know; {WorkNames}";
        var lines = shown.Select(l => l.Text).ToList();
        var first = lines.FindIndex(l => l.StartsWith("## ", StringComparison.Ordinal));
        var top = lines.Take(first < 0 ? lines.Count : first).Count(l => l.Trim().Length > 0 && !l.StartsWith("# ", StringComparison.Ordinal));
        if (top is < TopLeast or > TopMost)
            yield return $"the report's top, under its title and before its first ## section, holds {top} lines: {Top}";
    }

    /// <summary>Why the shown lines do not end with the ## 문제 section, its questions and its answers callout; null when they do.</summary>
    static string? Ending(List<(int Number, string Text)> shown)
    {
        var lines = shown.Select(l => l.Text).ToList();
        var last = lines.FindLastIndex(l => l.StartsWith("## ", StringComparison.Ordinal));
        if (last < 0 || lines[last] != Section)
            return $"the report does not end with a {Section} section: its last ## section is {(last < 0 ? "none" : lines[last])}; {Required}";
        var section = lines.Skip(last + 1).ToList();
        var callout = section.FindIndex(l => l.Trim() == Answers);
        if (!section.Take(callout < 0 ? section.Count : callout).Any(l => Question().IsMatch(l.Trim())))
            return $"its {Section} section holds no numbered question (1. ...) before the answers; {Required}";
        if (callout < 0) return $"its {Section} section has no folded answers callout starting with the line {Answers}; {Required}";
        return null;
    }

    [NstAction("report-check", "check that the report file labels no option with a letter and a period at the start of a table cell or an option line, writes no bare #number outside a link, a code span or the hidden layer, leaves no 틀 hint of the report template, writes no bare commit id and no order by its number (order 273, 주문 273) outside the hidden layer and code spans, holds under its title and before its first ## section three to twelve lines of what he must know or choose, and ends with its ## 문제 section of numbered questions and a folded > [!question]- 답 callout, as tell checks a report under an output/reports/ folder before it counts as done; prints ok, or the one-line reason it is refused and exits 1; skim checks its reports with this", 2)]
    public static int Check(TextWriter output, string file)
    {
        string path;
        try { path = Path.GetFullPath(file.Trim()); }
        catch (ArgumentException) { output.WriteLine($"nst: no file {ChatWindow.Line(file)}"); return 1; }
        if (!File.Exists(path)) { output.WriteLine($"nst: no file {ChatWindow.Line(path)}"); return 1; }
        if (Refusal(File.ReadAllText(path)) is { } why) { output.WriteLine($"nst: {ChatWindow.Line(path)}: {why}"); return 1; }
        output.WriteLine($"ok: {path} ends with its {Section} section");
        return 0;
    }
}
