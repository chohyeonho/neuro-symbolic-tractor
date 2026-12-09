using System.Text.Json;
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

    [NstAction("remember", "keep the episode in the JSON file in the hippocampus, replacing one with its id; when it corrects earlier kept episodes, list their ids in its corrects, and recall then brings back only it", 4)]
    public static int Remember(TextWriter output, string file) => RememberIn(output, file, new EpisodeStore());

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
        Episode? episode;
        try { episode = Settings.Json(File.ReadAllText(file)).Deserialize<Episode>(Options); }
        catch (Exception e) when (e is JsonException or IOException) { output.WriteLine($"{file} is not an episode: {e.Message}"); return 1; }
        if (Refusal(episode) is { } why) { output.WriteLine(why); return 1; }
        if (Uncorrectable(episode!, store.All()) is { } wrong) { output.WriteLine(wrong); return 1; }
        store.Add(episode!);
        output.WriteLine($"{episode!.Id}: {store.Dir}");
        return 0;
    }
}
