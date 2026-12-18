using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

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
}

/// <summary>The window-bound producer that runs in an Orca tab for the agents' session: its Orca terminal, its chat window and its
/// process, kept beside the session's order journal, so every nst action of the session, a consumer's tell among them, knows the
/// session runs in Orca and reaches the producer there, with no Herdr.</summary>
public sealed record OrcaSeat(string Producer, string Window, int Pid, DateTimeOffset Started)
{
    /// <summary>The variable Orca sets in each terminal it runs, naming that terminal.</summary>
    public const string HandleVariable = "ORCA_TERMINAL_HANDLE";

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

/// <summary>One agent in an Orca terminal: an nst agent session whose id nst gave it when it opened the terminal, so its transcript
/// and record are found by that id, never by reading its screen.</summary>
public sealed class OrcaAgent(IOrca orca, string handle, string id, AgentFiles files) : IConsumerLink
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

    public long End() => Current()?.End() ?? 0;

    public IReadOnlyList<TranscriptEntry> After(long position) => Current()?.After(position) ?? [];

    Transcript? Current()
    {
        if (transcript is null && files.Transcript(id) is { } file) transcript = new(file);
        return transcript;
    }
}

/// <summary>The consumer tabs of an agents' session that runs in Orca: each a terminal Orca shows in its left sidebar, in the
/// Orca workspace of the folder its consumer works in, titled by its label, as skim opened its consumers; which terminal holds which
/// label is kept beside the order journal, so any nst process of the session finds it.</summary>
/// <remarks>A folder Orca shows no workspace for gets its tab in the workspace of its repository's own checkout, which Orca is given
/// with repo add when it does not know it, and the line moves to the folder first, so the tab still shows.</remarks>
public sealed class OrcaConsumerTabs(IOrca orca, string session, Func<string, string, IReadOnlyList<string>> program, AgentFiles files, int startMs,
    Func<string, string?>? checkout = null) : IConsumerTabs
{
    /// <summary>The variables a consumer's line sets first: the test home, when one is given, so the consumer is of the same session.</summary>
    static string Prefix() => Environment.GetEnvironmentVariable(Settings.TestHomeVariable) is { Length: > 0 } test
        ? $"Set-Item env:{Settings.TestHomeVariable} '{test.Replace("'", "''", StringComparison.Ordinal)}'; "
        : "";

    /// <summary>The tab file of the session: each label with its Orca terminal and its nst agent session.</summary>
    public static string Places(string session) => Path.ChangeExtension(OrderJournal.Of(session), ".orca-tabs.json");

    /// <summary>The program a consumer of role runs, given its new session id: nst agent with that role and id.</summary>
    /// <remarks>It runs the installed nst, as a Herdr consumer tab does, so it holds the actions of the last install.</remarks>
    public static Func<string, string, IReadOnlyList<string>> Program(IReadOnlyDictionary<string, IReadOnlyList<string>> machine) => (role, id) =>
    {
        if (MachineSetup.Engine(machine, sonnet: false) is null) throw new InvalidOperationException($"nst needs AgentProgram in this machine's file ({Settings.Value("MachineFile")})");
        return NstInstall.Installed() is { } installed ? [installed, "agent", role, id] : AgentPanes.NstProgram("agent", role, id);
    };

    readonly Dictionary<string, OrcaAgent> links = [];

    public IConsumerLink Open(string folder, string label, bool research) =>
        Start(folder, label, research ? AgentPanes.ResearchRole : AgentPanes.ConsumerTab, Guid.NewGuid().ToString());

    /// <summary>Opens the tab labelled label in folder running role on session id, a new one or one to resume, and waits until it runs.</summary>
    public OrcaAgent Start(string folder, string label, string role, string id)
    {
        if (!Directory.Exists(folder)) throw new InvalidOperationException($"no consumer tab opened: {folder} is not a folder");
        if (label.Length is 0 or > AgentPanes.LabelMax || label.Any(char.IsControl))
            throw new InvalidOperationException($"no consumer tab opened: a tab label is 1 to {AgentPanes.LabelMax} characters with no control character");
        if (label is AgentPanes.ProducerTab or AgentPanes.ChatTab)
            throw new InvalidOperationException($"no consumer tab opened: {label} is not a consumer's label");
        if (Find(label) is not null) throw new InvalidOperationException($"no consumer tab opened: the session already has a tab labeled {label}");
        links.Remove(label);
        var line = Prefix() + AgentPanes.Line("powershell", program(role, id), folder);
        var created = orca.Call("terminal", "create", "--worktree", "path:" + Slash(Workspace(folder)), "--title", label, "--command", line, "--shell", "powershell.exe");
        var handle = created["terminal"]?["handle"] is JsonValue h && h.TryGetValue<string>(out var got) && got.Length > 0
            ? got : throw new InvalidOperationException($"no consumer tab opened: orca terminal create named no terminal for {label}");
        Keep(label, handle, id);
        var agent = new OrcaAgent(orca, handle, id, files);
        try { Wait.For(_ => agent.Running(), startMs, $"no consumer tab opened: the agent in the {label} tab did not start and name its session"); }
        catch (InvalidOperationException) { Close(label); throw; }
        // Orca titles a tab by the agent it sees running in it, over the title it was created with, so the label is set again once the
        // agent runs; a tab that keeps Orca's title still works.
        try { orca.Call("terminal", "rename", "--terminal", handle, "--title", label); }
        catch (InvalidOperationException) { }
        return links[label] = agent;
    }

    public IConsumerLink? Find(string label)
    {
        if (Kept().FirstOrDefault(p => p.Label == label) is not { Handle.Length: > 0 } place) { links.Remove(label); return null; }
        if (!Live().TryGetValue(place.Handle, out var title)) { links.Remove(label); Drop(label); return null; }
        // Orca titles a tab claude once it sees the claude inside start, after the rename Start does; the label is set back here, where
        // the handoff looks at the tab each step, so the tab shows its label as skim's did.
        if (title != label)
        {
            try { orca.Call("terminal", "rename", "--terminal", place.Handle, "--title", label); }
            catch (InvalidOperationException) { }
        }
        if (!links.TryGetValue(label, out var link) || link.Handle != place.Handle) links[label] = link = new(orca, place.Handle, place.Session, files);
        return link;
    }

    public void Close(string label)
    {
        links.Remove(label);
        foreach (var place in Kept().Where(p => p.Label == label))
        {
            try { orca.Call("terminal", "close", "--terminal", place.Handle, "--tab"); }
            // A terminal Orca no longer holds is closed already.
            catch (InvalidOperationException) when (!Live().ContainsKey(place.Handle)) { }
        }
        Drop(label);
    }

    /// <summary>The last lines the terminal labelled label shows, read from Orca, or null when no such tab is open.</summary>
    public string? Screen(string label)
    {
        if (Find(label) is not OrcaAgent agent) return null;
        var read = orca.Call("terminal", "read", "--terminal", agent.Handle, "--limit", "400");
        return read["terminal"]?["tail"] is JsonArray tail ? string.Join("\n", tail.Select(t => t is JsonValue v && v.TryGetValue<string>(out var s) ? s : "")) : "";
    }

    /// <summary>The terminals Orca holds now, each handle with its tab's title.</summary>
    Dictionary<string, string> Live()
    {
        var live = new Dictionary<string, string>();
        foreach (var t in orca.Call("terminal", "list")["terminals"] as JsonArray ?? [])
            if (t?["handle"] is JsonValue v && v.TryGetValue<string>(out var handle) && handle.Length > 0)
                live[handle] = t["title"] is JsonValue n && n.TryGetValue<string>(out var title) ? title : "";
        return live;
    }

    /// <summary>The folder whose Orca workspace the tab of folder goes in: folder itself when Orca shows it, else its repository's own
    /// checkout, added to Orca when Orca does not know it.</summary>
    string Workspace(string folder)
    {
        bool Shown(string path) => (orca.Call("worktree", "list")["worktrees"] as JsonArray ?? []).Any(w => w?["path"] is JsonValue p && p.TryGetValue<string>(out var s) && Same(s, path));
        if (Shown(folder)) return folder;
        var main = (checkout ?? Checkout)(folder) ?? throw new InvalidOperationException($"no consumer tab opened: Orca shows no workspace for {folder}, and it is in no git repository");
        if (!(orca.Call("repo", "list")["repos"] as JsonArray ?? []).Any(r => r?["path"] is JsonValue p && p.TryGetValue<string>(out var s) && Same(s, main)))
            orca.Call("repo", "add", "--path", Slash(main));
        return main;
    }

    /// <summary>The repository's own checkout folder is in, or null when it is in none.</summary>
    static string? Checkout(string folder) => new GitWorkFolders().Repository(folder) is { } common ? Path.GetDirectoryName(common) : null;

    /// <summary>One kept tab: its label, its Orca terminal and its nst agent session.</summary>
    public sealed record Place(string Label, string Handle, string Session);

    IReadOnlyList<Place> Kept()
    {
        var file = Places(session);
        if (!System.IO.File.Exists(file)) return [];
        try
        {
            return Settings.Json(System.IO.File.ReadAllText(file)) is JsonObject o
                ? [.. o.Select(p => new Place(p.Key, p.Value?["handle"]?.GetValue<string>() ?? "", p.Value?["session"]?.GetValue<string>() ?? ""))]
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return []; }
    }

    void Keep(string label, string handle, string id) => Save([.. Kept().Where(p => p.Label != label), new(label, handle, id)]);

    void Drop(string label) { if (Kept().Any(p => p.Label == label)) Save([.. Kept().Where(p => p.Label != label)]); }

    void Save(IReadOnlyList<Place> places)
    {
        var file = Places(session);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var o = new JsonObject();
        foreach (var p in places) o[p.Label] = new JsonObject { ["handle"] = p.Handle, ["session"] = p.Session };
        var next = $"{file}.{Guid.NewGuid():N}.partial";
        System.IO.File.WriteAllText(next, o.ToJsonString(), new UTF8Encoding(false));
        System.IO.File.Move(next, file, overwrite: true);
    }

    internal static string Slash(string path) => Path.GetFullPath(path).Replace('\\', '/');

    static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}

