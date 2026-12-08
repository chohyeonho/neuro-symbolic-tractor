using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Where this machine's agent program keeps its records: a folder with one file per running agent naming its
/// session, and a folder whose subfolders hold each session's transcript.</summary>
public sealed record AgentFiles(string Sessions, string Transcripts)
{
    /// <summary>The machine file's AgentSessionFolder and AgentTranscriptFolder, each a list of one full path.</summary>
    public static AgentFiles Of(IReadOnlyDictionary<string, IReadOnlyList<string>> machine) => new(Folder(machine, "AgentSessionFolder"), Folder(machine, "AgentTranscriptFolder"));

    static string Folder(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string key)
    {
        if (!machine.TryGetValue(key, out var folder) || folder.Count != 1)
            throw new InvalidOperationException($"the chat window needs {key} in this machine's file ({Settings.Value("MachineFile")}) as a list of one path");
        if (!folder[0].StartsWith('~') && !Path.IsPathFullyQualified(folder[0]))
            throw new InvalidOperationException($"{key} {folder[0]} in this machine's file is relative; give the full path");
        return Settings.Full(folder[0]);
    }

    /// <summary>The session id the agent process pid wrote in its record, or null when it has none that can be read.</summary>
    public string? Session(long pid)
    {
        var record = Path.Combine(Sessions, $"{pid}.json");
        try
        {
            using var file = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file, Encoding.UTF8);
            return Settings.Json(reader.ReadToEnd()) is JsonObject o && o["sessionId"] is JsonValue v && v.TryGetValue<string>(out var id)
                && id.Length > 0 && id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? id : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The transcript file of session id, in whichever subfolder of Transcripts holds it, or null while none does.</summary>
    public string? Transcript(string id)
    {
        try
        {
            return Directory.Exists(Transcripts)
                ? Directory.EnumerateFiles(Transcripts, id + ".jsonl", SearchOption.AllDirectories).FirstOrDefault()
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>One agent session's transcript: a JSONL file the agent appends to, read as the owner's messages and the agent's answers.</summary>
/// <remarks>A position is a line's index. The owner's message is a user line whose content is text and is not marked as meta;
/// each block of an answer is an assistant line, and the blocks of one reply share its message id and stop reason.
/// A tool call the guard denied comes back as a user line holding an error tool result whose text carries the guard's lead.</remarks>
public sealed class Transcript(string file)
{
    /// <summary>What one line holds: its kind, its text, the message it belongs to, whether that message stops the turn,
    /// and the guard's reasons on a denied line.</summary>
    sealed record Line(string Role, string Text, string? Message, bool Stops, IReadOnlyList<string>? Denied = null);

    readonly List<Line> lines = [];

    /// <summary>The bytes read so far, up to the end of the last whole line.</summary>
    long read;

    public string File => file;

    /// <summary>The position after the last whole line.</summary>
    public long End()
    {
        Load();
        return lines.Count;
    }

    /// <summary>The owner's messages and the answer blocks at or after position; an answer block ends the turn when its reply
    /// stops the turn and a later line shows the reply was written whole.</summary>
    public IReadOnlyList<TranscriptEntry> After(long position)
    {
        Load();
        var entries = new List<TranscriptEntry>();
        for (var i = (int)Math.Clamp(position, 0, lines.Count); i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Role == "user") entries.Add(new(i, "user", line.Text, false));
            else if (line.Role == "denied") entries.AddRange(line.Denied!.Select(reason => new TranscriptEntry(i, "denied", reason, false)));
            else if (line.Role == "assistant")
            {
                var next = i + 1 < lines.Count ? lines[i + 1] : null;
                var last = next is not null && !(next.Role == "assistant" && next.Message == line.Message);
                entries.Add(new(i, "assistant", line.Text, line.Stops && last));
            }
        }
        return entries;
    }

    /// <summary>Reads the whole lines added since the last read; a file that shrank or went away is read again from its start.</summary>
    void Load()
    {
        try
        {
            if (!System.IO.File.Exists(file)) { lines.Clear(); read = 0; return; }
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < read) { lines.Clear(); read = 0; }
            stream.Seek(read, SeekOrigin.Begin);
            var bytes = new byte[stream.Length - read];
            var got = 0;
            while (got < bytes.Length && stream.Read(bytes, got, bytes.Length - got) is var n and > 0) got += n;
            var start = 0;
            for (var i = 0; i < got; i++)
            {
                if (bytes[i] != '\n') continue;
                lines.Add(Parse(Encoding.UTF8.GetString(bytes, start, i - start)));
                start = i + 1;
            }
            read += start;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // An IOException from here would read as the chat pane closing.
            throw new InvalidOperationException($"the agent's transcript {file} cannot be read: {e.Message}", e);
        }
    }

    static readonly Line Other = new("other", "", null, false);

    static Line Parse(string text)
    {
        JsonNode? node;
        try { node = Settings.Json(text); }
        catch (JsonException) { return Other; }
        if (node is not JsonObject entry || entry["message"] is not JsonObject message) return Other;
        var type = Text(entry["type"]);
        var content = message["content"];
        var meta = entry["isMeta"] is JsonValue flag && flag.GetValueKind() == JsonValueKind.True;
        if (type == "user" && Text(message["role"]) == "user" && !meta)
        {
            // Tool results come back as user lines too, but their content is no text.
            if (Text(content) is { } said) return new("user", said, null, false);
            if (content is JsonArray parts && parts.Count > 0 && parts.All(p => Text(p?["type"]) == "text"))
                return new("user", string.Join("\n", parts.Select(p => Text(p?["text"]) ?? "")), null, false);
            if (content is JsonArray results && Denials(results) is { Count: > 0 } denied) return new("denied", "", null, false, denied);
            return Other;
        }
        if (type == "assistant")
        {
            var said = content is JsonArray blocks ? string.Concat(blocks.Where(b => Text(b?["type"]) == "text").Select(b => Text(b?["text"]) ?? "")) : "";
            // A reply that asks for a tool goes on; any other stop reason ends the turn.
            var stop = Text(message["stop_reason"]);
            return new("assistant", said, Text(message["id"]), stop is not null && stop != "tool_use");
        }
        return Other;
    }

    /// <summary>The guard's reason in each error tool result among blocks, from its lead on, dropping what the agent program wrapped before it.</summary>
    static List<string> Denials(JsonArray blocks)
    {
        var reasons = new List<string>();
        foreach (var block in blocks)
        {
            if (Text(block?["type"]) != "tool_result" || block?["is_error"] is not JsonValue error || error.GetValueKind() != JsonValueKind.True) continue;
            var said = block["content"] is JsonArray parts
                ? string.Join("\n", parts.Where(p => Text(p?["type"]) == "text").Select(p => Text(p?["text"]) ?? ""))
                : Text(block["content"]) ?? "";
            var at = said.IndexOf(Guard.DenyLead, StringComparison.Ordinal);
            if (at >= 0) reasons.Add(said[at..].TrimEnd());
        }
        return reasons;
    }

    static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

/// <summary>The agent in one tab of the running agents' session, reached through Herdr: the producer, or a consumer; its answers are read from its transcript, never from its pane.</summary>
public sealed class HerdrAgent(Herdr herdr, string session, string label, AgentFiles files) : IConsumerLink
{
    /// <summary>The agent's pane, as last found.</summary>
    string? pane;

    /// <summary>The transcript of the agent's session, as last found.</summary>
    Transcript? transcript;

    /// <summary>The agent's session id, as last found.</summary>
    string? id;

    public bool Running() => Call(herdr, session, () =>
    {
        var tab = herdr.Tabs(session).FirstOrDefault(t => t.Label == label).Tab;
        var agent = tab is null ? null : herdr.Agents(session).Where(a => a.Tab == tab).Select(a => a.Pane).FirstOrDefault();
        pane = agent;
        if (agent is null) return false;
        // The agent's process names its session; until it has written that record, it cannot be followed and counts as not running.
        var found = herdr.Foreground(session, agent).Select(files.Session).FirstOrDefault(s => s is not null);
        if (found is null) return false;
        if (found != id) { id = found; transcript = null; }
        return true;
    });

    public void Send(string text) => Call(herdr, session, () =>
    {
        if (pane is null && !Running()) throw new InvalidOperationException($"the agent in the {label} tab is not running");
        herdr.Prompt(session, pane!, text);
        return true;
    });

    public long End() => Current()?.End() ?? 0;

    public IReadOnlyList<TranscriptEntry> After(long position) => Current()?.After(position) ?? [];

    /// <summary>The agent's transcript, or null while its session has written none yet.</summary>
    Transcript? Current()
    {
        if (id is null) Running();
        if (transcript is null && id is not null && files.Transcript(id) is { } file) transcript = new(file);
        return transcript;
    }

    /// <summary>Runs a Herdr call on session; a failure while the session is not running is SessionGone.</summary>
    internal static T Call<T>(Herdr herdr, string session, Func<T> act)
    {
        try { return act(); }
        catch (InvalidOperationException e) when (e is not SessionGone)
        {
            if (!herdr.Running(session)) throw new SessionGone($"the agents' Herdr session {session} is not running");
            throw;
        }
    }
}

/// <summary>The consumer tabs of the running agents' session, reached through Herdr; each opens as nst consumer opens one, its agent behind the guard.</summary>
/// <remarks>Open waits up to startMs for the agent to run and name its session, so the task is not sent to a pane still starting it.</remarks>
public sealed class HerdrConsumerTabs(Herdr herdr, string session, IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string hooks, AgentFiles files, int startMs)
    : IConsumerTabs
{
    /// <summary>The link of each tab found or opened, kept so its transcript is not read again from its start.</summary>
    readonly Dictionary<string, HerdrAgent> links = [];

    public IConsumerLink Open(string folder, string label)
    {
        links.Remove(label);
        var program = AgentPanes.GuardedProgram(machine, hooks);
        var panes = new AgentPanes(herdr);
        HerdrAgent.Call(herdr, session, () => panes.Consumer(program, session, folder, label));
        var link = new HerdrAgent(herdr, session, label, files);
        SessionGone? gone = null;
        try
        {
            Wait.For(_ =>
            {
                try { return link.Running(); }
                catch (SessionGone e) { gone = e; return true; }
            }, startMs, $"no consumer tab opened: the agent in the {label} tab did not start and name its session");
        }
        catch (InvalidOperationException e) { throw panes.Closed(new(session, ""), label, null, e); }
        if (gone is not null) throw gone;
        return links[label] = link;
    }

    public IConsumerLink? Find(string label) => HerdrAgent.Call<IConsumerLink?>(herdr, session, () =>
    {
        if (!herdr.Tabs(session).Any(t => t.Label == label)) { links.Remove(label); return null; }
        if (!links.TryGetValue(label, out var link)) links[label] = link = new(herdr, session, label, files);
        return link;
    });

    public void Close(string label) => HerdrAgent.Call(herdr, session, () =>
    {
        links.Remove(label);
        foreach (var tab in herdr.Tabs(session).Where(t => t.Label == label).Select(t => t.Tab).ToList())
            herdr.CloseTab(new(session, ""), tab);
        return true;
    });
}
