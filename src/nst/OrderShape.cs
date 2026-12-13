namespace Nst;

/// <summary>The one place an order's task is written: nst writes it from the order action's inputs, so the engine fills named
/// inputs and never writes a line shape that could be refused.</summary>
/// <remarks>The order action owns its inputs and hands them here; the journal and the handoff take the task as written here.</remarks>
public static class OrderShape
{
    /// <summary>The order action's inputs as its description names them, so the engine sees them before it writes an order.</summary>
    public const string Inputs = "purpose, why the work is wanted; fixes, one fix per line, each the place it changes (a path such as src/x.cs:12 or tests/) then what changes there; done, how to know it is done";

    /// <summary>The task nst writes from the inputs: a Purpose line, a "- " line for each non-blank line of fixes, and a When done line,
    /// then, for an order that names a report, a Report line stating the section the report ends with.</summary>
    /// <remarks>A fix line the engine already began with "- " keeps one dash, so a habit of writing the old shape changes nothing.</remarks>
    public static string Task(string purpose, string fixes, string done)
    {
        var lines = fixes.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)
            .Select(l => "- " + (l.StartsWith("- ", StringComparison.Ordinal) ? l[2..].TrimStart() : l));
        string[] report = Names(purpose + "\n" + fixes + "\n" + done) ? [$"Report: {ReportShape.Required} tell refuses the report until it does."] : [];
        return string.Join('\n', [$"Purpose: {purpose.Trim()}", .. lines, $"When done: {done.Trim()}", .. report]);
    }

    /// <summary>Whether an order's text names a report: a path under an output/reports/ folder, or the word 보고서.</summary>
    static bool Names(string text) =>
        text.Replace('\\', '/').Contains("output/reports", StringComparison.OrdinalIgnoreCase) || text.Contains("보고서", StringComparison.Ordinal);
}
