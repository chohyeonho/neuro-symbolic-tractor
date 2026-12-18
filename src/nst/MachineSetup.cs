using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The machine file as nst install and nst up find it: the keys nst can know written in, a line to add for each key only
/// the owner knows, and which machine file a running agents' session was started with.</summary>
public static class MachineSetup
{
    /// <summary>What nst knows itself: the folder where each nst agent session writes the record naming it, and the folder whose
    /// subfolders hold each session's transcript. nst agent writes both, whatever agent program is its engine.</summary>
    /// <remarks>nst chat and the handoff read the two folders to follow the producer and the consumers.</remarks>
    public static readonly IReadOnlyList<(string Key, IReadOnlyList<string> Value)> Known =
    [
        ("AgentSessionFolder", ["~/.nst/agents/sessions"]),
        ("AgentTranscriptFolder", ["~/.nst/agents/transcripts"]),
        // claude itself is the engine: nst speaks its stream-json, so no program sits between them. The producer, every consumer
        // and worker, and an agent-ask that judges run Opus at high effort, so no work is done twice after a weaker model's slip.
        (AgentKey, ["claude", "--model", "opus", "--effort", "high"]),
        // A consumer or worker that only researches, and an agent-ask that answers without judging, run Sonnet, so the work that
        // changes nothing does not spend Opus; the rule for them names no effort.
        (SonnetKey, ["claude", "--model", "sonnet"]),
    ];

    /// <summary>The key of the engine program the producer, every consumer and worker, and an agent-ask that judges run.</summary>
    public const string AgentKey = "AgentProgram";

    /// <summary>The key of the engine program a consumer or worker that only researches, and an agent-ask that does not judge, run.</summary>
    public const string SonnetKey = "SonnetProgram";

    /// <summary>The engine program of the machine file: SonnetProgram when sonnet, else AgentProgram; null when AgentProgram is missing.</summary>
    /// <remarks>A file without SonnetProgram, as before the first nst up writes it, gives AgentProgram for both, so the work still runs,
    /// on the stronger model. Every engine nst starts takes its program from here, so the choice has one place.</remarks>
    public static IReadOnlyList<string>? Engine(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, bool sonnet)
    {
        if (!machine.TryGetValue(AgentKey, out var agent) || agent.Count == 0) return null;
        return sonnet && machine.TryGetValue(SonnetKey, out var light) && light.Count > 0 ? light : agent;
    }

    /// <summary>The keys only the owner knows, each with the line that adds it; none now, since ProtectedRepos and AiCredit went
    /// with the shell guard and the commit-msg check, and every other key has a default.</summary>
    static readonly IReadOnlyList<(string Key, string Line)> Owned = [];

    /// <summary>The key of the owner's home repository, the one folder every agent starts in and reaches other projects from.</summary>
    public const string HomeKey = "Home";

    /// <summary>The key of the tool repositories: a list of full paths, each a tool repository's own checkout, such as nst's,
    /// C:/Users/robor/.claude. A folder whose repository's main checkout, the git common dir's parent, is one of them, so any
    /// worktree of it too, is a tool repository's: decide, decided, ask, order, say and draft-request keep the decisions that come
    /// from it inner and out of his decision list, since that work is carried out by recommendation without asking him.</summary>
    /// <remarks>Complete, run by nst install and nst up, writes it only when the key is missing: the main checkout of the nst
    /// repository this nst was built from, then ~/.claude (ToolDefault). A key that is there, even an empty list, is the owner's
    /// and never written over, so he changes it by editing it; a test home's machine file gets the same on its first run.</remarks>
    public const string ToolRepositoriesKey = "ToolRepositories";

