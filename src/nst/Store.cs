using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The persistent store: the active strategy every run starts from, and the history of every verified change.</summary>
public sealed class Store(string dir)
{
    public Store() : this(Settings.Full(Settings.Value("StoreDir"))) { }

    string Active => Path.Combine(dir, "strategy.json");
    string History => Path.Combine(dir, "history.jsonl");

    /// <summary>The approved strategy, or the initial one from the settings before any approval.</summary>
    public Strategy Strategy()
    {
        if (File.Exists(Active)) return JsonSerializer.Deserialize<Strategy>(File.ReadAllText(Active))!;
        var w = Settings.Value("InitialStrategy").Split(';').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return new(w[0], w[1], w[2]);
    }

    /// <summary>Appends a verification record; an approved one also becomes the strategy of the next run.</summary>
    public void Record(Strategy candidate, bool approved, JsonObject evidence)
    {
        Directory.CreateDirectory(dir);
        var line = new JsonObject
        {
            ["at"] = DateTimeOffset.UtcNow.ToString("O"),
            ["candidate"] = JsonSerializer.SerializeToNode(candidate),
            ["approved"] = approved,
            ["evidence"] = evidence,
        };
        File.AppendAllText(History, line.ToJsonString() + "\n");
        if (!approved) return;
        File.WriteAllText(Active + ".partial", JsonSerializer.Serialize(candidate));
        File.Move(Active + ".partial", Active, overwrite: true);
    }

    /// <summary>Every record, oldest first.</summary>
    public IReadOnlyList<JsonNode> Records() =>
        File.Exists(History) ? [.. File.ReadAllLines(History).Where(l => l.Length > 0).Select(l => JsonNode.Parse(l)!)] : [];
}
