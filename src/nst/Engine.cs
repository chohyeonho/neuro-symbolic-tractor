using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The model nst drives: it takes one message and gives back the model's reply, keeping the conversation between calls.</summary>
/// <remarks>The one seam between public nst and any model: nst owns the loop, the tools and their permission; an engine only answers.</remarks>
public interface IEngine : IDisposable
{
    /// <summary>Sends text as the next user message and returns the model's whole reply to it.</summary>
    string Turn(string text);

    /// <summary>Sends text with pictures as the next user message, the pictures after the text; an engine that takes no
    /// picture refuses one with an InvalidOperationException.</summary>
    string Turn(string text, IReadOnlyList<Picture> pictures) =>
        pictures.Count == 0 ? Turn(text) : throw new InvalidOperationException("this engine takes no pictures");

    /// <summary>Whether the engine can still answer; one that ended cannot.</summary>
    bool Alive => true;
}

/// <summary>A picture for the model to see: its media type, such as image/png, and its bytes.</summary>
public sealed record Picture(string MediaType, byte[] Bytes);

/// <summary>Starts an engine for a session: the main session and every worker get one of their own, with the same tools.</summary>
public delegate IEngine EngineStarter(string folder);

/// <summary>Claude Code as the engine: one long-lived claude -p over stream-json per conversation, started with no tools of its own,
/// so every tool the model has is nst's.</summary>
/// <remarks>The machine file's AgentProgram names claude and may add the model flags in Kept; any other flag is dropped, so the
/// machine file cannot give claude back a tool, a permission mode or settings. The conversation is claude's own session, under
/// the id nst gives it, so a session resumed goes on in claude itself and nst replays nothing.</remarks>
public sealed class ClaudeEngine : IEngine
{
    /// <summary>Flags claude always gets: stream-json both ways, no built-in tools, and none of this machine's settings, MCP
    /// servers or slash commands. nst's system prompt replaces claude's own.</summary>
    static readonly string[] Fixed =
    [
        "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
        "--tools", "", "--setting-sources", "", "--strict-mcp-config", "--disable-slash-commands",
    ];

    /// <summary>Flags passed on from AgentProgram, one value each: the model and its thinking depth only.</summary>
    static readonly string[] Kept = ["--model", "--effort", "--fallback-model"];

    /// <summary>The variables claude always gets, so a session gets its memory only from nst (its principles, theory, recall and
    /// hippocampus): Claude Code's auto memory, which would load a project's pile of past cases into every session, is off.</summary>
    /// <remarks>skim starts claude with the same variables by asking nst engine-env for them, so the switch lives here alone.</remarks>
    public static readonly IReadOnlyDictionary<string, string> Variables = new Dictionary<string, string>
    {
        ["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1",
    };

    [NstAction("engine-env", "print, one NAME=VALUE per line, the environment variables nst sets for every Claude Code it starts, such as the one that turns Claude Code's auto memory off, so another program that starts Claude Code, such as skim, sets the same ones by asking nst instead of keeping a copy", 3)]
    public static int EngineEnv(TextWriter output)
    {
        foreach (var (name, value) in Variables) output.WriteLine($"{name}={value}");
        return 0;
    }

    [NstAction("memory-off", "turn Claude Code's auto memory off for every Claude Code session started in folder, such as one Orca starts there, by merging the variables engine-env prints into the env of folder's .claude/settings.local.json, keeping every other setting the file holds; makes the file when it has none", 3)]
    public static int MemoryOff(TextWriter output, string folder)
    {
        var full = Path.GetFullPath(folder);
        if (!Directory.Exists(full)) { output.WriteLine($"nst: {full} is not a folder"); return 1; }
        var file = Path.Combine(full, ".claude", "settings.local.json");
        var settings = File.Exists(file) ? Settings.Json(File.ReadAllText(file)) as JsonObject : [];
        if (settings is null) { output.WriteLine($"nst: {file} is not a JSON object; nothing was written"); return 1; }
        if (settings["env"] is { } named && named is not JsonObject) { output.WriteLine($"nst: env in {file} is not an object; nothing was written"); return 1; }
        var env = settings["env"] as JsonObject ?? [];
        settings["env"] = env;
        foreach (var (name, value) in Variables) env[name] = value;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, settings.ToJsonString(new() { WriteIndented = true }) + "\n", new UTF8Encoding(false));
        output.WriteLine($"nst merged into {file}:");
        foreach (var (name, value) in Variables) output.WriteLine($"  env {name}={value}");
        return 0;
    }

    readonly Process process;
    readonly StringBuilder errors = new();

    /// <summary>The claude session this engine talks in.</summary>
    public string Session { get; }

    public bool Alive => !process.HasExited;

    /// <summary>The earlier lines that go with the first message, for a session claude does not hold; null once sent or when none.</summary>
    string? carried;