    /// <summary>What ToolRepositories gets when it is missing: the main checkout, the git common dir's parent, of the nst repository
    /// this nst was built from, found from the NstProject setting the build bakes in, else of cwd (the current folder when null)
    /// when that checkout holds src/nst/nst.csproj, so a game repository such as Home is never taken for nst's; then ~/.claude.
    /// Null when no nst checkout is found, as when the worktree it was built in is gone, so the key stays missing for the next run.</summary>
    public static IReadOnlyList<string>? ToolDefault(string? cwd = null)
    {
        static string? Nst(string folder)
        {
            try
            {
                if (!Directory.Exists(folder) || OrcaPlaces.Checkout(folder) is not { } main) return null;
                return File.Exists(Path.Combine(main, "src", "nst", "nst.csproj")) ? Path.GetFullPath(main) : null;
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { return null; }
        }
        var project = Settings.Find("NstProject") is { Length: > 0 } p ? Path.GetDirectoryName(Path.GetFullPath(p)) : null;
        var nst = (project is null ? null : Nst(project)) ?? Nst(Path.GetFullPath(cwd ?? Environment.CurrentDirectory));
        return nst is null ? null : [nst, "~/.claude"];
    }

    /// <summary>The key of the folder builds and other products go to.</summary>
    public const string OutputKey = "Output";

    /// <summary>The keys nst fills with a default when they are missing, given the home it takes: Home is the folder nst install
    /// or nst up runs in, Output a folder out under Home that git ignores, and WorkRoots, what nst may search and read, Home
    /// alone; each with what its default is.</summary>
    public static IReadOnlyList<(string Key, IReadOnlyList<string> Value, string Why)> Defaults(string home) =>
    [
        (HomeKey, [home], "the folder nst ran in"),
        (OutputKey, [Path.Combine(home, "out")], "a folder out under Home that git ignores"),
        (WorkRoots.Key, [home], "Home alone"),
    ];

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Writes into the machine file at file each known key it lacks, keeping every key it has, and prints what it wrote;
    /// returns false after printing the line to add for each key only the owner knows that it lacks.</summary>
    /// <remarks>A missing or blank file is taken as an empty one. A file nst cannot read is refused, naming it, and left as it is.</remarks>
    public static bool Complete(string file, TextWriter output, string? cwd = null)
    {
        var blank = !File.Exists(file) || File.ReadAllText(file).Trim().Length == 0;
        var machine = blank ? new Dictionary<string, IReadOnlyList<string>>() : Settings.Machine(file);
        var lines = new List<string>();
        var added = new List<(string Key, IReadOnlyList<string> Value)>();
        added.AddRange(Known.Where(k => !machine.ContainsKey(k.Key)));
        // Home first: Output and WorkRoots default to places under the Home the file holds, or the one given now.
        var home = machine.TryGetValue(HomeKey, out var set) && set.Count == 1 ? Settings.Full(set[0]) : Path.GetFullPath(cwd ?? Environment.CurrentDirectory);
        var defaulted = Defaults(home).Where(d => !machine.TryGetValue(d.Key, out var v) || v.Count == 0).ToList();
        // ToolRepositories only when the key is missing: an empty list there is his choice of none, and stays.
        if (!machine.ContainsKey(ToolRepositoriesKey) && ToolDefault(cwd) is { } tools)
            defaulted.Add((ToolRepositoriesKey, tools, "the main checkout of the nst repository this nst was built from, and ~/.claude"));
        added.AddRange(defaulted.Select(d => (d.Key, d.Value)));
        lines.AddRange(Owned.Where(o => !machine.TryGetValue(o.Key, out var v) || v.Count == 0).Select(o => o.Line));
        if (added.Count > 0)
        {
            var root = blank ? new JsonObject() : (JsonObject)Settings.Json(File.ReadAllText(file))!;
            foreach (var (key, value) in added) root[key] = new JsonArray([.. value.Select(v => JsonValue.Create(v))]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var next = $"{file}.{Guid.NewGuid():N}.partial";
            File.WriteAllText(next, root.ToJsonString(Indented) + "\n");
            File.Move(next, file, overwrite: true);
            var known = added.Where(a => !defaulted.Any(d => d.Key == a.Key)).Select(a => a.Key).ToList();
            if (known.Count > 0) output.WriteLine($"nst: wrote {string.Join(", ", known)} into this machine's file ({file})");
            foreach (var (key, value, why) in defaulted)
                output.WriteLine($"nst: set {key} to {string.Join(", ", value)}, {why}; to change it, edit \"{key}\" in {file}");
            if (defaulted.Any(d => d.Key == OutputKey)) Ignored(Path.Combine(home, "out"));
        }
        if (lines.Count == 0) return true;
        output.WriteLine($"nst: this machine's file ({file}) lacks what only you know; add each of these lines to its object, then run this again:");
        foreach (var line in lines) output.WriteLine("  " + line);
        return false;
    }

    /// <summary>Makes folder, with a .gitignore inside that ignores everything in it, so git leaves the products there alone
    /// without a change to any file of the repository around it.</summary>
    static void Ignored(string folder)
    {
        Directory.CreateDirectory(folder);
        var ignore = Path.Combine(folder, ".gitignore");
        if (!File.Exists(ignore)) File.WriteAllText(ignore, "*\n");
    }

    /// <summary>The file beside the machine file that records the SHA-256 of the machine file the agents' session name was started with.</summary>
    public static string StampOf(string machineFile, string name) => Path.Combine(Path.GetDirectoryName(machineFile)!, name + ".machine.sha256");

    /// <summary>Records that the agents' session whose stamp file is stamp was started with the machine file as it is now.</summary>
    public static void Record(string machineFile, string stamp) => File.WriteAllText(stamp, Sha(machineFile) + "\n");

    /// <summary>Whether the running session whose stamp file is stamp was started with a machine file other than the one at machineFile
    /// now, or before nst recorded which: the signal on which nst up starts every pane of it again.</summary>
    /// <remarks>Each pane reads the machine file when it starts, so a changed one reaches a pane only when the pane starts again.</remarks>
    public static bool Older(string machineFile, string stamp) =>
        (File.Exists(stamp) ? File.ReadAllText(stamp).Trim() : null) != Sha(machineFile);

    static string Sha(string file) => Convert.ToHexStringLower(File.Exists(file) ? SHA256.HashData(File.ReadAllBytes(file)) : SHA256.HashData([]));
}
