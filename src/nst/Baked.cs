using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nst;

/// <summary>A piece of knowledge: its text, the keywords that name it, and the ids of the knowledge it relates to.</summary>
public sealed record Knowledge(string Id, string Text, string[] Keywords, string[] Related);

/// <summary>A problem and the ids of the knowledge that solves it.</summary>
public sealed record Problem(string Text, string[] Relevant);

/// <summary>What I felt: one of the four feelings the owner has named for me, or none when I named none at the time.</summary>
/// <remarks>A feeling is filled only from what I said then or what he named, never guessed afterwards.</remarks>
public enum Feeling { None, Shame, Gratitude, Sadness, Anger }

/// <summary>How a feeling is read from text.</summary>
public static class Feelings
{
    /// <summary>The one feeling whose name is name, ignoring case, or null. A list of names or a number is not a name, though an
    /// enum parse reads either as the names' sum.</summary>
    public static Feeling? Named(string? name) =>
        Enum.GetValues<Feeling>().Where(f => string.Equals(f.ToString(), name, StringComparison.OrdinalIgnoreCase)).Cast<Feeling?>().FirstOrDefault();
}

/// <summary>Reads a feeling only as one of the five names and writes it as its name.</summary>
public sealed class FeelingConverter : JsonConverter<Feeling>
{
    public override Feeling Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        return Feelings.Named(text)
            ?? throw new JsonException($"feeling {text ?? Encoding.UTF8.GetString(reader.ValueSpan)} is not one of {string.Join(", ", Enum.GetNames<Feeling>())}");
    }

    public override void Write(Utf8JsonWriter writer, Feeling value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}

/// <summary>His line that started an episode: the words that give it its form, such as a presumption or a why, and the line as he wrote it.</summary>
public sealed record Situation(string[] Form, string Words);

/// <summary>An explanation remembered beside the knowledge: his line, my act (what I wrote) and feeling, the cause in one sentence,
/// what I should have done, the related episode ids, for a slip he pointed out the principle line it broke, word for word, and
/// the ids of the earlier episodes it corrects, which then no longer stand. Episodes with the same cause are linked, so recalling
/// one brings the other.</summary>
public sealed record Episode(string Id, DateTimeOffset At, Situation Situation, string Act, Feeling Feeling, string Cause, string ShouldHaveDone, string[] Related, string? Broke = null, string[]? Corrects = null)
{
    /// <summary>The episodes still in force, in the order given (oldest first): each one no later episode corrects.</summary>
    /// <remarks>Only a later episode replaces one, so two that name each other leave the later standing; an episode corrected
    /// stays out even when the one that corrected it is corrected in turn, since that one was replaced, not withdrawn.</remarks>
    public static IReadOnlyList<Episode> InForce(IReadOnlyList<Episode> oldestFirst)
    {
        var corrected = new HashSet<string>(StringComparer.Ordinal);
        for (var i = oldestFirst.Count - 1; i >= 0; i--)
            foreach (var id in oldestFirst[i].Corrects ?? [])
                if (oldestFirst.Take(i).Any(e => e.Id == id)) corrected.Add(id);
        return [.. oldestFirst.Where(e => !corrected.Contains(e.Id))];
    }

    /// <summary>The cause as a key: case, spacing and a closing period do not make two causes differ.</summary>
    public string CauseKey => string.Join(' ', Cause.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');

    /// <summary>The ids each episode is linked to: those it names, those that name it, and those with the same cause.</summary>
    public static IReadOnlyDictionary<string, string[]> Links(IReadOnlyList<Episode> episodes) =>
        episodes.ToDictionary(e => e.Id, e => episodes.Where(o => o.Id != e.Id
            && (e.Related.Contains(o.Id) || o.Related.Contains(e.Id) || (e.CauseKey.Length > 0 && o.CauseKey == e.CauseKey))).Select(o => o.Id).ToArray());

    /// <summary>The episode as knowledge the Consumer ranks: his line, my act and the principle line it broke as its text, the form
    /// of his line (cue words, which may come from any of the three) and my feeling as its keywords, and the episodes it is linked
    /// to as its relations.</summary>
    public Knowledge Passage(string[] linked) =>
        new(Id, $"{Situation.Words}\n{Act}{(Broke is null ? "" : "\n" + Broke)}", [.. Situation.Form, .. Feeling == Feeling.None ? Array.Empty<string>() : [Keyword(Feeling)]], linked);

    /// <summary>A feeling as the word a query names it by.</summary>
    public static string Keyword(Feeling feeling) => feeling.ToString().ToLowerInvariant();
}

/// <summary>Knowledge baked for a run: what the Consumer retrieves from, and the problems its retrieval is measured on.</summary>
/// <remarks>People write knowledge in Markdown (knowledge/knowledge.md); bake turns it into the JSON a run reads.</remarks>
public sealed record Baked(Knowledge[] Knowledge, Problem[] Problems)
{
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static Baked Load(string path) =>
        JsonSerializer.Deserialize<Baked>(File.ReadAllText(path), Options) ?? throw new InvalidOperationException($"{path} holds no baked knowledge");

    public string Json() => JsonSerializer.Serialize(this, Options).ReplaceLineEndings("\n") + "\n";

    /// <summary>Reads the authored form: under "# Knowledge", a "## id" heading, "Keywords:" and "Related:" lines and the text;
    /// under "# Problems", one "- problem -> id, id" line per problem.</summary>
    /// <remarks>Refuses an id written twice, a problem without its ids, and a relation or problem naming an id nobody wrote.</remarks>
    public static Baked Parse(string markdown)
    {
        var knowledge = new List<Knowledge>();
        var problems = new List<Problem>();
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
            else if (section == "Problems" && line.StartsWith("- ", StringComparison.Ordinal))
            {
                var arrow = line.LastIndexOf(" -> ", StringComparison.Ordinal);
                string[] relevant = arrow < 0 ? [] : Items(line[(arrow + 4)..]);
                // A problem no id solves would count as solved under every strategy.
                if (relevant.Length == 0) throw new FormatException($"a problem needs ' -> ' and the ids that solve it: {line}");
                problems.Add(new(line[2..arrow].Trim(), relevant));
            }
        }
        Close();
        if (knowledge.GroupBy(k => k.Id).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new FormatException($"knowledge {twice.Key} is written twice");
        var ids = knowledge.Select(k => k.Id).ToHashSet();
        var unknown = knowledge.SelectMany(k => k.Related).Concat(problems.SelectMany(p => p.Relevant)).Where(r => !ids.Contains(r)).Distinct().ToList();
        return unknown.Count == 0 ? new([.. knowledge], [.. problems]) : throw new FormatException($"unknown knowledge ids: {string.Join(", ", unknown)}");
    }

    [NstAction("bake", "bake the knowledge written in Markdown at source into the JSON a run reads, at target", 2)]
    public static int Bake(TextWriter output, string source, string target)
    {
        var baked = Parse(File.ReadAllText(source));
        File.WriteAllText(target, baked.Json());
        output.WriteLine($"{baked.Knowledge.Length} knowledge, {baked.Problems.Length} problems: {target}");
        return 0;
    }
}
