using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The machine file as nst install and nst up find it: the keys nst can know written in, a line to add for each key only
/// the owner knows, and which machine file a running agents' session was started with.</summary>
public static class MachineSetup
{
    /// <summary>The agent program whose files and arguments nst knows: Claude Code.</summary>
    const string KnownAgent = "claude";

    /// <summary>What nst knows of the Claude Code agent program: the folder where it writes one record per running agent, the folder
    /// whose subfolders hold each session's transcript, and the arguments that make it read a hooks file.</summary>
    /// <remarks>nst chat needs the two folders, and the handoff nst order feeds opens a consumer only with GuardArguments.</remarks>
    public static readonly IReadOnlyList<(string Key, IReadOnlyList<string> Value)> Known =
    [
        ("AgentSessionFolder", ["~/.claude/sessions"]),
        ("AgentTranscriptFolder", ["~/.claude/projects"]),
        ("GuardArguments", ["--settings", "{hooks}"]),
    ];

    /// <summary>The keys only the owner knows, each with the line that adds it: the agent program and the arguments the agents run
    /// with, the repositories no consumer may delete, the AI credit lines a commit may not carry, and the folders nst may work in.</summary>
    static readonly IReadOnlyList<(string Key, string Line)> Owned =
    [
        ("AgentProgram", "\"AgentProgram\": [\"claude\", \"<each argument the agents run with>\"]"),
        ("ProtectedRepos", "\"ProtectedRepos\": [\"<the full path of each repository no consumer may delete>\"]"),
        ("AiCredit", "\"AiCredit\": [\"<a pattern each AI credit line in a commit message matches>\"]"),
        (WorkRoots.Key, $"\"{WorkRoots.Key}\": [\"<folder>\", \"<another folder>\"]"),
    ];

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Writes into the machine file at file each known key it lacks, keeping every key it has, and prints what it wrote;
    /// returns false after printing the line to add for each key only the owner knows that it lacks.</summary>
    /// <remarks>A missing or blank file is taken as an empty one. A file nst cannot read is refused, naming it, and left as it is. The
    /// known keys are those of the agent program nst knows, so with another AgentProgram they too are lines to add.</remarks>
    public static bool Complete(string file, TextWriter output)
    {
        var blank = !File.Exists(file) || File.ReadAllText(file).Trim().Length == 0;
        var machine = blank ? new Dictionary<string, IReadOnlyList<string>>() : Settings.Machine(file);
        var known = !machine.TryGetValue("AgentProgram", out var program) || program.Count == 0
            || Path.GetFileNameWithoutExtension(program[0].Replace('\\', '/')).Equals(KnownAgent, StringComparison.OrdinalIgnoreCase);
        var lines = new List<string>();
        var added = new List<(string Key, IReadOnlyList<string> Value)>();
        foreach (var (key, value) in Known.Where(k => !machine.ContainsKey(k.Key)))
            if (known) added.Add((key, value));
            else lines.Add($"\"{key}\": [\"<what {program![0]} takes for it>\"]");
        lines.AddRange(Owned.Where(o => !machine.TryGetValue(o.Key, out var v) || v.Count == 0).Select(o => o.Line));
        if (added.Count > 0)
        {
            var root = blank ? new JsonObject() : (JsonObject)Settings.Json(File.ReadAllText(file))!;
            foreach (var (key, value) in added) root[key] = new JsonArray([.. value.Select(v => JsonValue.Create(v))]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var next = $"{file}.{Guid.NewGuid():N}.partial";
            File.WriteAllText(next, root.ToJsonString(Indented) + "\n");
            File.Move(next, file, overwrite: true);
            output.WriteLine($"nst: wrote {string.Join(", ", added.Select(a => a.Key))} into this machine's file ({file})");
        }
        if (lines.Count == 0) return true;
        output.WriteLine($"nst: this machine's file ({file}) lacks what only you know; add each of these lines to its object, then run this again:");
        foreach (var line in lines) output.WriteLine("  " + line);
        return false;
    }

    /// <summary>The file beside the machine file that records the SHA-256 of the machine file the agents' session name was started with.</summary>
    public static string StampOf(string machineFile, string name) => Path.Combine(Path.GetDirectoryName(machineFile)!, name + ".machine.sha256");

    /// <summary>Records that the agents' session whose stamp file is stamp was started with the machine file as it is now.</summary>
    public static void Record(string machineFile, string stamp) => File.WriteAllText(stamp, Sha(machineFile) + "\n");

    /// <summary>The line that says every pane of the running session name must restart, when it was started with a machine file other
    /// than the one at machineFile now, or before nst recorded which; null when it was started with this one.</summary>
    /// <remarks>Each pane reads the machine file when it starts, so a changed one reaches a pane only when the pane starts again.</remarks>
    public static string? Older(string machineFile, string stamp, string name, string herdrExe)
    {
        var recorded = File.Exists(stamp) ? File.ReadAllText(stamp).Trim() : null;
        if (recorded == Sha(machineFile)) return null;
        var why = recorded is null ? "was started before nst recorded which machine file it read" : "was started with an older machine file";
        return $"nst: the agents' session {name} {why}, not {machineFile} as it is now; every pane must restart to read it: stop the session with {herdrExe} --session {name} session stop {name}, then run nst up again";
    }

    static string Sha(string file) => Convert.ToHexStringLower(File.Exists(file) ? SHA256.HashData(File.ReadAllBytes(file)) : SHA256.HashData([]));
}
