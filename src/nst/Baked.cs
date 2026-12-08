using System.Text.Json;

namespace Nst;

/// <summary>A piece of knowledge: its text, the keywords that name it, and the ids of the knowledge it relates to.</summary>
public sealed record Knowledge(string Id, string Text, string[] Keywords, string[] Related);

/// <summary>A problem and the ids of the knowledge that solves it.</summary>
public sealed record Problem(string Text, string[] Relevant);

/// <summary>Knowledge baked for a run: what the Consumer retrieves from, and the problems its retrieval is measured on.</summary>
/// <remarks>People write knowledge in Markdown (knowledge/knowledge.md); bake turns it into the JSON a run reads.</remarks>
public sealed record Baked(Knowledge[] Knowledge, Problem[] Problems)
{
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The problems the Verifier measures a candidate on and the Producer never sees; none when the file names none.</summary>
    public Problem[] HeldOut { get; init; } = [];

    public static Baked Load(string path) =>
        JsonSerializer.Deserialize<Baked>(File.ReadAllText(path), Options) ?? throw new InvalidOperationException($"{path} holds no baked knowledge");

    public string Json() => JsonSerializer.Serialize(this, Options).ReplaceLineEndings("\n") + "\n";

    /// <summary>Reads the authored form: under "# Knowledge", a "## id" heading, "Keywords:" and "Related:" lines and the text;
    /// under "# Problems" and "# Held-out problems", one "- problem -> id, id" line per problem.</summary>
    /// <remarks>Refuses an id written twice, a problem without its ids, a relation or problem naming an id nobody wrote, and a
    /// problem that is both known and held out.</remarks>
    public static Baked Parse(string markdown)
    {
        var knowledge = new List<Knowledge>();
        var problems = new List<Problem>();
        var heldOut = new List<Problem>();
        string section = "", id = "";
        string[] keywords = [], related = [];
        var text = new List<string>();
        void Close()
        {
            if (id.Length > 0) knowledge.Add(new(id, string.Join(' ', text), keywords, related));
            (id, keywords, related) = ("", [], []);
            text.Clear();
        }
        static string[] Items(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var raw in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("# ", StringComparison.Ordinal)) { Close(); section = line[2..].Trim(); }
            else if (section == "Knowledge" && line.StartsWith("## ", StringComparison.Ordinal)) { Close(); id = line[3..].Trim(); }
            else if (section == "Knowledge" && id.Length > 0 && line.StartsWith("Keywords:", StringComparison.Ordinal)) keywords = Items(line["Keywords:".Length..]);
            else if (section == "Knowledge" && id.Length > 0 && line.StartsWith("Related:", StringComparison.Ordinal)) related = Items(line["Related:".Length..]);
            else if (section == "Knowledge" && id.Length > 0 && line.Length > 0) text.Add(line);
            else if (section is "Problems" or "Held-out problems" && line.StartsWith("- ", StringComparison.Ordinal))
            {
                var arrow = line.LastIndexOf(" -> ", StringComparison.Ordinal);
                if (arrow < 0) throw new FormatException($"a problem needs ' -> ' and the ids that solve it: {line}");
                (section == "Problems" ? problems : heldOut).Add(new(line[2..arrow].Trim(), Items(line[(arrow + 4)..])));
            }
        }
        Close();
        if (knowledge.GroupBy(k => k.Id).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new FormatException($"knowledge {twice.Key} is written twice");
        var ids = knowledge.Select(k => k.Id).ToHashSet();
        var unknown = knowledge.SelectMany(k => k.Related).Concat(problems.Concat(heldOut).SelectMany(p => p.Relevant)).Where(r => !ids.Contains(r)).Distinct().ToList();
        if (unknown.Count > 0) throw new FormatException($"unknown knowledge ids: {string.Join(", ", unknown)}");
        var baked = new Baked([.. knowledge], [.. problems]) { HeldOut = [.. heldOut] };
        return baked.Overlap() is { } both ? throw new FormatException(Both + both) : baked;
    }

    /// <summary>What a refused overlap says, before the problem's text.</summary>
    public const string Both = "a problem is both known and held out: ";

    /// <summary>The first held-out problem whose trimmed text is also a known problem's, or null when there is none.</summary>
    public string? Overlap()
    {
        var known = (Problems ?? []).Select(p => p.Text.Trim()).ToHashSet(StringComparer.Ordinal);
        return (HeldOut ?? []).Select(p => p.Text.Trim()).FirstOrDefault(known.Contains);
    }

    [NstAction("bake", "bake the knowledge written in Markdown at source into the JSON a run reads, at target")]
    public static int Bake(TextWriter output, string source, string target)
    {
        var baked = Parse(File.ReadAllText(source));
        File.WriteAllText(target, baked.Json());
        output.WriteLine($"{baked.Knowledge.Length} knowledge, {baked.Problems.Length} problems: {target}");
        return 0;
    }
}
