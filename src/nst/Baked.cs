using System.Text.Json;

namespace Nst;

/// <summary>Knowledge baked for a run: what the Consumer retrieves from, the problems the Producer improves on, and the
/// held-out problems the Verifier measures a change on, which the Producer never sees.</summary>
/// <remarks>People write knowledge in Markdown (knowledge/knowledge.md); bake turns it into the JSON a run reads.</remarks>
public sealed record Baked(Knowledge[] Knowledge, Problem[] Problems, Problem[] HeldOut)
{
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static Baked Load(string path) => JsonSerializer.Deserialize<Baked>(File.ReadAllText(path), Options)!;

    public string Json() => JsonSerializer.Serialize(this, Options).ReplaceLineEndings("\n") + "\n";

    /// <summary>Reads the authored form: under "# Knowledge", a "## id" heading, "Keywords:" and "Related:" lines and the text;
    /// under "# Problems" and "# Held-out problems", one "- problem -> id, id" line per problem.</summary>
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
            else if (section == "Knowledge" && line.StartsWith("Keywords:", StringComparison.Ordinal)) keywords = Items(line[9..]);
            else if (section == "Knowledge" && line.StartsWith("Related:", StringComparison.Ordinal)) related = Items(line[8..]);
            else if (section == "Knowledge" && id.Length > 0 && line.Length > 0) text.Add(line);
            else if (section is "Problems" or "Held-out problems" && line.StartsWith("- ", StringComparison.Ordinal))
            {
                var arrow = line.LastIndexOf(" -> ", StringComparison.Ordinal);
                if (arrow < 0) throw new FormatException($"a problem needs ' -> ' and the ids that solve it: {line}");
                (section == "Problems" ? problems : heldOut).Add(new(line[2..arrow].Trim(), Items(line[(arrow + 4)..])));
            }
        }
        Close();
        var ids = knowledge.Select(k => k.Id).ToHashSet();
        var unknown = knowledge.SelectMany(k => k.Related).Concat(problems.Concat(heldOut).SelectMany(p => p.Relevant)).Where(r => !ids.Contains(r)).Distinct().ToList();
        return unknown.Count == 0 ? new([.. knowledge], [.. problems], [.. heldOut]) : throw new FormatException($"unknown knowledge ids: {string.Join(", ", unknown)}");
    }

    [NstAction("bake", "bake the knowledge written in Markdown at source into the JSON a run reads, at target")]
    public static int Bake(TextWriter output, string source, string target)
    {
        try
        {
            var baked = Parse(File.ReadAllText(source));
            File.WriteAllText(target, baked.Json());
            output.WriteLine($"{baked.Knowledge.Length} knowledge, {baked.Problems.Length} problems, {baked.HeldOut.Length} held out: {target}");
            return 0;
        }
        catch (Exception e) when (e is FormatException or IOException)
        {
            output.WriteLine(e.Message);
            return 1;
        }
    }
}
