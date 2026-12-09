using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The chat pane over a skim window folder, so the chat tab shows the owner's window: skim window show draws the
/// conversation in the upper pane and skim window input takes his lines in the lower one, and nst only reads and writes the folder.</summary>
/// <remarks>The folder holds one JSON file per message under msgs, named by a time that sorts, its kind, and the writer's process:
/// {"id","kind","at","who","text"}. The owner's lines come as kind in; answers go out as kind out under who answered, and
/// reasons as kind mark. The last line taken is kept in the folder, so a window started again never takes a line twice.</remarks>
public sealed class WindowLedger : IChatPane
{
    /// <summary>The kinds skim window input gives a line the owner sends, to the plain recipient or to the producer, and the sender it
    /// gives a line a producer passed on, which is not the owner's.</summary>
    const string ToPlain = "in", ToProducer = "prod", PassedOn = "생산 → 소비";
    /// <summary>The file that keeps the last line taken.</summary>
    const string CursorFile = "nst.cursor";

    readonly string folder, msgs;
    readonly int pollMs;
    readonly Queue<string> lines = new();
    readonly object gate = new();
    long lastNs;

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

    /// <summary>The skim program the machine file's Skim key names, or null when it names none.</summary>
    public static string? Skim(IReadOnlyDictionary<string, IReadOnlyList<string>> machine) =>
        machine.TryGetValue("Skim", out var exe) && exe.Count == 1 && exe[0].Length > 0 ? Settings.Full(exe[0]) : null;

    /// <summary>The program of the chat tab's lower pane, skim window input over the session's folder, or null without skim.</summary>
    public static IReadOnlyList<string>? InputProgram(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string session) =>
        Skim(machine) is { } skim ? [skim, "window", "input", "--dir", Folder(session)] : null;

    /// <summary>Binds main as the window's main, the session the owner's lines go to, so the view's header names it.</summary>
    public void Bind(string main) =>
        File.WriteAllText(Path.Combine(folder, "claim.json"), new JsonObject { ["session"] = main, ["name"] = main }.ToJsonString(), new UTF8Encoding(false));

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
            if (id.Split('-') is not [_, ToPlain or ToProducer, ..]) continue;
            // A file still being written is read on the next look, so the cursor stops before it.
            if (Read(id) is not { } msg) return false;
            Move(id);
            if ((string?)msg["who"] == PassedOn || (string?)msg["text"] is not { } text) continue;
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

    /// <summary>The producer's word in the window, as skim's input names it.</summary>
    const string Producer = "생산";

    /// <summary>Who answered, as the window names him: the producer by its word alone, since the time already tells its lines apart.</summary>
    static string Who(string head) => head.StartsWith(AgentPanes.ProducerTab + " [", StringComparison.Ordinal) ? Producer : head;

    /// <summary>Writes one message whole under a name that sorts after every one before it, so the upper pane never reads half of one.</summary>
    void Post(string kind, string who, string text)
    {
        long ns;
        lock (gate) ns = lastNs = Math.Max((DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100, lastNs + 1);
        var id = $"{ns:D20}-{kind}-{Environment.ProcessId}";
        var msg = new JsonObject
        {
            ["id"] = id, ["kind"] = kind, ["at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), ["who"] = who, ["text"] = text,
        };
        var part = Path.Combine(msgs, id + ".part");
        File.WriteAllText(part, msg.ToJsonString(), new UTF8Encoding(false));
        File.Move(part, Path.Combine(msgs, id + ".json"));
    }
}
