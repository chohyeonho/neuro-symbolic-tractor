using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The chat's lines, kept in a folder of nst's own beside the machine file: the chat window takes the owner's lines from it
/// and posts its answers to it, the input pane (nst chat-input) posts the owner's lines, and the view draws it in the upper pane.</summary>
/// <remarks>The folder holds one JSON file per message under msgs, named by a time that sorts, its kind, and the writer's process:
/// {"id","kind","at","who","text"}, and "re" on a reply. The owner's lines come as kind in; answers go out as kind out under
/// who answered, each a reply naming in re the id of the one message of his it answers, and reasons as kind mark. The last line taken is kept in the folder, so a window started again never takes a line twice.</remarks>
public sealed class WindowLedger : IChatPane
{
    /// <summary>The kind of a line the owner sent.</summary>
    const string FromOwner = "in";
    /// <summary>The file that keeps the last line taken.</summary>
    const string CursorFile = "nst.cursor";

    readonly string folder, msgs;
    readonly int pollMs;
    readonly Queue<string> lines = new();
    readonly object gate = new();
    long lastNs;
    string? at;

    /// <summary>When the message the lines ReadLine now returns was posted: one message is fed only once the last one's lines are all read.</summary>
    public string? At => at;

    /// <summary>A pane over folder that looks for new lines every pollMs.</summary>
    public WindowLedger(string folder, int pollMs = 200)
    {
        this.folder = folder;
        msgs = Directory.CreateDirectory(Path.Combine(folder, "msgs")).FullName;
        this.pollMs = pollMs;
    }

    /// <summary>The window folder of the agents' session named session, beside the machine file.</summary>
    public static string Folder(string session) =>
        Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, session + ".window");

    /// <summary>The next line the owner sent, waiting for one; a message of several lines comes as continued lines, as ChatInput reads them.</summary>
    public string? ReadLine()
    {
        while (lines.Count == 0)
        {
            if (!Take()) Thread.Sleep(pollMs);
        }
        return lines.Dequeue();
    }

    /// <summary>Takes the first owner's line after the cursor and moves the cursor past it; false when none came.</summary>
    bool Take()
    {
        var cursor = File.Exists(Path.Combine(folder, CursorFile)) ? File.ReadAllText(Path.Combine(folder, CursorFile)).Trim() : "";
        foreach (var id in Directory.EnumerateFiles(msgs, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Where(i => string.CompareOrdinal(i, cursor) > 0).Order(StringComparer.Ordinal))
        {
            if (id.Split('-') is not [_, FromOwner, ..]) continue;
            // A file still being written is read on the next look, so the cursor stops before it.
            if (Read(id) is not { } msg) return false;
            Move(id);
            if ((string?)msg["text"] is not { } text) continue;
            at = (string?)msg["at"];
            Feed(text);
            return true;
        }
        return false;
    }

    JsonObject? Read(string id)
    {
        try { return JsonNode.Parse(File.ReadAllText(Path.Combine(msgs, id + ".json"))) as JsonObject; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    void Move(string id) => File.WriteAllText(Path.Combine(folder, CursorFile), id);

    /// <summary>Queues text as lines ChatInput joins back: each line but the last ends with a backslash, and a last line that
    /// ends with one gets another, which ChatInput takes as a backslash that ends the message.</summary>
    void Feed(string text)
    {
        var split = text.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < split.Length - 1; i++) lines.Enqueue(split[i] + "\\");
        lines.Enqueue(split[^1].EndsWith('\\') ? split[^1] + "\\" : split[^1]);
    }

    /// <summary>Posts what the chat window prints: an answer, whose first line names who answered, as kind out, and any other line as kind mark.</summary>
    public void Write(string text)
    {
        var body = text.ReplaceLineEndings("\n").Trim('\n');
        if (body.Length == 0) return;
        var head = body.IndexOf('\n');
        if (head > 0 && body[head - 1] == ':') Post("out", Who(body[..(head - 1)]), body[(head + 1)..].Trim('\n'));
        else Post("mark", "nst", body);
    }

    /// <summary>Posts who's answer as the reply to the message of his posted at, yyyy-MM-dd HH:mm:ss, kept as answering that one
    /// message and drawn under it; when no line of his was posted then, it is posted as an answer to none.</summary>
    public void Reply(string at, string who, string text)
    {
        var line = HisLines.Line(folder, at, DateTime.Now);
        Post("out", Who(who), text.ReplaceLineEndings("\n").Trim('\n'), line?.Id);
    }

    /// <summary>The producer's word in the chat, as the owner calls it.</summary>
    const string Producer = HisLines.Producer;

    /// <summary>Who answered, as the chat names him: the producer by its word alone, since the time already tells its lines apart.</summary>
    static string Who(string head) => head.StartsWith(AgentPanes.ProducerTab + " [", StringComparison.Ordinal) ? Producer : head;

    /// <summary>Posts a line the owner sent, under who, the name he goes by in the chat.</summary>
    public void Owner(string who, string text) => Post(FromOwner, who, text);

    /// <summary>One message as the view draws it: its id, which sorts, when it was posted, its kind, who wrote it, its text, and for a
    /// reply the id of the message of his it answers.</summary>
    public sealed record Message(string Id, string At, string Kind, string Who, string Text, string? Re = null);

    /// <summary>The whole messages whose id sorts after id, oldest first; a file still being written is left for the next look.</summary>
    public IReadOnlyList<Message> After(string id)
    {
        var found = new List<Message>();
        foreach (var name in Directory.EnumerateFiles(msgs, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Where(i => string.CompareOrdinal(i, id) > 0).Order(StringComparer.Ordinal))
        {
            if (Read(name) is not { } m) break;
            found.Add(new(name, (string?)m["at"] ?? "", (string?)m["kind"] ?? "", (string?)m["who"] ?? "", (string?)m["text"] ?? "", (string?)m["re"]));
        }
        return found;
    }

    /// <summary>Writes one message whole under a name that sorts after every one before it, so the upper pane never reads half of one,
    /// and returns its id.</summary>
    internal string Post(string kind, string who, string text, string? re = null)
    {
        long ns;
        lock (gate) ns = lastNs = Math.Max((DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100, lastNs + 1);
        var id = $"{ns:D20}-{kind}-{Environment.ProcessId}";
        var msg = new JsonObject
        {
            ["id"] = id, ["kind"] = kind, ["at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), ["who"] = who, ["text"] = text,
        };
        // A reply keeps the id of the one message of his it answers, which marks that line answered and draws it under that line.
        if (re is not null) msg["re"] = re;
        var part = Path.Combine(msgs, id + ".part");
        File.WriteAllText(part, msg.ToJsonString(), new UTF8Encoding(false));
        File.Move(part, Path.Combine(msgs, id + ".json"));
        return id;
    }
}