    /// <summary>Starts claude, as program names it, in folder with system as its system prompt, in the session given; a session claude
    /// already holds goes on with its earlier lines, and any other id starts a new session under that id, which gets earlier, the
    /// session's lines as nst kept them, with its first message.</summary>
    public ClaudeEngine(IReadOnlyList<string> program, string folder, string system, string? session = null, string? earlier = null)
    {
        if (program.Count == 0) throw new InvalidOperationException($"nst needs AgentProgram, claude and any model flags, in this machine's file ({Settings.Value("MachineFile")})");
        Session = session is not null && Guid.TryParse(session, out var id) ? id.ToString() : Guid.NewGuid().ToString();
        var holds = Holds(Session);
        // A session claude does not hold, such as one an earlier engine ran, starts blank in claude, so nst's own lines of it go first.
        carried = holds || string.IsNullOrWhiteSpace(earlier) ? null : earlier;
        var args = Command(program, system, Session, holds);
        var start = new ProcessStartInfo(program[0], args)
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var (name, value) in Variables) start.Environment[name] = value;
        try { process = Process.Start(start) ?? throw new InvalidOperationException($"{program[0]} did not start"); }
        catch (Win32Exception e) { throw new InvalidOperationException($"the engine {program[0]} cannot start: {e.Message}", e); }
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) lock (errors) errors.AppendLine(line); };
        process.BeginErrorReadLine();
    }

    /// <summary>claude's arguments after its program: the kept flags, the fixed ones, the session, and nst's system prompt.</summary>
    public static IReadOnlyList<string> Command(IReadOnlyList<string> program, string system, string session, bool resume)
    {
        var kept = new List<string>();
        for (var i = 1; i < program.Count; i++)
        {
            var (flag, value) = program[i].Split('=', 2) is [var f, var v] ? (f, (string?)v) : (program[i], null);
            if (!Kept.Contains(flag, StringComparer.Ordinal)) continue;
            value ??= i + 1 < program.Count ? program[++i] : null;
            if (value is not null) kept.AddRange([flag, value]);
        }
        return [.. kept, .. Fixed, resume ? "--resume" : "--session-id", session, "--system-prompt", system];
    }

    /// <summary>Whether claude holds a session under id: its transcript is in one of claude's project folders.</summary>
    static bool Holds(string id)
    {
        // claude keeps its sessions under CLAUDE_CONFIG_DIR when that is set, else under the home folder's .claude.
        var config = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        var projects = Path.Combine(config, "projects");
        return Directory.Exists(projects) && Directory.EnumerateDirectories(projects).Any(p => File.Exists(Path.Combine(p, id + ".jsonl")));
    }

    public string Turn(string text) => Turn(text, []);

    /// <summary>Sends text, and each picture after it, as one user message, and reads claude's events until the turn's result.</summary>
    public string Turn(string text, IReadOnlyList<Picture> pictures)
    {
        if (carried is not null) (text, carried) = (carried + text, null);
        JsonNode content = pictures.Count == 0 ? JsonValue.Create(text)
            : new JsonArray([new JsonObject { ["type"] = "text", ["text"] = text }, .. pictures.Select(p => (JsonNode)new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = p.MediaType, ["data"] = Convert.ToBase64String(p.Bytes) },
            })]);
        try
        {
            process.StandardInput.WriteLine(new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = content } }.ToJsonString());
            process.StandardInput.Flush();
        }
        catch (IOException e) { throw Stopped(e); }
        // Every text block of the reply, in order: a reply that thinks between its texts comes as several, and the turn's result
        // holds only the last, so a TOOL line or a made-up RESULT in an earlier one would never reach the harness.
        var said = new List<string>();
        while (process.StandardOutput.ReadLine() is { } line)
        {
            JsonObject? e;
            try { e = Settings.Json(line) as JsonObject; }
            catch (JsonException) { continue; }
            if (e is null) continue;
            var type = e["type"]?.GetValueKind() == JsonValueKind.String ? (string?)e["type"] : null;
            if (type == "assistant" && e["message"]?["content"] is JsonArray blocks)
                said.AddRange(blocks.Where(b => b?["type"] is JsonValue t && t.GetValueKind() == JsonValueKind.String && (string?)t == "text" && b["text"] is JsonValue)
                    .Select(b => (string?)b!["text"] ?? ""));
            if (type != "result") continue;
            if (e["is_error"]?.GetValueKind() == JsonValueKind.True) throw new InvalidOperationException($"the engine failed: {(string?)e["result"] ?? (string?)e["subtype"]}");
            return said.Count > 0 ? string.Join("\n", said) : (string?)e["result"] ?? "";
        }
        throw Stopped(null);
    }

    InvalidOperationException Stopped(Exception? inner)
    {
        string said;
        lock (errors) said = errors.ToString().Trim();
        return new($"the engine stopped before it answered{(said.Length > 0 ? ": " + said : "")}", inner);
    }

    public void Dispose()
    {
        try { process.StandardInput.Close(); } catch (IOException) { }
        if (!process.WaitForExit(5000)) process.Kill(entireProcessTree: true);
        process.Dispose();
    }
}
