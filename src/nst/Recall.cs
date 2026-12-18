namespace Nst;

/// <summary>Recalls for his line the theory on its point, his earlier lines and the lines under the work roots; an episode comes
/// back only under the rule line it broke, as a case backing that line's why, never because his words resemble it.</summary>
public sealed partial class Recall
{
    [NstAction("recall", "print for his line, first the theory and October rule lines on its point, each with the dated episodes kept as its cases, those whose broke names that line, leaving out one a later episode corrects, then his own earlier lines on it with their dates, then the lines of the text files under the work roots it and my last act recall", 2)]
    public static int Print(TextWriter output, string line, string act = "")
    {
        PrintPoints(output, line);
        output.WriteLine("Lines under the work roots:");
        using var embedder = new Embedder();
        var index = CorpusIndex.Shared();
        index.RefreshBehind(TimeSpan.FromMilliseconds(Settings.Positive("CorpusFreshMs")));
        PrintLines(output, index, $"{line} {act}".Trim(), embedder, Settings.Positive("CorpusQuotes"));
        return 0;
    }

    /// <summary>What nst hands the engine with his line: the lines of nst's own rule notes his words name, then the sections of the
    /// theory and proven practice notes in Home's wiki, its folders the TheoryFolders setting names, whose lines nst search ranks
    /// highest for his line, each with its path, line and heading and under it the episodes kept as its cases; empty when none names
    /// a word of it.</summary>
    /// <remarks>The search ranking picks them by his words, so no model judges which to hand. One that cannot run says why in what it
    /// hands, so the turn still goes on.</remarks>
    public static string Grounds(string line)
    {
        try
        {
            var wiki = HomeWiki();
            var folders = Settings.Value("TheoryFolders").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var index = CorpusIndex.Shared();
            index.RefreshBehind(TimeSpan.FromMilliseconds(Settings.Positive("CorpusFreshMs")));
            var found = Lines(index, line, null, Settings.Positive("TheoryLimit"), path => Theory(path, wiki, folders));
            // nst's own rule notes, such as his three kinds of fixes, come before the wiki's, as recall prints them first.
            var own = Points(line, OwnRuleLines(), Settings.Positive("TheoryLimit"), least: 1);
            if (found.Count == 0 && own.Count == 0) return "";
            using var text = new StringWriter();
            text.WriteLine("nst found these sections of the theory and proven practice in the wiki for the line below, each with the slips of mine kept as its cases:");
            var cases = Cases(text);
            foreach (var r in own)
            {
                text.WriteLine($"- {r.Where}\n  {r.Text}");
                WriteCases(text, r.Text, cases);
            }
            foreach (var l in found)
            {
                text.WriteLine($"- {l.Path}:{l.Line}{(Heading(l.Path, l.Line) is { } heading ? $", under {heading}" : "")}");
                text.WriteLine($"  {l.Text}");
                WriteCases(text, l.Text, cases);
            }
            return text.ToString();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return $"nst could not find the wiki's theory sections for the line below: {e.Message}\n";
        }
    }

    /// <summary>Home's wiki folder, which the HomeWiki setting names under Home.</summary>
    static string HomeWiki() => Path.GetFullPath(Path.Combine(AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory), Settings.Value("HomeWiki")));

    /// <summary>The full path of the list in Home's wiki where the owner decides by ticking an option, as the DecisionList setting names it.</summary>
    public static string DecisionList() => Path.GetFullPath(Path.Combine(HomeWiki(), Settings.Value("DecisionList")));

    /// <summary>Whether path is a note in wiki inside a folder one of folders names, at any depth, as engineering/wiki/decisions.</summary>
    static bool Theory(string path, string wiki, string[] folders)
    {
        var relative = Path.GetRelativePath(wiki, path);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)) return false;
        var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        return parts[..^1].Any(p => folders.Contains(p, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The last Markdown heading at or above line number at in the file at path, the section that line is in; null when none.</summary>
    static string? Heading(string path, int at)
    {
        string? heading = null;
        try
        {
            foreach (var text in File.ReadLines(path).Take(at))
                if (text.StartsWith('#') && text.TrimStart('#').StartsWith(' ')) heading = text.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        return heading;
    }
}
