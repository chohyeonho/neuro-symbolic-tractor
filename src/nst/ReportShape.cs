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
    public static string? Refusal(string text)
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
        if (Lettering(shown) is { } lettered) return lettered;
        if (shown.Select(l => (l.Number, Found: HashNumbers.First(l.Text))).FirstOrDefault(l => l.Found is not null) is { Found: { } bare } at)
            return $"line {at.Number} writes {bare} bare, which Obsidian shows as a tag; {HashNumbers.Rule}";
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

    [NstAction("report-check", "check that the report file labels no option with a letter and a period at the start of a table cell or an option line, writes no bare #number outside a link, a code span or the hidden layer, and ends with its ## 문제 section of numbered questions and a folded > [!question]- 답 callout, as tell checks a report under an output/reports/ folder before it counts as done; prints ok, or the one-line reason it is refused and exits 1; skim checks its reports with this", 2)]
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
