using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The hippocampus in dir: one JSON file per remembered episode, named by its id.</summary>
/// <remarks>The folder the settings name is under the home folder, so what was said and felt never enters this repository.</remarks>
public sealed partial class EpisodeStore(string dir)
{
    /// <summary>The hippocampus in the folder the settings name.</summary>
    public EpisodeStore() : this(Settings.Full(Settings.Value("HippocampusDir"))) { }

    public string Dir => dir;

    /// <summary>How an episode is written and read; a part left out, such as its time or feeling, fails the read rather than
    /// reading as year 1 or as None. A feeling is read only as one of its five names: FeelingConverter comes first because the first
    /// converter that can convert a type wins.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new FeelingConverter(), new JsonStringEnumConverter() },
    };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex IdShape();

    /// <summary>Why episode cannot be kept, or null when it can: an id that is not a file name, or a part left empty.</summary>
    public static string? Refusal(Episode? episode) => episode switch
    {
        null => "no episode",
        { Id: null } or { Id: "" } => "an episode needs an id",
        _ when !IdShape().IsMatch(episode.Id) => $"episode id {episode.Id} is not letters, digits, '_', '.' or '-'",
        { Situation: null } or { Situation.Words: null or "" } => $"episode {episode.Id} needs his line",
        { Situation.Form: null } => $"episode {episode.Id} needs the words of his line's form, even none",
        _ when episode.Situation.Form.Any(string.IsNullOrWhiteSpace) => $"episode {episode.Id} has an empty word in his line's form",
        { Act: null or "" } => $"episode {episode.Id} needs my act",
        _ when !Enum.IsDefined(episode.Feeling) => $"episode {episode.Id} has a feeling nobody named",
        { Cause: null or "" } => $"episode {episode.Id} needs its cause",
        { ShouldHaveDone: null or "" } => $"episode {episode.Id} needs what I should have done",
        { Related: null } => $"episode {episode.Id} needs its related ids, even none",
        _ when episode.Related.Any(string.IsNullOrWhiteSpace) => $"episode {episode.Id} has an empty related id",
        { Broke: { } broke } when string.IsNullOrWhiteSpace(broke) => $"episode {episode.Id} names an empty principle line it broke; leave broke out when it broke none",
        { Corrects: { } corrects } when corrects.Any(string.IsNullOrWhiteSpace) => $"episode {episode.Id} has an empty id among those it corrects",
        { Corrects: { } corrects } when corrects.Contains(episode.Id) => $"episode {episode.Id} names itself among those it corrects; keeping it under its id already replaces it",
        _ => null,
    };

    /// <summary>Keeps episode, replacing the one with its id; the file is written whole aside and then moved into place.</summary>
    public void Add(Episode episode)
    {
        if (Refusal(episode) is { } why) throw new ArgumentException(why, nameof(episode));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{episode.Id}.json");
        var partial = $"{file}.{Environment.ProcessId}.partial";
        File.WriteAllText(partial, JsonSerializer.Serialize(episode, Options).ReplaceLineEndings("\n") + "\n");
        File.Move(partial, file, overwrite: true);
    }

    /// <summary>Every episode kept, oldest first.</summary>
    /// <remarks>A file that cannot be read, is not JSON, holds no episode or holds one Add would refuse throws an
    /// InvalidOperationException naming it.</remarks>
    public IReadOnlyList<Episode> All() => Directory.Exists(dir)
        ? [.. Directory.EnumerateFiles(dir, "*.json").Select(Read).OrderBy(e => e.At).ThenBy(e => e.Id, StringComparer.Ordinal)]
        : [];

    /// <summary>The episode file holds.</summary>
    static Episode Read(string file)
    {
        Episode? episode;
        try { episode = JsonSerializer.Deserialize<Episode>(File.ReadAllText(file), Options); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{file} cannot be read as an episode: {e.Message}", e);
        }
        if (episode is null) throw new InvalidOperationException($"{file} holds no episode");
        if (Refusal(episode) is { } why) throw new InvalidOperationException($"{file} cannot be read as an episode: {why}");
        return episode;
    }

    /// <summary>The folder where the first passes nst drafts for his lines wait for remember; All never reads it as episodes.</summary>
    string Drafts => Path.Combine(dir, "first-pass");

    /// <summary>The file first pass id is kept in.</summary>
    string Draft(string id) => Path.Combine(Drafts, $"{id}.json");

    /// <summary>Whether name is the id of a first pass waiting here.</summary>
    public bool HoldsFirstPass(string name) => IdShape().IsMatch(name) && File.Exists(Draft(name));

    /// <summary>How many first passes wait at most: drafting one more lets the oldest go, so this store alone releases them.</summary>
    public const int FirstPassesKept = 50;

    /// <summary>How much of my last answer the engine is shown with a first pass; the first pass keeps it whole.</summary>
    const int ActShown = 300;

    /// <summary>Drafts the first pass of an episode for his line, written at at, after act, my last answer, keeps it here under
    /// an id from at, and returns what the engine is handed with the line: the first pass, and the one remember call that keeps
    /// it with the fields that need judgment. A draft that cannot be written says why, and the turn goes on.</summary>
    public string FirstPass(string line, string act, DateTime at)
    {
        try
        {
            Directory.CreateDirectory(Drafts);
            var id = at.ToString("MMdd-HHmmss", CultureInfo.InvariantCulture);
            for (var n = 2; File.Exists(Draft(id)); n++) id = at.ToString("MMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + n.ToString(CultureInfo.InvariantCulture);
            var draft = new Episode(id, new DateTimeOffset(at), new Situation([], line), act, Feeling.None, "", "", [], null, []);
            var file = Draft(id);
            var partial = $"{file}.{Environment.ProcessId}.partial";
            File.WriteAllText(partial, JsonSerializer.Serialize(draft, Options).ReplaceLineEndings("\n") + "\n");
            File.Move(partial, file, overwrite: true);
            foreach (var old in new DirectoryInfo(Drafts).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(FirstPassesKept)) old.Delete();
            var shown = act.Length <= ActShown ? act : act[..ActShown] + $" ... ({act.Length - ActShown} more characters, kept whole in the first pass)";
            var text = new StringBuilder();
            text.AppendLine($"nst drafted the first pass of an episode for the line below, held as {id}:");
            text.AppendLine($"- at: {draft.At:O}");
            text.AppendLine("- his line: the line below, word for word");
            text.AppendLine(act.Length > 0 ? $"- my last answer: {shown}" : "- my last answer: none yet in this session");
            text.AppendLine("When the line points out a slip of mine, the fix goes into the why of the rule it broke, not into this episode; the episode is only a case under that rule's line, kept with this one call, giving as its input only the fields left to fill:");
            text.AppendLine($$$"""TOOL {"action":"remember","args":["{{{id}}}"],"input":"{\"broke\":\"<...>\",\"cause\":\"<...>\",\"shouldHaveDone\":\"<...>\",\"feeling\":\"<...>\",\"corrects\":[],\"situation\":{\"form\":[]}}"}""");
            text.AppendLine("- broke: the principle line it broke, word for word; leave it out when it broke none");
            text.AppendLine("- cause: the cause, in one sentence");
            text.AppendLine("- shouldHaveDone: what I should have done");
            text.AppendLine($"- feeling: {string.Join(", ", Enum.GetNames<Feeling>())}");
            text.AppendLine("- corrects: the ids of earlier kept episodes it corrects, or none");
            text.AppendLine("- situation.form: the words that give his line its form, which recall finds it by, or none");
            if (act.Length == 0) text.AppendLine("- act: what I wrote that he points at, since this first pass holds no answer of mine");
            return text.ToString().TrimEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"nst could not draft the first pass of an episode for the line below: {e.Message}";
        }
    }

    [NstAction("remember", "keep an episode in the hippocampus, replacing one with its id: episode is a JSON file holding it whole, or the id of the first pass nst drafted with his line, with the fields left to fill as the call's input, a JSON object; when it corrects earlier kept episodes, list their ids in its corrects, and recall then brings back only it", 4)]
    public static int Remember(TextWriter output, string episode)
    {
        var store = new EpisodeStore();
        return store.HoldsFirstPass(episode) ? RememberFirstPass(output, episode, Filled(), store) : RememberIn(output, episode, store);
    }

    /// <summary>The fields filled for a first pass, as the call's input; empty when nothing is piped in, so nst never waits on a keyboard.</summary>
    static string Filled()
    {
        if (!Console.IsInputRedirected) return "";
        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, throwOnInvalidBytes: true));
        return reader.ReadToEnd();
    }

    /// <summary>Keeps first pass id in store with filled, a JSON object of the fields that need judgment, laid over it (an object
    /// inside, such as situation, field by field), and prints its id, or prints why it cannot be kept.</summary>
    public static int RememberFirstPass(TextWriter output, string id, string filled, EpisodeStore store)
    {
        JsonNode? node;
        try
        {
            node = Settings.Json(File.ReadAllText(store.Draft(id)));
            if (filled.Trim().Length > 0)
            {
                if (Settings.Json(filled) is not JsonObject fields) { output.WriteLine($"the fields filled for first pass {id} are not a JSON object"); return 1; }
                if (node is JsonObject held) Lay(fields, held);
            }
        }
        catch (JsonException e) { output.WriteLine($"the fields filled for first pass {id} are not JSON: {e.Message}"); return 1; }
        catch (IOException e) { output.WriteLine($"first pass {id} cannot be read: {e.Message}"); return 1; }
        return Keep(output, node, $"first pass {id}", store, "; give the fields left to fill as the call's input, a JSON object");
    }

    /// <summary>Lays fields over held: each field replaces the one of its name, and an object meets an object field by field.</summary>
    static void Lay(JsonObject fields, JsonObject held)
    {
        foreach (var (name, value) in fields.ToList())
        {
            if (value is JsonObject inner && held[name] is JsonObject under) Lay(inner, under);
            else held[name] = value?.DeepClone();
        }
    }

    /// <summary>Why episode cannot correct what it names among kept, or null when it can: each id it corrects must be an episode
    /// kept before it, so a mistyped id does not leave the stale episode recalled.</summary>
    static string? Uncorrectable(Episode episode, IReadOnlyList<Episode> kept) =>
        (episode.Corrects ?? []).Select(id => kept.FirstOrDefault(e => e.Id == id) switch
        {
            null => $"episode {episode.Id} corrects {id}, which the hippocampus does not keep",
            { } old when old.At >= episode.At => $"episode {episode.Id} corrects {id}, which was kept at {old.At:O}, not before it at {episode.At:O}",
            _ => null,
        }).FirstOrDefault(why => why is not null);

    /// <summary>Keeps the episode file holds in store and prints its id, or prints why it cannot be kept.</summary>
    public static int RememberIn(TextWriter output, string file, EpisodeStore store)
    {
        JsonNode? node;
        try { node = Settings.Json(File.ReadAllText(file)); }
        catch (Exception e) when (e is JsonException or IOException) { output.WriteLine($"{file} is not an episode: {e.Message}"); return 1; }
        return Keep(output, node, file, store, "");
    }

    /// <summary>Keeps the episode node holds in store and prints its id, or prints why it cannot be kept, naming source and adding
    /// hint to a refusal of a part.</summary>
    static int Keep(TextWriter output, JsonNode? node, string source, EpisodeStore store, string hint)
    {
        Episode? episode;
        try { episode = node.Deserialize<Episode>(Options); }
        catch (JsonException e) { output.WriteLine($"{source} is not an episode: {e.Message}"); return 1; }
        if (Refusal(episode) is { } why) { output.WriteLine(why + hint); return 1; }
        if (Uncorrectable(episode!, store.All()) is { } wrong) { output.WriteLine(wrong); return 1; }
        store.Add(episode!);
        output.WriteLine($"{episode!.Id}: {store.Dir}");
        return 0;
    }
}
