using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The persistent store in dir: the approved strategy every run starts from, and a record of every verdict on a candidate.</summary>
public sealed class Store(string dir)
{
    /// <summary>The store in the folder the settings name.</summary>
    public Store() : this(Settings.Full(Settings.Value("StoreDir"))) { }

    string Active => Path.Combine(dir, "strategy.json");
    string History => Path.Combine(dir, "history.jsonl");

    /// <summary>Where an approved strategy is written whole before it replaces the active one; one per process.</summary>
    public string Partial => $"{Active}.{Environment.ProcessId}.partial";

    /// <summary>The approved strategy, or the initial one from the settings before any approval.</summary>
    /// <remarks>Refused, with the principle line Article 0 keeps, when an approved line of the history did not pass the
    /// verifier or set an approving part, or when the active strategy is not the last approved candidate.</remarks>
    public Strategy Strategy()
    {
        if (Breach() is { } breach) throw new InvalidOperationException(breach);
        var strategy = File.Exists(Active)
            ? JsonSerializer.Deserialize<Strategy>(File.ReadAllText(Active))
            : new([.. Settings.Value("InitialStrategy").Split(';').Select(v => float.Parse(v, CultureInfo.InvariantCulture))]);
        return strategy?.Weights?.Length == Nst.Strategy.Width
            ? strategy
            : throw new InvalidOperationException($"the strategy {(File.Exists(Active) ? $"in {Active}" : "InitialStrategy in Directory.Build.props")} is not {Nst.Strategy.Width} weights");
    }

    /// <summary>Appends a verdict on candidate with its evidence; an approved one also becomes the strategy of the next run.</summary>
    /// <remarks>The approved strategy is written whole aside and then moved over the active one, so a write that stops halfway
    /// leaves the last approved strategy as it was. Its verdict is appended only after the move, so a failed write records
    /// no approval either, and an approval whose record cannot be appended puts the last approved strategy back.</remarks>
    public void Record(Strategy candidate, bool approved, JsonObject evidence)
    {
        if (approved && Article0.Breach(Part.Weights, "the weights", Article0.Passed(evidence), "the approval of this candidate") is { } breach)
            throw new InvalidOperationException(breach);
        Directory.CreateDirectory(dir);
        var line = new JsonObject
        {
            ["at"] = DateTimeOffset.UtcNow.ToString("O"),
            ["candidate"] = JsonSerializer.SerializeToNode(candidate),
            ["approved"] = approved,
            ["evidence"] = evidence,
        };
        if (approved)
        {
            var last = File.Exists(Active) ? File.ReadAllText(Active) : null;
            File.WriteAllText(Partial, JsonSerializer.Serialize(candidate));
            File.Move(Partial, Active, overwrite: true);
            try { File.AppendAllText(History, line.ToJsonString() + "\n"); }
            catch
            {
                // The approval could not be recorded, so the strategy it replaced comes back.
                if (last is null) File.Delete(Active);
                else
                {
                    File.WriteAllText(Partial, last);
                    File.Move(Partial, Active, overwrite: true);
                }
                throw;
            }
            return;
        }
        File.AppendAllText(History, line.ToJsonString() + "\n");
    }

    /// <summary>Why the store breaks Article 0, or null when every approved step on record is allowed and the active
    /// strategy is the last of them.</summary>
    string? Breach()
    {
        JsonNode? last = null;
        foreach (var line in Records().Where(r => r["approved"] is JsonValue v && v.TryGetValue<bool>(out var a) && a))
        {
            var (part, sets) = Article0.PartOf(line["candidate"]);
            if (Article0.Breach(part, sets, Article0.Passed(line["evidence"]), $"the approved history line at {line["at"]}") is { } breach) return breach;
            last = line["candidate"];
        }
        if (!File.Exists(Active)) return null;
        var active = JsonNode.Parse(File.ReadAllText(Active));
        return last is not null && JsonNode.DeepEquals(active, last) ? null
            : Article0.Breach(Article0.PartOf(active).Part, Article0.PartOf(active).Sets, false, $"{Active}, which no approved history line wrote,");
    }

    /// <summary>Every verdict, oldest first.</summary>
    public IReadOnlyList<JsonNode> Records() =>
        File.Exists(History) ? [.. File.ReadAllLines(History).Where(l => l.Length > 0).Select(l => JsonNode.Parse(l)!)] : [];
}
