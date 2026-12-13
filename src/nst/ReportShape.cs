using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The one place the end of a report is defined and checked: a report under an output/reports/ folder ends with a ## 문제
/// section of numbered comprehension questions and their answers in a folded callout, as the PR explanation documents do.</summary>
/// <remarks>nst states the form where it hands out work and refuses a report without it in tell and report-check, so skim and
/// every other caller check through report-check rather than keeping a copy of the rule.</remarks>
public static partial class ReportShape
{
    /// <summary>The form the section takes, as nst states it to the engine.</summary>
    public const string Required = "A report under an output/reports/ folder ends with a ## 문제 section, the document's last ## section, just before its hidden layer (the %% lines and footnotes): comprehension questions about the report grouped under (가) 왜, (나) ... and numbered 1., 2., ..., then their answers in a folded callout that starts with the line > [!question]- 답 and numbers each answer as its question, then a hidden line %% 답의 근거: ... %% naming where each answer comes from. It is a question and answer section for the reader, not a list of decisions for the owner.";

    /// <summary>The heading of the section a report ends with.</summary>
    const string Section = "## 문제";

    /// <summary>The line the folded answers callout starts with.</summary>
    const string Answers = "> [!question]- 답";

    [GeneratedRegex(@"^\d+\.\s+\S")]
    private static partial Regex Question();

    /// <summary>Whether path is a report: a file inside a folder reports directly under a folder output, at any depth.</summary>
    public static bool IsReport(string path)
    {
        var parts = Path.GetFullPath(path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 2 < parts.Length; i++)
            if (parts[i].Equals("output", StringComparison.OrdinalIgnoreCase) && parts[i + 1].Equals("reports", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Why text, a report, is not done, in one English line; null when it ends with the section.</summary>
    /// <remarks>Lines inside a %% hidden block do not count, so a heading in the hidden layer is never the last section.</remarks>
    public static string? Refusal(string text)
    {
        var lines = new List<string>();
        var hidden = false;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            var marks = Regex.Matches(line, "%%").Count;
            if (!hidden && marks == 0) lines.Add(line);
            if (marks % 2 == 1) hidden = !hidden;
        }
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

    [NstAction("report-check", "check that the report file ends with its ## 문제 section of numbered questions and a folded > [!question]- 답 callout, as tell checks a report under an output/reports/ folder before it counts as done; prints ok, or the one-line reason it is refused and exits 1; skim checks its reports with this", 2)]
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
