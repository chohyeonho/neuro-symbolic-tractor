namespace Nst;

/// <summary>The one place an order's task is written: nst writes it from the order action's inputs, so the engine fills named
/// inputs and never writes a line shape that could be refused.</summary>
/// <remarks>The order action owns its inputs and hands them here; the journal and the handoff take the task as written here.</remarks>
public static class OrderShape
{
    /// <summary>The order action's inputs as its description names them, so the engine sees them before it writes an order.</summary>
    public const string Inputs = "purpose, why the work is wanted; fixes, one fix per line, each the place it changes (a path such as src/x.cs:12 or tests/) then what changes there; done, how to know it is done";

    /// <summary>The task nst writes from the inputs: a Purpose line, a "- " line for each non-blank line of fixes, and a When done line,
    /// then, for an order that names a report or an explanation document, a Report or Explanation line that has its consumer
    /// fill the template nst lays for the order, which WithDocument names by its path.</summary>
    /// <remarks>A fix line the engine already began with "- " keeps one dash, so a habit of writing the old shape changes nothing.</remarks>
    public static string Task(string purpose, string fixes, string done)
    {
        var lines = fixes.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)
            .Select(l => "- " + (l.StartsWith("- ", StringComparison.Ordinal) ? l[2..].TrimStart() : l));
        var text = purpose + "\n" + fixes + "\n" + done;
        // The form is not said in words here: the line names the template nst lays for the order, which carries it.
        string[] report = Names(text) ? [DocumentForm.ReportOrdered] : [];
        string[] explanation = DocumentForm.NamesExplanation(text) ? [DocumentForm.ExplanationOrdered] : [];
        return string.Join('\n', [$"Purpose: {purpose.Trim()}", .. lines, $"When done: {done.Trim()}", .. report, .. explanation]);
    }

    /// <summary>The folder under Home's tmp that holds session's result documents, one per order, so no two orders of any
    /// session share one.</summary>
    public static string Documents(string home, string session) => Path.Combine(home, "tmp", "orders", session);

    /// <summary>The result document nst names for order id of session: unique per session and id, so a consumer never writes
    /// over another order's result, whatever the producer named in the task.</summary>
    public static string Document(string home, string session, long id) =>
        Path.Combine(Documents(home, session), id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "_result.md");

    /// <summary>task with the line that gives the consumer its result document, last, so it stands over any result path the
    /// producer wrote above it.</summary>
    public static string WithDocument(string task, string document) =>
        task + DocumentForm.Told(task, document) + $"\nResult document: {document}. nst named it for this order alone: write your result there, not at any result path written above, and send this path to the producer with tell.\n" + Decide.ForConsumer;

    /// <summary>Whether an order's text names a report: a path under an output/reports/ folder, or the word 보고서.</summary>
    static bool Names(string text) =>
        text.Replace('\\', '/').Contains("output/reports", StringComparison.OrdinalIgnoreCase) || text.Contains("보고서", StringComparison.Ordinal);
}