/// <summary>A producer's worker in an Orca tab of its own, as skim's producer workers stood in Orca: nst opens the tab in the worker's
/// folder, hands it the task and gives the producer its turn back at once, so the producer answers him while the worker works; the
/// answer the worker's turn ends with comes to the producer later as a line of nst's, and the tab closes then. The worker's own
/// workers stay inside it.</summary>
public static class OrcaWorkers
{
    static int count;

    /// <summary>The label of the next worker tab: whose worker it is, the time and a count, so two at once never share one.</summary>
    public static string Label(string who = "producer-worker") => $"{who}-{DateTime.Now:HHmmss}-{Interlocked.Increment(ref count)}";

    /// <summary>A consumer's worker: opens its tab in folder, hands it task, waits for the answer its turn ends with and returns it
    /// as an in-process worker's result reads, closing the tab after; a consumer has no lines of his to answer meanwhile.</summary>
    /// <remarks>An InvalidOperationException says the tab did not open, or no answer came within resultMs.</remarks>
    public static string Answered(OrcaConsumerTabs tabs, string folder, string task, bool research, int resultMs, int stepMs = 500)
    {
        var label = Label("consumer-worker");
        var agent = tabs.Start(folder, label, research ? AgentPanes.ResearchWorkerRole : AgentPanes.WorkerRole, Guid.NewGuid().ToString());
        try
        {
            agent.Send(task);
            string? answer = null;
            Wait.For(_ => (answer = Answer(agent, task)) is not null || !agent.Running(), resultMs, $"the worker in the {label} tab gave no answer", stepMs);
            return "worker answered:\n" + (answer ?? throw new InvalidOperationException($"the worker in the {label} tab ended before it answered"));
        }
        finally { tabs.Close(label); }
    }

