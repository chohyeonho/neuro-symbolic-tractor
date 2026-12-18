using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

// The sessions of an agents' session in Orca, as he set them (2026-12-18): the producer main, its workers, a consumer main for each
// repository and that main's consumer workers each run as a session of their own in a tab of Orca's left sidebar; a sub runs only
// inside the session that called it. The producer main hands an order only to the consumer main of the order's repository, opening
// that main under the repository's own checkout when it has none; the consumer main splits the order among consumer workers, each in a
// worktree of its own whose tab stands under it, and reports the result up. No session waits on a worker: a worker's answer comes
// later as a line. Everything here is written from Orca's own --help and those five sessions.

/// <summary>Orca's command line as nst calls it: one call, its arguments, and the result object Orca answers with.</summary>
/// <remarks>An InvalidOperationException says the call failed and why, as Orca said it.</remarks>
public interface IOrca
{
    JsonObject Call(params string[] args);
}

/// <summary>Orca's own CLI, orca.exe, run with --json; the machine file's OrcaProgram names it, else the place Orca installs it.</summary>
public sealed class OrcaCli(string exe, int timeoutMs) : IOrca
{
    /// <summary>The machine file's key for the Orca CLI, a list of one full path.</summary>
    public const string ProgramKey = "OrcaProgram";

    /// <summary>Where Orca installs its CLI for this user.</summary>
    public static string Installed => Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Programs\orca\resources\bin\orca.exe");

    public static OrcaCli Of(IReadOnlyDictionary<string, IReadOnlyList<string>> machine) =>
        new(machine.TryGetValue(ProgramKey, out var given) && given.Count == 1 ? Settings.Full(given[0]) : Installed, Settings.Positive("HerdrTimeoutMs"));

    public JsonObject Call(params string[] args)
    {
        var (code, said, error) = Proc.Run(exe, [.. args, "--json"], null, timeoutMs, Encoding.UTF8);
        return Answer(args, code, said, error);
    }

    /// <summary>The result object of an Orca answer, or the failure it names.</summary>
    public static JsonObject Answer(IReadOnlyList<string> args, int code, string said, string error)
    {
        var called = "orca " + string.Join(' ', args.Take(2));
        JsonNode? root;
        try { root = Settings.Json(said); }
        catch (JsonException) { throw new InvalidOperationException($"{called} gave no JSON answer (exit {code}): {ChatWindow.Line((said + error).Trim())}"); }
        if (root is JsonObject o && o["ok"] is JsonValue ok && ok.GetValueKind() == JsonValueKind.True)
            return o["result"] as JsonObject ?? [];
        var why = root?["error"]?["message"] is JsonValue m && m.TryGetValue<string>(out var text) ? text : (said + error).Trim();
        throw new InvalidOperationException($"{called} failed: {ChatWindow.Line(why)}");
    }

    /// <summary>The strings field holds in each object of the array field of result, such as each terminal's handle.</summary>
    public static IEnumerable<JsonObject> Items(JsonObject result, string field) => (result[field] as JsonArray ?? []).OfType<JsonObject>();

    /// <summary>The string at name in o, or empty.</summary>
    public static string Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
}

/// <summary>The window-bound producer main that runs in an Orca tab for the agents' session: its Orca terminal, its chat window and
/// its process, kept beside the session's order journal, so every nst action of the session, a consumer main's tell among them, knows
/// the session runs in Orca and reaches the producer there.</summary>
public sealed record OrcaSeat(string Producer, string Window, int Pid, DateTimeOffset Started)
{
    /// <summary>The variable Orca sets in each terminal it runs, naming that terminal.</summary>
    public const string HandleVariable = "ORCA_TERMINAL_HANDLE";

    /// <summary>Whether this process runs in a terminal Orca opened.</summary>
    public static bool InOrca => Environment.GetEnvironmentVariable(HandleVariable) is { Length: > 0 };

    /// <summary>The seat file of the agents' session.</summary>
    public static string File(string session) => Path.ChangeExtension(OrderJournal.Of(session), ".orca.json");

    /// <summary>The folder a line sent to the producer waits in, one file each, until the producer takes it.</summary>
    public static string Inbox(string session) => Path.ChangeExtension(OrderJournal.Of(session), ".inbox");

    /// <summary>Records this process as the session's producer in the Orca terminal handle, on window.</summary>
    public static OrcaSeat Take(string session, string handle, string window)
    {
        using var me = Process.GetCurrentProcess();
        var seat = new OrcaSeat(handle, window, me.Id, new DateTimeOffset(me.StartTime));
        var file = File(session);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var next = file + ".partial";
        System.IO.File.WriteAllText(next, new JsonObject
        {
            ["producer"] = handle, ["window"] = window, ["pid"] = seat.Pid, ["started"] = seat.Started.ToString("O", CultureInfo.InvariantCulture),
        }.ToJsonString(), new UTF8Encoding(false));
        System.IO.File.Move(next, file, overwrite: true);
        return seat;
    }

    /// <summary>The session's seat while the producer that took it still runs, else null.</summary>
    public static OrcaSeat? Live(string session)
    {
        var file = File(session);
        if (!System.IO.File.Exists(file)) return null;
        try
        {
            if (Settings.Json(System.IO.File.ReadAllText(file)) is not JsonObject o) return null;
            var seat = new OrcaSeat(o["producer"]!.GetValue<string>(), o["window"]!.GetValue<string>(), o["pid"]!.GetValue<int>(),
                DateTimeOffset.ParseExact(o["started"]!.GetValue<string>(), "O", CultureInfo.InvariantCulture));
            return Runs(seat.Pid, seat.Started) ? seat : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or NullReferenceException)
        {
            return null;
        }
    }

