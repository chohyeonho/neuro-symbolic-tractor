using System.Text;

namespace Nst;

/// <summary>nst's own rule notes, such as his three kinds of fixes: the Markdown files of knowledge/rules. Recall reads them first,
/// live from nst's checkout among Home and the work roots, so a note written now is recalled at once with no build, and from the
/// copy built into nst where no checkout is at hand.</summary>
public static class RuleNotes
{
    /// <summary>The folder of the notes inside a checkout of nst.</summary>
    const string Inside = "knowledge/rules";

    /// <summary>knowledge/rules of the first checkout of nst, a folder with src/nst/nst.csproj, among Home and the work roots; null
    /// when none holds one.</summary>
    public static string? Live()
    {
        var machine = Settings.Machine();
        IEnumerable<string> roots = [AgentPanes.Home(machine, Environment.CurrentDirectory)];
        try { roots = roots.Concat(WorkRoots.Read()); }
        catch (InvalidOperationException) { }
        foreach (var root in roots)
        {
            var rules = Path.GetFullPath(Path.Combine(root, Inside));
            if (File.Exists(Path.Combine(root, "src", "nst", "nst.csproj")) && Directory.Exists(rules)) return rules;
        }
        return null;
    }

    /// <summary>Each note, by where recall names it and its lines: the live checkout's files, or else the copy built into nst.</summary>
    public static IEnumerable<(string Where, string[] Text)> All()
    {
        if (Live() is { } live)
        {
            foreach (var file in Directory.EnumerateFiles(live, "*.md").Order(StringComparer.Ordinal))
            {
                string text;
                try { text = File.ReadAllText(file, TextFile.Utf8); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException) { continue; }
                yield return (file, text.ReplaceLineEndings("\n").Split('\n'));
            }
            yield break;
        }
        var assembly = typeof(RuleNotes).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("rules/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream, TextFile.Utf8);
            yield return ("nst knowledge/" + name, reader.ReadToEnd().ReplaceLineEndings("\n").Split('\n'));
        }
    }

    [NstAction("rule-note", "write a rule into nst's rule note of that name in knowledge/rules of nst's checkout, making the note when it has none: the rule in one sentence, what to do and what for, as a line at the end of the note or of its ## section when one is given; no date or quoted case goes in, as a rule must fit cases nobody has seen yet; then commit that note alone on the checkout's branch, so the next nst recall, and skim through it, brings the rule back with no build", 4)]
    public static int Write(TextWriter output, string note, string rule, string section = "")
    {
        if (Live() is not { } live) { output.WriteLine($"nst: no checkout of nst with {Inside} among Home and the work roots, so the note has nowhere to go; add nst's checkout to the machine file's WorkRoots"); return 1; }
        var name = note.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? note : note + ".md";
        var file = Path.Combine(live, name);
        var entry = Flat(rule);
        var lines = File.Exists(file) ? File.ReadAllText(file, TextFile.Utf8).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').ToList() : [$"# {Path.GetFileNameWithoutExtension(name)}", ""];
        var head = section.Trim().Length == 0 ? -1 : lines.FindIndex(l => l.Trim() == "## " + section.Trim());
        if (section.Trim().Length == 0) lines.Add(entry);
        else if (head < 0) lines.AddRange(["", "## " + section.Trim(), "", entry]);
        else
        {
            // The rule goes after the last line of its section, before the next heading.
            var end = lines.FindIndex(head + 1, l => l.StartsWith('#'));
            if (end < 0) end = lines.Count;
            while (end > head + 1 && lines[end - 1].Trim().Length == 0) end--;
            lines.Insert(end, entry);
        }
        File.WriteAllText(file, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
        output.WriteLine($"wrote {(section.Trim().Length == 0 ? "at the end" : "under ## " + section.Trim())} of {file}:");
        output.WriteLine(entry);
        var checkout = Path.GetDirectoryName(Path.GetDirectoryName(live))!;
        var message = $"Rule note {Path.GetFileNameWithoutExtension(name)}: {entry}";
        var add = Proc.Run("git", ["-C", checkout, "add", "--", file], checkout, 30000, new UTF8Encoding(false));
        var commit = add.Code == 0 ? Proc.Run("git", ["-C", checkout, "commit", "-m", message, "--", file], checkout, 60000, new UTF8Encoding(false)) : add;
        if (commit.Code != 0) { output.WriteLine($"nst: the rule is written but not committed: {(commit.Err + commit.Out).Trim()}"); return 1; }
        output.WriteLine(commit.Out.Split('\n')[0].Trim());
        return 0;
    }

    /// <summary>text on one line, its line breaks shown as " / ", so an entry stays one line recall reads whole.</summary>
    static string Flat(string text) => string.Join(" / ", text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
}