    /// <summary>Opens a worker tab of tabs in folder, hands it task and returns at once what the producer's worker call answers: that
    /// the worker works in its tab and its answer comes as a line. The answer, or why none came within resultMs, goes to deliver as a
    /// line headed nst:, and the tab is closed after.</summary>
    /// <remarks>An InvalidOperationException says the tab did not open or took no task; the tab is closed then.</remarks>
    public static string Hire(OrcaConsumerTabs tabs, string folder, string task, bool research, int resultMs, Action<string> deliver, int stepMs = 500)
    {
        var label = Label();
        var agent = tabs.Start(folder, label, research ? AgentPanes.ResearchWorkerRole : AgentPanes.WorkerRole, Guid.NewGuid().ToString());
        try { agent.Send(task); }
        catch { tabs.Close(label); throw; }
        new Thread(() =>
        {
            string line;
            try
            {
                string? answer = null;
                Wait.For(_ => (answer = Answer(agent, task)) is not null || !agent.Running(), resultMs, $"the worker in the {label} tab gave no answer", stepMs);
                line = answer is null
                    ? $"nst: the worker in the {label} tab ended before it answered its task:\n{task}"
                    : $"nst: the worker in the {label} tab answered its task:\n{task}\n\nIts answer:\n{answer}";
            }
            catch (Exception e) { line = $"nst: the worker in the {label} tab gave no answer to its task ({e.Message}):\n{task}"; }
            try { tabs.Close(label); } catch (Exception) { }
            deliver(line);
        }) { IsBackground = true, Name = label }.Start();
        return $"nst opened the worker in the Orca tab {label} in {folder} and handed it the task; it works there while your turn goes on. "
            + "Its answer comes to you as a line of nst's once its turn ends, so do not wait for it: end this turn and answer him now.";
    }

