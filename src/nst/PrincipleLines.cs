namespace Nst;

/// <summary>The principle lines nst with no arguments prints and every engine's system prompt carries: the public English ones,
/// or the machine file's Principles, the owner's own words, which so stay out of the public repository.</summary>
public static class PrincipleLines
{
    /// <summary>The machine file key holding the owner's own principle lines, one a list item.</summary>
    public const string Key = "Principles";

    /// <summary>The machine file's Principles when it holds any, else english.</summary>
    /// <remarks>A machine file that is missing or cannot be read gives the English lines, so nst with no arguments always answers.</remarks>
    public static IReadOnlyList<string> Shown(IReadOnlyList<string> english)
    {
        try { return Shown(Settings.Machine(), english); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { return english; }
    }

    /// <summary>A principle line's title, its bold first sentence without the stars, as recall lists the principles; a line with no
    /// bold title gives its first sentence.</summary>
    public static string Title(string principle)
    {
        var text = principle.Trim();
        if (text.StartsWith("**", StringComparison.Ordinal) && text.IndexOf("**", 2, StringComparison.Ordinal) is var end and > 2) return text[2..end].Trim();
        var stop = text.IndexOf(". ", StringComparison.Ordinal);
        return stop > 0 ? text[..(stop + 1)] : text;
    }

    /// <summary>machine's Principles when it holds any non-blank line, else english.</summary>
    public static IReadOnlyList<string> Shown(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, IReadOnlyList<string> english) =>
        machine.TryGetValue(Key, out var own) && own.Any(l => l.Trim().Length > 0) ? own : english;
}
