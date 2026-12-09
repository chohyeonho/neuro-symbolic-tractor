using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The persistent store in dir: history.jsonl, one line per verdict on a candidate. The candidate of the last
/// approved line is the strategy every run starts from; no other file keeps it.</summary>
public sealed class Store(string dir)
{
    /// <summary>The store in the folder the settings name.</summary>
    public Store() : this(Settings.Full(Settings.Value("StoreDir"))) { }

    string History => Path.Combine(dir, "history.jsonl");

    /// <summary>The candidate of the last approved verdict, or the initial one from the settings before any approval.</summary>
    public Strategy Strategy()
    {
        var approved = Records().LastOrDefault(r => (bool)r["approved"]!);
        try
        {
            return approved is null
                ? new([.. Settings.Value("InitialStrategy").Split(';').Select(v => float.Parse(v, CultureInfo.InvariantCulture))])
                : approved["candidate"].Deserialize<Strategy>()!;
        }
        catch (ArgumentException e)
        {
            throw new InvalidOperationException($"the strategy {(approved is null ? "InitialStrategy in Directory.Build.props" : $"of the last approved line in {History}")}: {e.Message}", e);
        }
    }

    /// <summary>Appends a verdict on candidate with a copy of its evidence; an approved one is the strategy of the next run.</summary>
    /// <remarks>The line is the only copy of the approved strategy, so the verdict and the strategy it makes active are one
    /// write: when the append fails, neither changes.</remarks>
    public void Record(Strategy candidate, bool approved, JsonObject evidence)
    {
        var line = new JsonObject
        {
            ["at"] = DateTimeOffset.UtcNow.ToString("O"),
            ["candidate"] = JsonSerializer.SerializeToNode(candidate),
            ["approved"] = approved,
            ["evidence"] = evidence.DeepClone(),
        };
        Directory.CreateDirectory(dir);
        using var history = new FileStream(History, FileMode.Append, FileAccess.Write, FileShare.Read);
        history.Write(Encoding.UTF8.GetBytes(line.ToJsonString() + "\n"));
    }

    /// <summary>Every verdict, oldest first.</summary>
    public IReadOnlyList<JsonNode> Records() =>
        File.Exists(History) ? [.. File.ReadAllLines(History).Where(l => l.Length > 0).Select(l => JsonNode.Parse(l)!)] : [];
}