    /// <summary>The reply that ended the worker's turn on task, or null while it has not.</summary>
    public static string? Answer(IConsumerLink agent, string task)
    {
        var entries = agent.After(0);
        var at = entries.ToList().FindIndex(e => e.Role == "user" && ChatWindow.Same(e.Text, task));
        return at < 0 ? null : entries.Skip(at + 1).FirstOrDefault(e => e.Role == "assistant" && e.EndsTurn)?.Text;
    }
}

/// <summary>The work folders of an agents' session that runs in Orca: a new worktree is one Orca makes, under its workspaces folder and
/// in its sidebar, standing under its repository with no parent, as skim made its workers'; every other answer is git's.</summary>
public sealed class OrcaWorkFolders(IOrca orca, GitWorkFolders git) : IWorkFolders
{
    public bool Linked(string folder) => git.Linked(folder);

    public string? Repository(string folder) => git.Repository(folder);

    public bool Clean(string folder) => git.Clean(folder);

    public bool Pushed(string folder) => git.Pushed(folder);

    public string Add(string folder, string label)
    {
        var main = Path.GetDirectoryName(Repository(folder) ?? throw new InvalidOperationException($"{folder} is in no git repository"))!;
        var repos = orca.Call("repo", "list")["repos"] as JsonArray ?? [];
        string? Id() => repos.FirstOrDefault(r => r?["path"] is JsonValue p && p.TryGetValue<string>(out var s) && SameFolder(s, main))?["id"]?.GetValue<string>();
        if (Id() is null) { orca.Call("repo", "add", "--path", OrcaConsumerTabs.Slash(main)); repos = orca.Call("repo", "list")["repos"] as JsonArray ?? []; }
        var id = Id() ?? throw new InvalidOperationException($"orca repo add ran, but Orca still does not list {main}");
        var (code, head, error) = Proc.Run("git", ["-C", main, "rev-parse", "HEAD"], main, 30000);
        if (code != 0) throw new InvalidOperationException($"git rev-parse HEAD failed in {main}: {error.Trim()}");
        var made = orca.Call("worktree", "create", "--repo", "id:" + id, "--name", label, "--no-parent", "--setup", "skip", "--base-branch", head.Trim());
        return made["worktree"]?["path"] is JsonValue path && path.TryGetValue<string>(out var at) && at.Length > 0
            ? Path.GetFullPath(at)
            : throw new InvalidOperationException($"orca worktree create named no folder for {label}");
    }

    public IReadOnlyList<string> Release(string folder)
    {
        // git says what is not committed; Orca removes the worktree, so its sidebar drops it too, and keeps its branch.
        var (code, said, error) = Proc.Run("git", ["-C", folder, "status", "--porcelain", "--untracked-files=all"], folder, 30000);
        if (code != 0) throw new InvalidOperationException($"git status failed: {(said + error).Trim()}");
        var files = said.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Where(l => l.Length > 3).Select(l => l[3..]).ToList();
        if (files.Count > 0) return files;
        try { orca.Call("worktree", "rm", "--worktree", "path:" + OrcaConsumerTabs.Slash(folder)); return []; }
        catch (InvalidOperationException) { return git.Release(folder); }
    }

    static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}
