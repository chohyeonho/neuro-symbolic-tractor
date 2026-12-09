using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The one shape an order's task takes: what to make and how to know it is done, and nothing else.</summary>
/// <remarks>A task is a "Purpose:" line, then one or more fix lines, each "- " then the place it changes (a path, as
/// src/nst/Search.cs:129 or tests/) then what changes there, then a "When done:" line; blank lines may stand between them.
/// Any other line is refused by its shape alone, so a line that only tells the consumer what not to do has no field to sit in:
/// what the consumer cannot do is already what nst's actions do not offer it.
/// The order action owns this check at its entrance; the journal and the handoff take the task as it was checked.</remarks>
public static partial class OrderShape
{
    public const string Purpose = "Purpose:";
    public const string Done = "When done:";

    /// <summary>How the task is written, as the order action's description and its refusals say it.</summary>
    public const string Form = "\"Purpose: why\", then lines \"- <place> <what changes there>\" with place a path such as src/x.cs:12 or tests/, then \"When done: how to know it is done\"";

    /// <summary>Why task does not take the order shape, naming the first line that breaks it, or null when it does.</summary>
    public static string? Refusal(string task)
    {
        var lines = task.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count < 3) return $"an order is {Form}; this task has {lines.Count} line(s); nothing was journaled";
        if (!lines[0].StartsWith(Purpose, StringComparison.Ordinal)) return $"an order starts with a \"{Purpose}\" line, not \"{lines[0]}\"; it is {Form}; nothing was journaled";
        if (!lines[^1].StartsWith(Done, StringComparison.Ordinal)) return $"an order ends with a \"{Done}\" line, not \"{lines[^1]}\"; it is {Form}; nothing was journaled";
        foreach (var line in lines.Skip(1).SkipLast(1))
            if (!FixLine().IsMatch(line)) return $"\"{line}\" is not a fix line \"- <place> <what changes there>\" naming a path first; an order is {Form}; nothing was journaled";
        return null;
    }

    /// <summary>"- ", a place that is a path (it holds a / or \, or is a file name with an extension, with :line after it if
    /// given, in backquotes or not), then what changes there.</summary>
    [GeneratedRegex(@"^- `?(?=[^`\s]*(?:[/\\]|\.[A-Za-z]))[^`\s]+`?\s+\S")]
    private static partial Regex FixLine();
}
