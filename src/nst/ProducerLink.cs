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

    /// <summary>The session id the agent process pid wrote in its record, or null when it has none that can be read, or the record
    /// is an earlier process's: one that no running process pid holds, or one written before the process pid started.</summary>
    /// <remarks>A tab nst closes ends its agent without a word, so its record stays; Windows then gives its pid to a new process,
    /// such as the shell of the next consumer tab, and the dead session's record would name that tab's session, so the handoff
    /// sent the task to the live agent and read the dead one's transcript for its result.</remarks>
    public string? Session(long pid)
    {
        var record = Path.Combine(Sessions, $"{pid}.json");
        try
        {
            if (!System.IO.File.Exists(record) || !Holds(pid, System.IO.File.GetLastWriteTimeUtc(record))) return null;
            using var file = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file, Encoding.UTF8);
            return Settings.Json(reader.ReadToEnd()) is JsonObject o && o["sessionId"] is JsonValue v && v.TryGetValue<string>(out var id)
                && id.Length > 0 && id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? id : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>How long before its process's start a record may seem written, for the two clocks' rounding.</summary>
    static readonly TimeSpan Rounding = TimeSpan.FromSeconds(1);

    /// <summary>Whether a record written at written can be the one process pid wrote: pid runs and started no later than that, or
    /// its start time cannot be read by this user.</summary>
    static bool Holds(long pid, DateTime written)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return process.StartTime.ToUniversalTime() - Rounding <= written;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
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
/// <remarks>A position is a line's index. The owner's message is a text user line not marked as meta, or a queued prompt attachment;
/// an answer block is an assistant line, its chain of parentUuid running back to the message it answers.</remarks>
public sealed class Transcript(string file)
{
    /// <summary>What one line holds: its kind, its text, the message it belongs to, whether that message stops the turn, its
    /// own uuid and its parent's in the agent's chain of lines, the owner's message that chain runs back to, what it says
    /// about a stopping reply before it, and the guard's reasons on a denied line.</summary>
    sealed record Line(string Role, string Text, string? Message, bool Stops, string? Uuid = null, string? Parent = null, int? Owner = null,
        Says After = Says.Ended, IReadOnlyList<string>? Denied = null, string? Told = null);

    /// <summary>What a line says about a stopping reply before it: that the turn ended there, nothing yet, or that a Stop hook
    /// blocked the stop and the turn goes on.</summary>
    enum Says { Ended, Nothing, Blocked }

    readonly List<Line> lines = [];

    /// <summary>The position of each line by its uuid.</summary>
    readonly Dictionary<string, int> chain = [];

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
    /// stops the turn and a later line shows the reply was written whole and the turn ended there.</summary>
    public IReadOnlyList<TranscriptEntry> After(long position)
    {
        Load();
        var entries = new List<TranscriptEntry>();
        for (var i = (int)Math.Clamp(position, 0, lines.Count); i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Role == "user") entries.Add(new(i, "user", line.Text, false, i));
            else if (line.Role == "denied") entries.AddRange(line.Denied!.Select(reason => new TranscriptEntry(i, "denied", reason, false, line.Owner)));
            else if (line.Role == "assistant") entries.Add(new(i, "assistant", line.Text, line.Stops && Ended(i), line.Owner, line.Told));
        }
        return entries;
    }

    /// <summary>Whether the agent rests between turns: the last line that is a message to it, a denied call or a reply block is a
    /// reply block that stops the turn, its stop reason no tool_use, so no turn and no tool call is under way; false for a transcript
    /// with no such line, so a caller that ends the agent only when it rests refuses then.</summary>
    public bool Resting()
    {
        Load();
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (line.Role is "user" or "denied") return false;
            if (line.Role == "assistant") return line.Stops;
        }
        return false;
    }

    /// <summary>Whether the turn ended at the reply block at i: the first later line that says anything is not a block of the
    /// same reply, a reply on the same owner's chain, or a Stop hook's block of the stop; after a block, the owner's next
    /// message ends it there.</summary>
    bool Ended(int i)
    {
        var line = lines[i];
        var blocked = false;
        for (var j = i + 1; j < lines.Count; j++)
        {
            var next = lines[j];
            if (next.Role == "assistant") return next.Message != line.Message && !(next.Owner is { } owner && owner == line.Owner);
            // After a block only the continued reply or the owner's next message says anything; the owner's message ends the turn at the block.
            if (blocked) { if (next.Role == "user") return true; continue; }
            if (next.After == Says.Blocked) blocked = true;
            else if (next.After == Says.Ended) return true;
        }
        // A Stop hook may still block the stop, and the agent writes nothing while one runs, so the last line ends nothing yet.
        return false;
    }

    /// <summary>Reads the whole lines added since the last read; a file that shrank or went away is read again from its start.</summary>
    void Load()
    {
        try
        {
            if (!System.IO.File.Exists(file)) { Restart(); return; }
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < read) Restart();
            stream.Seek(read, SeekOrigin.Begin);
            var bytes = new byte[stream.Length - read];
            var got = 0;
            while (got < bytes.Length && stream.Read(bytes, got, bytes.Length - got) is var n and > 0) got += n;
            var start = 0;
            for (var i = 0; i < got; i++)
            {
                if (bytes[i] != '\n') continue;
                Add(Parse(Encoding.UTF8.GetString(bytes, start, i - start)));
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

    void Restart()
    {
        lines.Clear();
        chain.Clear();
        read = 0;
    }

    /// <summary>Adds line, with the owner's message its chain runs back to: itself for an owner's message, else its parent's,
    /// or none when its parent is not an earlier line.</summary>
    void Add(Line line)
    {
        var at = lines.Count;
        var owner = line.Role == "user" ? at : line.Parent is { } parent && chain.TryGetValue(parent, out var up) ? lines[up].Owner : null;
        lines.Add(line with { Owner = owner });
        if (line.Uuid is { } uuid) chain.TryAdd(uuid, at);
    }

    static readonly Line Other = new("other", "", null, false);

    static Line Parse(string text)
    {
        JsonNode? node;
        try { node = Settings.Json(text); }
        catch (JsonException) { return Other; }
        return node is JsonObject o ? Kind(o) with { Uuid = Text(o["uuid"]), Parent = Text(o["parentUuid"]) } : Other;
    }

    static Line Kind(JsonNode node)
    {
        // A prompt that arrives while the agent is mid-turn is folded into that turn: the agent writes it only as a queued
        // command attachment, with no user line. The queue's own lines stay Other, since the one that takes it may hold no text.
        if (node is JsonObject queued && queued["attachment"] is JsonObject attachment
            && Text(attachment["type"]) == "queued_command" && Text(attachment["commandMode"]) == "prompt")
            return Said(attachment["prompt"]) is { } prompt ? new("user", prompt, null, false) : Other;
        if (node is not JsonObject entry) return Other;
        var type = Text(entry["type"]);
        // Only the conversation's own lines say where the turn is; the agent writes its bookkeeping, such as requests, queue
        // operations and the session's title and mode, beside the turn at any time, also while its Stop hooks run.
        if (type is not ("user" or "assistant" or "system" or "attachment")) return Other with { After = Says.Nothing };
        if (type == "attachment")
            return Other with { After = entry["attachment"] is JsonObject hook && Text(hook["hookEvent"]) == "Stop" && Text(hook["type"]) == "hook_blocking_error" ? Says.Blocked : Says.Nothing };
        if (type == "system") return Other with { After = Text(entry["subtype"]) == "stop_hook_summary" && Blocks(entry) ? Says.Blocked : Says.Ended };
        if (entry["message"] is not JsonObject message) return Other;
        var content = message["content"];
        var meta = entry["isMeta"] is JsonValue flag && flag.GetValueKind() == JsonValueKind.True;
        // A meta user line is the agent's own note, such as a Stop hook's feedback, and is no message of the owner.
        if (type == "user" && meta) return Other with { After = Says.Nothing };
        if (type == "user" && Text(message["role"]) == "user")
        {
            // Tool results come back as user lines too, but their content is no text.
            if (Said(content) is { } said) return new("user", said, null, false);
            if (content is JsonArray results && Denials(results) is { Count: > 0 } denied) return new("denied", "", null, false, Denied: denied);
            return Other;
        }
        if (type == "assistant")
        {
            var said = content is JsonArray blocks ? string.Concat(blocks.Where(b => Text(b?["type"]) == "text").Select(b => Text(b?["text"]) ?? "")) : "";
            // A reply that asks for a tool goes on; any other stop reason ends the turn.
            var stop = Text(message["stop_reason"]);
            return new("assistant", said, Text(message["id"]), stop is not null && stop != "tool_use", Told: content is JsonArray calls ? Told(calls) : null);
        }
        return Other;
    }

    /// <summary>Whether a Stop hooks' summary shows a hook blocked the stop, so the turn goes on: feedback in hookErrors from a
    /// hook that did not fail, and no hook that stopped the agent altogether.</summary>
    static bool Blocks(JsonObject summary)
    {
        if (summary["preventedContinuation"] is JsonValue prevented && prevented.GetValueKind() == JsonValueKind.True) return false;
        var failed = (summary["failedHookErrorIndexes"] as JsonArray ?? []).Select(n => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : -1).ToHashSet();
        return summary["hookErrors"] is JsonArray errors && Enumerable.Range(0, errors.Count).Any(i => !failed.Contains(i));
    }

    /// <summary>The owner's text in content: a string, or a list of parts that are all text; null for anything else.</summary>
    static string? Said(JsonNode? content)
    {
        if (Text(content) is { } said) return said;
        if (content is JsonArray parts && parts.Count > 0 && parts.All(p => Text(p?["type"]) == "text"))
            return string.Join("\n", parts.Select(p => Text(p?["text"]) ?? ""));
        return null;
    }

    /// <summary>The lead a guard's refusal began with in a tool result, which a transcript of a consumer the guard ran under may hold.</summary>
    const string DenyLead = "nst guard: ";

    /// <summary>The guard's reason in each error tool result among blocks, from its lead on, dropping what the agent program wrapped before it.</summary>
    static List<string> Denials(JsonArray blocks)
    {
        var reasons = new List<string>();
        foreach (var block in blocks)
        {
            if (block is null || Text(block["type"]) != "tool_result" || block["is_error"] is not JsonValue error || error.GetValueKind() != JsonValueKind.True) continue;
            var said = block["content"] is JsonArray parts
                ? string.Join("\n", parts.Where(p => Text(p?["type"]) == "text").Select(p => Text(p?["text"]) ?? ""))
                : Text(block["content"]) ?? "";
            var at = said.IndexOf(DenyLead, StringComparison.Ordinal);
            if (at >= 0) reasons.Add(said[at..].TrimEnd());
        }
        return reasons;
    }

    /// <summary>The line a tell to the producer among blocks carries, or null when none of them is one.</summary>
    static string? Told(JsonArray blocks) =>
        blocks.Where(b => Text(b?["type"]) == "tool_use" && Text(b?["name"]) == "tell" && b?["input"]?["args"] is JsonArray { Count: 2 } args && Text(args[0]) == AgentPanes.ProducerTab)
            .Select(b => Text(b!["input"]!["args"]![1])).LastOrDefault();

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

    public string? Session => id;

    public bool Running() => Call(herdr, session, () =>
    {
        var tab = herdr.Tabs(session).FirstOrDefault(t => t.Label == label).Tab;
        var agent = tab is null ? null : herdr.Agents(session).Where(a => a.Tab == tab).Select(a => a.Pane).FirstOrDefault();
        pane = agent;
        if (agent is null) return false;
        // The agent's process names its session; until it has written that record, it cannot be followed and counts as not running.
        // On Windows Herdr lists only one program in the foreground: the shell, so the agent is looked for among the programs below
        // it too, or the engine nst agent runs, so it is looked for among the programs above that too.
        var foreground = herdr.Foreground(session, agent);
        var found = foreground.Select(files.Session).FirstOrDefault(s => s is not null);
        if (found is null && OperatingSystem.IsWindows()) found = Below(foreground);
        if (found is null) return false;
        if (found != id) { id = found; transcript = null; }
        return true;
    });

    /// <summary>The session the first program below the foreground pids names, or else the first above them, read from one snapshot
    /// of every process.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    string? Below(IReadOnlyList<long> foreground)
    {
        var snapshot = ShellChildren.Snapshot();
        return foreground.SelectMany(p => ShellChildren.Below(snapshot, p, ShellChildren.Born))
            .Concat(foreground.SelectMany(p => ShellChildren.Above(snapshot, p, ShellChildren.Born)))
            .Select(files.Session).FirstOrDefault(s => s is not null);
    }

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

/// <summary>The consumer tabs of the running agents' session, reached through Herdr; each opens as nst consumer opens one, running
/// program, nst agent consumer, or, for a consumer that only researches, researchProgram, nst agent research.</summary>
/// <remarks>Open waits up to startMs for the agent to run and name its session, so the task is not sent to a pane still starting it.</remarks>
public sealed class HerdrConsumerTabs(Herdr herdr, string session, IReadOnlyList<string> program, IReadOnlyList<string> researchProgram, AgentFiles files, int startMs)
    : IConsumerTabs
{
    /// <summary>The link of each tab found or opened, kept so its transcript is not read again from its start.</summary>
    readonly Dictionary<string, HerdrAgent> links = [];

    public IConsumerLink Open(string folder, string label, bool research)
    {
        links.Remove(label);
        var panes = new AgentPanes(herdr);
        HerdrAgent.Call(herdr, session, () => panes.Consumer(research ? researchProgram : program, session, folder, label));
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