    /// <summary>Whether process pid runs and started at started, so a pid Windows gave again is not taken for it.</summary>
    public static bool Runs(int pid, DateTimeOffset? started = null)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            return started is not { } at || Math.Abs((new DateTimeOffset(p.StartTime) - at).TotalSeconds) < 2;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Puts line in the session's inbox for its producer.</summary>
    public static void Post(string session, string line) => Drop(Inbox(session), line);

    /// <summary>Takes every line waiting in the session's inbox for its producer, oldest first.</summary>
    public static IReadOnlyList<string> Taken(string session) => Take(Inbox(session));

    /// <summary>The inbox of one nst agent session, beside its record: the text an Orca tab's agent is handed, whole with its line ends,
    /// which typing into its terminal would lose.</summary>
    public static string Inbox(AgentFiles files, string id) => Path.Combine(files.Sessions, id + ".inbox");

    /// <summary>Puts line in inbox as one file, written beside it and moved in whole.</summary>
    public static void Drop(string inbox, string line)
    {
        Directory.CreateDirectory(inbox);
        var name = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}";
        var next = Path.Combine(inbox, name + ".partial");
        System.IO.File.WriteAllText(next, line, new UTF8Encoding(false));
        System.IO.File.Move(next, Path.Combine(inbox, name + ".line"));
    }

    /// <summary>Every line waiting in inbox, oldest first, left where it is.</summary>
    public static IReadOnlyList<string> Peek(string inbox)
    {
        if (!Directory.Exists(inbox)) return [];
        var lines = new List<string>();
        foreach (var file in Directory.EnumerateFiles(inbox, "*.line").Order(StringComparer.Ordinal))
        {
            try { lines.Add(System.IO.File.ReadAllText(file).ReplaceLineEndings("\n").Trim()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return lines;
    }

    /// <summary>Takes every line waiting in inbox, oldest first, removing each.</summary>
    public static IReadOnlyList<string> Take(string inbox)
    {
        if (!Directory.Exists(inbox)) return [];
        var lines = new List<string>();
        foreach (var file in Directory.EnumerateFiles(inbox, "*.line").Order(StringComparer.Ordinal))
        {
            try
            {
                lines.Add(System.IO.File.ReadAllText(file).ReplaceLineEndings("\n").Trim());
                System.IO.File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return lines;
    }
}

/// <summary>One agent in an Orca tab: an nst agent session whose id nst gave it when it opened the tab, so its transcript and record
/// are found by that id, never by reading its screen.</summary>
public sealed class OrcaAgent(string handle, string id, AgentFiles files) : IConsumerLink
{
    Transcript? transcript;

    /// <summary>The process whose record names the session, once found.</summary>
    int? pid;

    public string Handle => handle;

    public string? Session => id;

    /// <summary>Whether the session's agent process runs: the process whose record in the agent's sessions folder names it.</summary>
    public bool Running()
    {
        if (pid is { } known && OrcaSeat.Runs(known)) return true;
        pid = null;
        if (!Directory.Exists(files.Sessions)) return false;
        foreach (var record in Directory.EnumerateFiles(files.Sessions, "*.json"))
            if (int.TryParse(Path.GetFileNameWithoutExtension(record), NumberStyles.None, CultureInfo.InvariantCulture, out var p)
                && files.Session(p) == id && OrcaSeat.Runs(p)) { pid = p; return true; }
        return false;
    }

    /// <summary>Hands text to the agent through its session's inbox, whole: Orca typing it into the terminal drops its line ends.</summary>
    public void Send(string text)
    {
        if (!Running()) throw new InvalidOperationException($"the agent in Orca terminal {handle} is not running");
        try { OrcaSeat.Drop(OrcaSeat.Inbox(files, id), text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"the agent's inbox took no line: {e.Message}", e); }
    }

    /// <summary>The lines handed to the agent that wait in its session's inbox, not taken yet, as when it stopped before it took them.</summary>
    public IReadOnlyList<string> Waiting() => OrcaSeat.Peek(OrcaSeat.Inbox(files, id));

    public long End() => Current()?.End() ?? 0;

    /// <summary>Whether the agent runs and rests between turns: no line waits in its inbox and its transcript rests, as
    /// Transcript.Resting says; false when it does not run or its transcript is not found, so a caller that ends it only when it
    /// rests refuses then.</summary>
    public bool Resting() => Running() && Waiting().Count == 0 && Current() is { } t && t.Resting();

    public IReadOnlyList<TranscriptEntry> After(long position) => Current()?.After(position) ?? [];

    Transcript? Current()
    {
        if (transcript is null && files.Transcript(id) is { } file) transcript = new(file);
        return transcript;
    }

    /// <summary>The reply that ended the agent's turn on task, or null while it has not.</summary>
    public string? Answer(string task)
    {
        var entries = After(0);
        var at = entries.ToList().FindIndex(e => e.Role == "user" && ChatWindow.Same(e.Text, task));
        return at < 0 ? null : entries.Skip(at + 1).FirstOrDefault(e => e.Role == "assistant" && e.EndsTurn)?.Text;
    }
}

/// <summary>Where an Orca tab goes: the Orca workspace a folder is, as orca worktree list shows it, or its repository's own checkout,
/// which orca repo add gives Orca when it does not know it.</summary>
public static class OrcaPlaces
{
    /// <summary>The repository's own checkout folder is in, or null when folder is in no git repository.</summary>
    public static string? Checkout(string folder)
    {
        var (code, said, _) = Proc.Run("git", ["-C", folder, "rev-parse", "--path-format=absolute", "--git-common-dir"], folder, 30000);
        return code == 0 && said.Trim().Length > 0 ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(said.Trim()))) : null;
    }

    /// <summary>The Orca workspace a tab for folder stands in: folder when Orca lists it as a worktree, else its repository's checkout.</summary>
    public static string Of(IOrca orca, string folder)
    {
        if (Listed(orca).Any(p => Same(p, folder))) return Path.GetFullPath(folder);
        var main = Checkout(folder) ?? throw new InvalidOperationException($"Orca lists no workspace for {folder}, and it is in no git repository");
        Repo(orca, main);
        return main;
    }

    /// <summary>The id Orca knows the repository checked out at main by, adding it to Orca when it is not known.</summary>
    public static string Repo(IOrca orca, string main)
    {
        string? Known() => OrcaCli.Items(orca.Call("repo", "list"), "repos").FirstOrDefault(r => Same(OrcaCli.Text(r, "path"), main)) is { } r ? OrcaCli.Text(r, "id") : null;
        if (Known() is { Length: > 0 } id) return id;
        orca.Call("repo", "add", "--path", Slash(main));
        return Known() is { Length: > 0 } added ? added : throw new InvalidOperationException($"orca repo add ran, but Orca does not list {main}");
    }

    /// <summary>The folders of the worktrees Orca lists.</summary>
    static IEnumerable<string> Listed(IOrca orca) => OrcaCli.Items(orca.Call("worktree", "list"), "worktrees").Select(w => OrcaCli.Text(w, "path")).Where(p => p.Length > 0);

    /// <summary>path as Orca's selectors write it, with forward slashes.</summary>
    public static string Slash(string path) => Path.GetFullPath(path).Replace('\\', '/');

    public static bool Same(string a, string b) =>
        a.Length > 0 && b.Length > 0 && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}

/// <summary>The worktrees of consumer workers: each one Orca makes under its repository, as a child of the repository's own checkout, so
/// its tab stands under the consumer main in Orca's sidebar; Orca removes it once the worker answered and left nothing uncommitted.</summary>
public static class OrcaWorktrees
{
    /// <summary>Makes worktree name of the repository checked out at main, from the commit start, and returns its folder; the terminal
    /// Orca opens in a new worktree by itself is closed, so the worker's tab is its only one.</summary>
    public static string Make(IOrca orca, string main, string name, string start)
    {
        var repo = OrcaPlaces.Repo(orca, main);
        var made = orca.Call("worktree", "create", "--repo", "id:" + repo, "--name", name, "--parent-worktree", "path:" + OrcaPlaces.Slash(main),
            "--base-branch", start, "--setup", "skip");
        var path = made["worktree"] is JsonObject w ? OrcaCli.Text(w, "path") : "";
        if (path.Length == 0) throw new InvalidOperationException($"orca worktree create named no folder for {name}");
        foreach (var t in OrcaCli.Items(orca.Call("terminal", "list"), "terminals").Where(t => OrcaPlaces.Same(OrcaCli.Text(t, "worktreePath"), path)))
        {
            try { orca.Call("terminal", "close", "--terminal", OrcaCli.Text(t, "handle"), "--tab"); }
            catch (InvalidOperationException) { }
        }
        return Path.GetFullPath(path);
    }

    /// <summary>Removes the worktree at folder, keeping its branch; returns null, or why Orca kept it, as when it holds uncommitted work.</summary>
    public static string? Remove(IOrca orca, string folder)
    {
        try { orca.Call("worktree", "rm", "--worktree", "path:" + OrcaPlaces.Slash(folder)); return null; }
        catch (InvalidOperationException e) { return e.Message; }
    }

    /// <summary>The terminals Orca lists in folder, each with its handle and its agentIdentity, empty for an empty shell.</summary>
    public static IReadOnlyList<FolderTerminal> Terminals(IOrca orca, string folder) =>
        [.. OrcaCli.Items(orca.Call("terminal", "list"), "terminals").Where(t => OrcaPlaces.Same(OrcaCli.Text(t, "worktreePath"), folder))
            .Select(t => new FolderTerminal(OrcaCli.Text(t, "handle"), Identity(t["agentIdentity"])))];

    /// <summary>An agentIdentity as text: empty when it is missing, null or an empty string, else its string or its JSON, so an
    /// identity Orca gives as an object still counts as an agent.</summary>
    public static string Identity(JsonNode? node) =>
        node is null ? "" : node is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : node.ToJsonString();

    /// <summary>Closes the empty shell tabs in folder, leaving every tab an agent runs in.</summary>
    public static void CloseShells(IOrca orca, string folder)
    {
        foreach (var t in Terminals(orca, folder).Where(t => t.Agent.Length == 0 && t.Handle.Length > 0))
        {
            try { orca.Call("terminal", "close", "--terminal", t.Handle, "--tab"); }
            catch (InvalidOperationException) { }
        }
    }

    /// <summary>Clears a worker's worktree once its tab closed: the empty shell tabs in it close, and the worktree is removed when
    /// git status --porcelain shows it clean; returns null once removed, else why it was kept, naming each uncommitted file.</summary>
    public static string? Leave(IOrca orca, string folder)
    {
        // A hidden editor nst started in the worktree holds memory and keeps the worktree from being removed, so it closes first.
        if (OperatingSystem.IsWindows())
        {
            try { UnityActions.CloseIn(TextWriter.Null, folder); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
            // and so do the Unity helper processes it leaves running on the worktree, which hold its files as long as they run.
            try { UnityActions.EndLeftovers(TextWriter.Null, folder); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }
        try { CloseShells(orca, folder); }
        catch (InvalidOperationException) { }
        var (code, said, error) = Proc.Run("git", ["-C", folder, "status", "--porcelain", "--untracked-files=all"], folder, 30000);
        if (code != 0) return $"git status failed: {ChatWindow.Line((said + error).Trim())}";
        var files = said.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        return files.Count > 0 ? "uncommitted " + string.Join(", ", files) : WorktreeClearing.Remove(orca, folder);
    }

    /// <summary>Whether Orca lists folder as one of its worktrees.</summary>
    public static bool Lists(IOrca orca, string folder) =>
        OrcaCli.Items(orca.Call("worktree", "list"), "worktrees").Any(w => OrcaPlaces.Same(OrcaCli.Text(w, "path"), folder));

    /// <summary>The commit folder stands on.</summary>
    public static string Head(string folder)
    {
        var (code, said, error) = Proc.Run("git", ["-C", folder, "rev-parse", "HEAD"], folder, 30000);
        return code == 0 ? said.Trim() : throw new InvalidOperationException($"git rev-parse HEAD failed in {folder}: {error.Trim()}");
    }
}

/// <summary>The tabs one nst process opens in Orca: each a terminal in an Orca workspace the caller names, running nst agent in a role
/// under a session id nst gives it, titled by its label; which terminal holds which label is kept in a file of the tabs' own key, so
/// any nst process of the session finds a tab by its label.</summary>
public sealed class OrcaTabs(IOrca orca, string key, Func<string, string, IReadOnlyList<string>> program, AgentFiles files, int startMs) : IConsumerTabs
{
    /// <summary>The variables a tab's line sets first: the test home, when one is given, so the tab's agent is of the same session.</summary>
    static string Prefix() => Environment.GetEnvironmentVariable(Settings.TestHomeVariable) is { Length: > 0 } test
        ? $"Set-Item env:{Settings.TestHomeVariable} '{test.Replace("'", "''", StringComparison.Ordinal)}'; "
        : "";

    /// <summary>The tab file of key: each label with its Orca terminal and its nst agent session.</summary>
    public static string Places(string key) => Path.ChangeExtension(OrderJournal.Of(key), ".orca-tabs.json");

    /// <summary>The program a tab of role runs, given its new session id: the installed nst agent with that role and id.</summary>
    public static Func<string, string, IReadOnlyList<string>> Program(IReadOnlyDictionary<string, IReadOnlyList<string>> machine) => (role, id) =>
    {
        if (MachineSetup.Engine(machine, sonnet: false) is null) throw new InvalidOperationException($"nst needs AgentProgram in this machine's file ({Settings.Value("MachineFile")})");
        return NstInstall.Installed() is { } installed ? [installed, "agent", role, id] : AgentPanes.NstProgram("agent", role, id);
    };

    /// <summary>Opens a consumer tab labelled label for folder, in the Orca workspace folder stands in.</summary>
    public IConsumerLink Open(string folder, string label, bool research) =>
        Start(OrcaPlaces.Of(orca, folder), label, research ? AgentPanes.ResearchRole : AgentPanes.ConsumerTab, Guid.NewGuid().ToString());

    /// <summary>Opens the tab labelled label in place, an Orca workspace, running role on session id, a new one or one to resume, and
    /// waits until its agent runs; the line moves to place first.</summary>
    public OrcaAgent Start(string place, string label, string role, string id, int? waitMs = null)
    {
        if (!Directory.Exists(place)) throw new InvalidOperationException($"no tab opened: {place} is not a folder");
        if (label.Length is 0 or > AgentPanes.LabelMax || label.Any(char.IsControl))
            throw new InvalidOperationException($"no tab opened: a tab label is 1 to {AgentPanes.LabelMax} characters with no control character");
        if (Find(label) is not null) throw new InvalidOperationException($"no tab opened: a tab labelled {label} is open already");
        var line = Prefix() + AgentPanes.Line("powershell", program(role, id), place);
        var created = orca.Call("terminal", "create", "--worktree", "path:" + OrcaPlaces.Slash(place), "--title", label, "--command", line, "--shell", "powershell.exe");
        var handle = created["terminal"] is JsonObject t ? OrcaCli.Text(t, "handle") : "";
        if (handle.Length == 0) throw new InvalidOperationException($"no tab opened: orca terminal create named no terminal for {label}");
        Keep(label, handle, id);
        var agent = new OrcaAgent(handle, id, files);
        try { Wait.For(_ => agent.Running(), waitMs ?? startMs, $"no tab opened: the agent in the {label} tab did not start and name its session"); }
        catch (InvalidOperationException) { Close(label); throw; }
        Title(handle, label);
        return agent;
    }

    /// <summary>Starts again the agent of the tab labelled label, whose process ended, within waitMs: when the tab still stands, the
    /// line that starts role on the tab's session, resuming it with its earlier lines as consumer-reopen does, is typed at the shell
    /// prompt the tab fell back to; when the tab is gone, a new tab opens in place on that session, or on a new one when none is kept.
    /// Returns the running agent and whether it runs in the same tab; an agent not running within waitMs throws.</summary>
    public (OrcaAgent Agent, bool SameTab) Revive(string place, string label, string role, int waitMs, string? session = null)
    {
        var kept = Kept().FirstOrDefault(p => p.Label == label);
        // A session given, as consumer-reopen gives the order's, wins over the one the tab file keeps.
        var id = session is { Length: > 0 } ? session : kept is { Session.Length: > 0 } ? kept.Session : Guid.NewGuid().ToString();
        if (kept is { Handle.Length: > 0 } && Live().ContainsKey(kept.Handle))
        {
            var line = Prefix() + AgentPanes.Line("powershell", program(role, id), place);
            orca.Call("terminal", "send", "--terminal", kept.Handle, "--text", line, "--enter");
            if (id != kept.Session) Keep(label, kept.Handle, id);
            var agent = new OrcaAgent(kept.Handle, id, files);
            Wait.For(_ => agent.Running(), waitMs, $"nst typed the line that starts {label}'s agent again into its tab, but it did not run within {waitMs} ms");
            Title(kept.Handle, label);
            return (agent, true);
        }
        if (kept is not null) Drop(label);
        return (Start(place, label, role, id, waitMs), false);
    }

    public IConsumerLink? Find(string label)
    {
        if (Kept().FirstOrDefault(p => p.Label == label) is not { Handle.Length: > 0 } place) return null;
        if (!Live().TryGetValue(place.Handle, out var title)) { Drop(label); return null; }
        // Orca titles a tab claude once it sees the claude inside start; looking at a tab puts its label back.
        if (title != label) Title(place.Handle, label);
        return new OrcaAgent(place.Handle, place.Session, files);
    }

    /// <summary>Whether Orca sees an agent in the tab labelled label itself: its terminal, as orca terminal list shows it, names an
    /// agentIdentity. A session whose agent runs only in another tab leaves this false, so a reopen never takes that for its own.</summary>
    public bool AgentIn(string label)
    {
        if (Kept().FirstOrDefault(p => p.Label == label) is not { Handle.Length: > 0 } place) return false;
        var tab = OrcaCli.Items(orca.Call("terminal", "list"), "terminals").FirstOrDefault(t => OrcaCli.Text(t, "handle") == place.Handle);
        return tab?["agentIdentity"] switch
        {
            null => false,
            JsonValue v => !v.TryGetValue<string>(out var s) || s.Trim().Length > 0,
            JsonObject o => o.Count > 0,
            _ => true,
        };
    }

    public void Close(string label)
    {
        foreach (var place in Kept().Where(p => p.Label == label))
        {
            try { orca.Call("terminal", "close", "--terminal", place.Handle, "--tab"); }
            catch (InvalidOperationException) when (!Live().ContainsKey(place.Handle)) { }
        }
        Drop(label);
    }

    /// <summary>The labels of the tabs still open whose agent runs on nst agent session id, all but except, so a reopen closes any
    /// other tab on the same session first: two processes on one session break its transcript.</summary>
    public IReadOnlyList<string> On(string id, string except)
    {
        var live = Live();
        return [.. Kept().Where(p => p.Label != except && p.Session == id && live.ContainsKey(p.Handle)).Select(p => p.Label).Distinct()];
    }

    public IReadOnlyList<FolderTerminal> Terminals(string folder) => OrcaWorktrees.Terminals(orca, folder);

    public void CloseTerminal(string handle)
    {
        try { orca.Call("terminal", "close", "--terminal", handle, "--tab"); }
        catch (InvalidOperationException) when (!Live().ContainsKey(handle)) { }
    }

    public bool ListsWorktree(string folder) => OrcaWorktrees.Lists(orca, folder);

    public string? RemoveWorktree(string folder) => OrcaWorktrees.Remove(orca, folder);

    /// <summary>The last lines the tab labelled label shows, read from Orca, or null when no such tab is open.</summary>
    public string? Screen(string label)
    {
        if (Find(label) is not OrcaAgent agent) return null;
        var read = orca.Call("terminal", "read", "--terminal", agent.Handle, "--limit", "400");
        return read["terminal"]?["tail"] is JsonArray tail ? string.Join("\n", tail.Select(t => t is JsonValue v && v.TryGetValue<string>(out var s) ? s : "")) : "";
    }

    void Title(string handle, string label)
    {
        try { orca.Call("terminal", "rename", "--terminal", handle, "--title", label); }
        catch (InvalidOperationException) { }
    }

    /// <summary>The terminals Orca holds now, each handle with its tab's title.</summary>
    Dictionary<string, string> Live() =>
        OrcaCli.Items(orca.Call("terminal", "list"), "terminals").Where(t => OrcaCli.Text(t, "handle").Length > 0)
            .ToDictionary(t => OrcaCli.Text(t, "handle"), t => OrcaCli.Text(t, "title"));

    /// <summary>One kept tab: its label, its Orca terminal and its nst agent session.</summary>
    public sealed record Place(string Label, string Handle, string Session);

    readonly Lock gate = new();

    IReadOnlyList<Place> Kept()
    {
        var file = Places(key);
        lock (gate)
        {
            if (!System.IO.File.Exists(file)) return [];
            try
            {
                return Settings.Json(System.IO.File.ReadAllText(file)) is JsonObject o
                    ? [.. o.Select(p => new Place(p.Key, p.Value?["handle"]?.GetValue<string>() ?? "", p.Value?["session"]?.GetValue<string>() ?? ""))]
                    : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return []; }
        }
    }

    void Keep(string label, string handle, string id) => Save(kept => [.. kept.Where(p => p.Label != label), new(label, handle, id)]);

    void Drop(string label) => Save(kept => [.. kept.Where(p => p.Label != label)]);

    void Save(Func<IReadOnlyList<Place>, IReadOnlyList<Place>> change)
    {
        lock (gate)
        {
            var places = change(Kept());
            var file = Places(key);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var o = new JsonObject();
            foreach (var p in places) o[p.Label] = new JsonObject { ["handle"] = p.Handle, ["session"] = p.Session };
            var next = $"{file}.{Guid.NewGuid():N}.partial";
            System.IO.File.WriteAllText(next, o.ToJsonString(), new UTF8Encoding(false));
            System.IO.File.Move(next, file, overwrite: true);
        }
    }
}

/// <summary>Workers in Orca tabs of their own: the producer main's, in the workspace of the folder it names, and a consumer main's, each
/// in a new worktree of the repository. A worker call opens the tab, hands it the task and returns at once, so the caller answers above
/// it; the answer the worker's turn ends with comes to the caller later as a line headed nst:, and the tab closes then.</summary>
public static class OrcaWorkers
{
    static int count;

    /// <summary>The label of the next worker tab: whose worker it is, the time and a count, so two at once never share one.</summary>
    public static string Label(string who) => $"{who}-{DateTime.Now:HHmmss}-{Interlocked.Increment(ref count)}";

    /// <summary>A producer main's worker: a tab in the Orca workspace folder stands in.</summary>
    public static string Producers(IOrca orca, OrcaTabs tabs, string folder, string task, bool research, int resultMs, Action<string> deliver, string session) =>
        Run(tabs, OrcaPlaces.Of(orca, folder), Label("producer-worker"), task, research, resultMs, deliver, null, session, OrcaWorkerRecords.ProducerParent, null);

    /// <summary>A consumer main's worker: a new worktree of folder's repository from the commit folder stands on, a child of the
    /// repository's own checkout, with the worker's tab in it; once the worker answered and its tab closed, the empty shell tabs in the
    /// worktree close and the worktree is removed when git status shows it clean, else kept with its uncommitted files named.</summary>
    /// <remarks>order is the order the main works on when it hires the worker, 0 when none is known, kept with the worker so the order's
    /// cancel or end ends it.</remarks>
    public static string Consumers(IOrca orca, OrcaTabs tabs, string folder, string task, bool research, int resultMs, Action<string> deliver, string session, string parent, long order = 0)
    {
        var main = OrcaPlaces.Checkout(folder) ?? throw new InvalidOperationException($"{folder} is in no git repository, so no worktree can be made for its worker");
        var label = Label(OrcaWorkerRecords.WorkerLead[..^1]);
        // The commit is the one folder stands on when the worker is asked for.
        var start = OrcaWorktrees.Head(folder);
        // Every worker starts at once, a Unity repository's too, since a worker starts no Unity editor: its checks run on the
        // repository's resident check editor in turn (order 225). What the worker queue of an nst from before left is cleared first.
        WorkerGate.Flush();
        {
            // An earlier worker of the same order that left its worktree with uncommitted files, or a worker worktree the main named
            // that no tab works in, is worked in again instead of a new one, so no worktree stays behind without a tab.
            var again = WorkerOrder.Reusable(orca, session, order, folder);
            var tree = again ?? OrcaWorktrees.Make(orca, main, label, start);
            if (again is not null) WorkerOrder.Forget(session, again);
            string told;
            if (again is not null)
            {
                var left = WorkerOrder.Status(again) ?? [];
                var head = OrcaWorktrees.Head(again);
                told = "Uncommitted files the earlier worker left in this worktree:\n" + (left.Count == 0 ? "none\n" : string.Concat(left.Select(e => $"- {e.Code.Trim()} {e.Path}\n")))
                    + $"\nYour folder is {tree}, the worktree an earlier worker{(order > 0 ? $" of order {order}" : "")} left, at {head[..Math.Min(7, head.Length)]} of {main}, worked in again for this task: carry on from those files. "
                    + "Commit and push what you change there before you answer, since the worktree is removed after your answer; your answer goes to the consumer main that handed you this task.\n\n" + task;
            }
            else told = $"Your folder is {tree}, a worktree of its own made for this task from {start[..Math.Min(7, start.Length)]} of {main}. "
                + "Commit and push what you change there before you answer, since the worktree is removed after your answer; your answer goes to the consumer main that handed you this task.\n\n" + task;
            string? Cleared()
            {
                // A worktree kept with uncommitted files is noted with its order, so the order's next worker works there and the
                // order's end clears it.
                var why = OrcaWorktrees.Leave(orca, tree);
                if (why is not null && order > 0)
                {
                    WorkerOrder.Keep(session, order, tree);
                    why += $"; the next worker of order {order} works there, and it is cleared when that order ends";
                }
                return why;
            }
            try { return Run(tabs, tree, label, told, research, resultMs, deliver, Cleared, session, parent, tree, order); }
            catch (InvalidOperationException)
            {
                if (again is null) OrcaWorktrees.Remove(orca, tree);
                else WorkerOrder.Keep(session, order, tree);
                throw;
            }
        }
    }

    /// <summary>Opens the worker tab label in place, hands it task, and returns what the caller's worker call answers; after the answer,
    /// or the reason none came within resultMs, the tab closes, after runs, and deliver gets the line. A record of the run, kept under
    /// session for parent, the label of the main that hires it, is written before the tab opens and dropped once the line is delivered,
    /// so a sweep delivers the line and clears the tab when this process ends first.</summary>
    static string Run(OrcaTabs tabs, string place, string label, string task, bool research, int resultMs, Action<string> deliver, Func<string?>? after,
        string session, string parent, string? tree, long order = 0)
    {
        var id = Guid.NewGuid().ToString();
        var record = OrcaWorkerRecords.New(label, id, tree, task, parent, order);
        var kept = OrcaWorkerRecords.Put(session, record);
        OrcaAgent agent;
        try { agent = tabs.Start(place, label, research ? AgentPanes.ResearchWorkerRole : AgentPanes.WorkerRole, id); }
        catch { OrcaWorkerRecords.Drop(session, label); throw; }
        if (kept) kept = OrcaWorkerRecords.Put(session, record with { Handle = agent.Handle });
        try { agent.Send(task); }
        catch { tabs.Close(label); OrcaWorkerRecords.Drop(session, label); throw; }
        new Thread(() =>
        {
            string line;
            try
            {
                string? answer = null;
                Wait.For(_ => (answer = agent.Answer(task)) is not null || !agent.Running(), resultMs, $"the worker in the {label} tab gave no answer", 500);
                line = OrcaWorkerRecords.Line(label, task, answer);
            }
            catch (Exception e) { line = $"nst: the worker in the {label} tab gave no answer to its task ({e.Message}):\n{task}"; }
            // A sweep that took the record first delivers the line and clears the tab itself.
            // One worker-stop stopped is closed as delivered and left; one it stopped with no tab of the parent to tell has its line here.
            if (kept)
            {
                var (took, stopped) = OrcaWorkerRecords.TakeToDeliver(session, label);
                if (!took) return;
                if (stopped is not null)
                {
                    deliver(stopped);
                    OrcaWorkerRecords.Done(session, label);
                    return;
                }
            }
            // The tab closes once the worker answered even while its claude still runs: its nst agent and the claude under it end first.
            try { OrcaWorkerRecords.EndAgent(id); } catch (Exception) { }
            try { tabs.Close(label); } catch (Exception) { }
            try { if (after?.Invoke() is { } left) line += $"\n\nIts worktree {place} was kept: {left}"; } catch (Exception) { }
            deliver(line);
            if (kept) OrcaWorkerRecords.Done(session, label);
        }) { IsBackground = true, Name = label }.Start();
        return $"nst opened the worker in the Orca tab {label} in {place} and handed it the task; it works there while your turn goes on. "
            + "Its answer comes to you as a line of nst's once its turn ends, so do not wait for it: end this turn and answer now.";
    }
}

/// <summary>The producer main's side of the sessions in Orca: each journaled order goes to the consumer main of the order's repository,
/// opened under the repository's own checkout when none is up, and the order is done when that main tells the producer the order's
/// result document.</summary>
public sealed class OrcaChain(IOrca orca, OrcaTabs tabs, OrderJournal journal, Action<string> tell, int tries, Func<IReadOnlyList<string>>? sweep = null, string? session = null)
{
    /// <summary>When the worker records were last swept.</summary>
    DateTime swept = DateTime.MinValue;

    /// <summary>The start of every consumer main's label; the rest is its repository's folder name.</summary>
    public const string MainLead = "consumer-main-";

    /// <summary>The label of the consumer main of the repository checked out at main.</summary>
    public static string MainLabel(string main)
    {
        var name = new string(Path.GetFileName(Path.TrimEndingDirectorySeparator(main)).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray());
        var label = MainLead + name;
        return label.Length <= AgentPanes.LabelMax ? label : label[..AgentPanes.LabelMax];
    }

    /// <summary>Whether label is a consumer main's.</summary>
    public static bool IsMain(string? label) => label?.StartsWith(MainLead, StringComparison.Ordinal) == true;

    readonly ManualResetEventSlim stop = new();

    /// <summary>Steps on a thread of its own every second until Stop.</summary>
    public void Start() => new Thread(() =>
    {
        string? said = null;
        while (!stop.Wait(1000))
        {
            try { Step(); said = null; }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                if (e.Message != said) tell("nst: the handing of orders to consumer mains failed: " + ChatWindow.Line(e.Message));
                said = e.Message;
            }
        }
    }) { IsBackground = true, Name = "consumer mains" }.Start();

    public void Stop() => stop.Set();

    /// <summary>Hands each queued order to its repository's consumer main, and fails an order whose consumer main closed before it told.</summary>
    public void Step()
    {
        foreach (var r in journal.Records())
        {
            if (r.State == OrderState.Queued) Hand(r);
            else if (r.State == OrderState.Handed && IsMain(r.Tab) && tabs.Find(r.Tab!) is null)
            {
                journal.Put(r with { State = OrderState.Failed, Reason = $"its consumer main tab {r.Tab} closed before it told the result" });
                tell($"nst: order {r.Id} failed: its consumer main tab {r.Tab} closed before it told the result; order it again with order-again {r.Id}");
            }
        }
        // A worker whose main's process ended while it worked has its line delivered and its tab cleared here, at most every SweepMs.
        if (sweep is not null && DateTime.UtcNow - swept >= TimeSpan.FromMilliseconds(OrcaWorkerRecords.SweepMs))
        {
            swept = DateTime.UtcNow;
            foreach (var note in sweep()) tell(note);
            // Each Unity repository's resident check editor always runs: one that ended is started again here.
            if (OperatingSystem.IsWindows())
            {
                try { foreach (var note in UnityActions.KeepCheckEditors()) tell(note); }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { tell("nst: the check editors could not be kept running: " + ChatWindow.Line(e.Message)); }
            }
        }
    }

    void Hand(OrderRecord r)
    {
        // An order cancelled since the journal was read is not handed.
        if (journal.Records().FirstOrDefault(x => x.Id == r.Id) is not { State: OrderState.Queued } now) return;
        r = now;
        try
        {
            var main = OrcaPlaces.Checkout(r.Folder) ?? throw new InvalidOperationException($"{r.Folder} is in no git repository, so no consumer main takes it");
            var label = MainLabel(main);
            var agent = tabs.Find(label);
            if (agent is null)
            {
                OrcaPlaces.Repo(orca, main);
                agent = tabs.Start(main, label, AgentPanes.ConsumerMainRole, Guid.NewGuid().ToString());
                tell($"nst: order {r.Id}: no consumer main was up for {main}, so nst opened {label} under it");
            }
            // A main whose agent stopped, as on an error that ended its process and left its tab at a shell prompt, is started again
            // before its next order, and the orders it held and never reported are handed to it again, so none of them fails on it.
            else if (agent is OrcaAgent seen && !seen.Running()) agent = Revive(main, label, r);
            agent.Send($"order [{r.Id}] for {r.Folder}:\n{r.Task}");
            journal.Put(r with { State = OrderState.Handed, Tab = label, Session = agent.Session, HandedAt = DateTimeOffset.Now, Tries = r.Tries + 1, Announced = true });
        }
        catch (InvalidOperationException e)
        {
            // A revive that failed is not tried again on the next step, which would type its line into an agent still starting.
            var spent = r.Tries + 1 >= tries || e is ReviveFailed;
            journal.Put(r with { Tries = r.Tries + 1, Reason = e.Message, State = spent ? OrderState.Failed : OrderState.Queued });
            if (spent) tell($"nst: order {r.Id} failed: it reached no consumer main ({ChatWindow.Line(e.Message)})");
        }
    }

    /// <summary>A consumer main's revive that did not bring its agent up within the limit.</summary>
    sealed class ReviveFailed(string message, Exception inner) : InvalidOperationException(message, inner);

    /// <summary>The key in Directory.Build.props of how long a stopped consumer main is waited for to run again.</summary>
    public const string ReviveKey = "ConsumerMainReviveMs";

    /// <summary>Starts again the consumer main label of the repository checked out at main, whose agent is not running, and hands it
    /// again, oldest first, every order handed to it that is neither done, cancelled nor reported, under each order's own record, all
    /// but next, the queued order about to be handed; a line of one that still waits in the main's inbox is not handed twice. One line
    /// to the producer says so. A main not running within ConsumerMainReviveMs throws, naming the revive, so next fails on it.</summary>
    OrcaAgent Revive(string main, string label, OrderRecord next)
    {
        var limit = Settings.Positive(ReviveKey);
        OrcaAgent agent;
        bool same;
        try { (agent, same) = tabs.Revive(main, label, AgentPanes.ConsumerMainRole, limit); }
        catch (InvalidOperationException e)
        {
            throw new ReviveFailed($"{label}'s agent was not running, and nst's revive of it, in its tab or a new one, failed within {limit} ms: {e.Message}", e);
        }
        var again = Rehand(journal, agent, label, next.Id).ToList();
        again.Add(next.Id);
        tell($"nst: {label}'s agent was not running; nst started it again {(same ? "in its tab" : "in a new tab, since its tab was gone")} and handed it orders {string.Join(", ", again)}");
        return agent;
    }

    /// <summary>Hands the consumer main agent of label again, oldest first, every order journal holds as handed to it and neither done,
    /// cancelled nor reported, each under its own record and id, all but skip; a line of one that still waits in the main's inbox is
    /// not sent twice. Returns the ids handed. The producer's chain and consumer-reopen both revive a main through this.</summary>
    public static IReadOnlyList<long> Rehand(OrderJournal journal, OrcaAgent agent, string label, long? skip = null)
    {
        var waiting = agent.Waiting();
        var again = new List<long>();
        foreach (var o in journal.Records().Where(o => o.Id != skip && o.State == OrderState.Handed && o.Tab == label && !o.Reported).OrderBy(o => o.Id))
        {
            var line = $"order [{o.Id}] for {o.Folder}:\n{o.Task}";
            if (!waiting.Contains(line.ReplaceLineEndings("\n").Trim())) agent.Send(line);
            journal.Put(o with { Session = agent.Session, HandedAt = DateTimeOffset.Now, Tries = o.Tries + 1 });
            again.Add(o.Id);
        }
        return again;
    }

    /// <summary>The line nst writes instead of handing a consumer main text, an order line as Hand sends it, when journal holds that
    /// order of that folder as cancelled or done, so the line of an order cancelled while it waited never starts its work; null for any
    /// other text, and when the journal cannot be read.</summary>
    /// <remarks>The order's state is read just before its line is handed to the main's session, whatever path cancelled it, so it guards
    /// every path; a cancel notice, headed order [id] is cancelled, is no order line and always goes on.</remarks>
    public static string? Skipped(string text, OrderJournal journal)
    {
        const string lead = "order [", tail = "] for ";
        if (!text.StartsWith(lead, StringComparison.Ordinal)) return null;
        var close = text.IndexOf(']');
        var end = text.IndexOf(":\n", StringComparison.Ordinal);
        if (close < 0 || !text.AsSpan(close).StartsWith(tail, StringComparison.Ordinal) || end < close + tail.Length
            || !long.TryParse(text.AsSpan(lead.Length, close - lead.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return null;
        var folder = text[(close + tail.Length)..end];
        OrderRecord? r;
        try { r = journal.Records().FirstOrDefault(x => x.Id == id && OrcaPlaces.Same(x.Folder, folder)); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        if (r is null || r.State is not (OrderState.Cancelled or OrderState.Done)) return null;
        var label = r.Tab ?? MainLabel(OrcaPlaces.Checkout(folder) ?? folder);
        return $"nst: order {id} is {r.State.ToString().ToLowerInvariant()}, so its line was skipped and not handed to {label}";
    }

    /// <summary>Marks done the handed order whose result document line names, as the consumer main's tell brings it to the producer.</summary>
    public void Heard(string line)
    {
        if (!Tell.Report(line)) return;
        foreach (var r in journal.Records().Where(r => r.State == OrderState.Handed && r.Document is { } d && OrcaPlaces.Same(d, line)))
        {
            string text;
            try { text = System.IO.File.ReadAllText(line).ReplaceLineEndings("\n").Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { text = "(nst could not read it: " + e.Message + ")"; }
            journal.Put(r with { State = OrderState.Done, Report = line, Result = text.Length > 4000 ? text[..4000] + " ..." : text, Reported = true });
            // The worktrees its workers left go on the chain's next step, a second from now, not SweepMs later.
            swept = DateTime.MinValue;
            // A worker the main hired for the order and that still runs ends with it, on a thread of its own, so the inbox goes on.
            if (session is { } of)
            {
                var done = r with { Report = line };
                new Thread(() =>
                {
                    try
                    {
                        var kept = new List<(string Tree, string Why)>();
                        foreach (var note in OrcaWorkerRecords.EndOrder(orca, of, done.Id, kept)) tell($"nst: order {done.Id} is done, so nst ended {note}");
                        OrcaWorkerRecords.LeftWorkers(done, kept);
                    }
                    catch (Exception) { }
                }) { IsBackground = true, Name = $"order {done.Id} workers" }.Start();
            }
        }
    }
}
