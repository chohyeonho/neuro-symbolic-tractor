using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>How many consumer workers of one Unity repository run at once, so the hidden editors they start never ask for more memory
/// than the machine has: the cap is how many editor shares (the UnityEditorShareMB setting) the free memory and the memory nst's
/// running hidden editors hold together come to, and at least one, so work never stops; the editors that run and the editors promised
/// to workers already admitted, of every repository's queue, are taken from it, and a worker is admitted only into what is left, its
/// share reserved by its slot file under the queue's mutex before the next ticket is judged, so launches that come together never
/// spend the same free memory twice. A worker over the cap waits in the queue before
/// its worktree and tab are made, and starts once a running one ends. The gate is the repository's, for every nst process that hires a
/// worker there: a running worker is a slot file and a waiting one a ticket file in a folder of the repository's under nst's state, read
/// and written under a mutex of the repository's.</summary>
/// <remarks>A repository that is no Unity project has no gate, so its workers start at once as before: a worker there needs no hidden
/// editor, only its own Claude Code.</remarks>
public sealed class WorkerGate
{
    /// <summary>How often a process with queued workers looks whether a slot freed.</summary>
    const int PollMs = 3000;

    /// <summary>How long a slot counts on its own word alone, while its worktree and tab are being made: after that it counts only while
    /// Orca shows a terminal in its worktree, so a slot a run left behind frees itself.</summary>
    static readonly TimeSpan Making = TimeSpan.FromMinutes(3);

    /// <summary>How long a process waits for the repository's mutex.</summary>
    const int MutexMs = 30000;

    readonly IOrca orca;
    readonly string main;
    readonly string folder;
    readonly string key;

    WorkerGate(IOrca orca, string main)
    {
        this.orca = orca;
        this.main = Path.TrimEndingDirectorySeparator(Path.GetFullPath(main));
        key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(this.main.ToLowerInvariant())))[..12];
        var name = new string(Path.GetFileName(this.main).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());
        folder = Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "worker-gate", $"{name}-{key}");
    }

    /// <summary>The gate of the repository checked out at main, or null when its workers all start at once, as for a repository that is
    /// no Unity project.</summary>
    public static WorkerGate? Of(IOrca orca, string main) => OperatingSystem.IsWindows() && IsUnity(main) ? new(orca, main) : null;

    /// <summary>Whether the repository checked out at main is a Unity project: it holds ProjectSettings/ProjectVersion.txt.</summary>
    public static bool IsUnity(string main) => File.Exists(Path.Combine(main, "ProjectSettings", "ProjectVersion.txt"));

    /// <summary>One queued launch of this process.</summary>
    sealed record Queued(string Label, Func<string> Launch, Action<string> Deliver);

    /// <summary>Each repository's queued launches of this process, oldest first, with whether a poller runs for them.</summary>
    static readonly ConcurrentDictionary<string, (Queue<Queued> Queue, bool Polling)> queues = new();

    static readonly Lock queueGate = new();

    /// <summary>Starts worker label now with launch, returning what launch returns, when the cap has room and no worker waits before it;
    /// else queues it and returns at once what the worker call answers: its place in the queue. A queued launch runs on a thread of its
    /// own once its turn comes; when it fails, deliver gets a line saying why. order, the order the hiring main works on, 0 when none
    /// is known, goes on the ticket, so DropOrder takes the ticket back when that order is cancelled or ends.</summary>
    public string Enter(string label, Func<string> launch, Action<string> deliver, long order = 0)
    {
        int place;
        EditorCount count;
        using (Hold())
        {
            var (slots, tickets) = State();
            count = Count(slots);
            if (tickets.Count == 0 && count.Room > 0)
            {
                WriteSlot(label, "");
                place = 0;
            }
            else
            {
                // The launch is queued with its ticket under the same mutex, in the order Poll takes the two, so Poll never reads the
                // ticket without the launch behind it.
                lock (queueGate)
                {
                    var ticket = Own(label, "");
                    ticket["order"] = order;
                    Write(Path.Combine(folder, $"wait-{DateTime.UtcNow.Ticks.ToString("D19", CultureInfo.InvariantCulture)}-{label}.json"), ticket);
                    var (queue, polling) = queues.GetOrAdd(key, _ => (new Queue<Queued>(), false));
                    queue.Enqueue(new(label, launch, deliver));
                    if (!polling)
                    {
                        queues[key] = (queue, true);
                        new Thread(Poll) { IsBackground = true, Name = "worker gate " + Path.GetFileName(main) }.Start();
                    }
                }
                place = tickets.Count + 1;
            }
        }
        if (place == 0)
        {
            try { return launch(); }
            catch { Release(label); throw; }
        }
        return $"nst queued the worker {label} for {main}: {count.Said}, "
            + $"so it holds place {place} in the queue, and its worktree and tab are made once a running worker ends. "
            + "Its answer comes to you as a line of nst's once its turn ends, so do not wait for it: end this turn and answer now.";
    }

    /// <summary>Notes the worktree slot label's worker runs in, once it is made.</summary>
    public void Made(string label, string worktree)
    {
        try { using (Hold()) WriteSlot(label, worktree); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    /// <summary>Frees the slot of worker label, as when it answered and its worktree was cleared, so the next queued worker starts.</summary>
    public void Release(string label)
    {
        try { File.Delete(SlotFile(label)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Admits this process's queued launches as slots free, in the order every process's tickets stand, until none is left.</summary>
    void Poll()
    {
        while (true)
        {
            Thread.Sleep(PollMs);
            var started = new List<Queued>();
            var dropped = new List<Queued>();
            void Tell()
            {
                foreach (var q in dropped)
                {
                    try { q.Deliver($"nst: the queued worker {q.Label} for {main} was dropped before it started, since the order it was hired for was cancelled or ended, so its task was not done"); }
                    catch (Exception) { }
                }
                dropped.Clear();
            }
            try
            {
                using (Hold())
                {
                    var (slots, tickets) = State();
                    // Each worker admitted below reserves its share by its slot file before the next ticket is judged: the room is
                    // counted once under the mutex and spent one ticket at a time.
                    var room = Count(slots).Room;
                    lock (queueGate)
                    {
                        var (queue, _) = queues[key];
                        var mine = queue.ToDictionary(q => q.Label, StringComparer.Ordinal);
                        // A ticket a queued launch of this process no longer stands behind, as one whose launch failed, is dropped.
                        foreach (var t in tickets.Where(t => t.Pid == Environment.ProcessId && !mine.ContainsKey(t.Label)).ToList())
                        {
                            Delete(t.File);
                            tickets.Remove(t);
                        }
                        // A queued launch whose ticket is gone, taken back by DropOrder when its order was cancelled or ended, never starts.
                        var held = tickets.Where(t => t.Pid == Environment.ProcessId).Select(t => t.Label).ToHashSet(StringComparer.Ordinal);
                        dropped.AddRange(queue.Where(q => !held.Contains(q.Label)));
                        foreach (var t in tickets.Take(Math.Max(0, room)))
                        {
                            if (t.Pid != Environment.ProcessId || !mine.TryGetValue(t.Label, out var q)) continue;
                            Delete(t.File);
                            WriteSlot(t.Label, "");
                            started.Add(q);
                        }
                        var left = new Queue<Queued>(queue.Where(q => !started.Contains(q) && !dropped.Contains(q)));
                        queues[key] = (left, left.Count > 0);
                        if (left.Count == 0)
                        {
                            Run(started);
                            Tell();
                            return;
                        }
                    }
                }
            }
            // A step that failed is tried again on the next; nothing here may end the process the poller runs in.
            catch (Exception) { }
            Run(started);
            Tell();
        }
    }

    /// <summary>Runs each admitted launch on a thread of its own; one that fails frees its slot and says why to its deliver.</summary>
    void Run(List<Queued> started)
    {
        foreach (var q in started)
            new Thread(() =>
            {
                try { q.Launch(); }
                catch (Exception e)
                {
                    Release(q.Label);
                    q.Deliver($"nst: the queued worker {q.Label} for {main} did not start, so its task was not done: {ChatWindow.Line(e.Message)}");
                }
            }) { IsBackground = true, Name = q.Label }.Start();
        started.Clear();
    }

    /// <summary>One slot or ticket file: whose worker it is, the process that hired it, its worktree once made, and when it was written.</summary>
    sealed record Entry(string File, string Label, int Pid, DateTimeOffset Started, string Worktree, DateTime Written);

    /// <summary>The slots that still count and the tickets whose process still runs, oldest first; the files of the rest are deleted.</summary>
    (List<Entry> Slots, List<Entry> Tickets) State()
    {
        Directory.CreateDirectory(folder);
        var slots = new List<Entry>();
        var tickets = new List<Entry>();
        List<string>? terminals = null;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            if (Read(file) is not { } e) { Delete(file); continue; }
            var runs = OrcaSeat.Runs(e.Pid, e.Started);
            if (Path.GetFileName(file).StartsWith("wait-", StringComparison.Ordinal))
            {
                if (runs) tickets.Add(e); else Delete(file);
                continue;
            }
            var fresh = runs && DateTime.Now - e.Written < Making;
            var live = fresh;
            if (!live && e.Worktree.Length > 0)
            {
                // A worker counts while Orca shows a terminal in its worktree; when Orca's terminals cannot be listed it counts still.
                terminals ??= Terminals();
                live = terminals is null || terminals.Any(t => OrcaPlaces.Same(t, e.Worktree));
            }
            if (live) slots.Add(e); else Delete(file);
        }
        return (slots, tickets);
    }

    List<string>? Terminals()
    {
        try { return [.. OrcaCli.Items(orca.Call("terminal", "list"), "terminals").Select(t => OrcaCli.Text(t, "worktreePath")).Where(p => p.Length > 0)]; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>What the cap counts now for this gate: the hidden editors nst started that run, the memory they hold, and the editors
    /// promised to the workers admitted, this gate's slots, which the mutex holds still, and every other gate's.</summary>
    EditorCount Count(List<Entry> slots) =>
        OperatingSystem.IsWindows() ? UnityActions.CountEditors([.. slots.Select(s => s.Worktree), .. SlotTrees(folder)]) : EditorCount.Open;

    /// <summary>The worktree of each worker every repository's queue admitted, "" for one whose worktree is not made yet: each slot file
    /// whose hiring process still runs, except those of the gate at except, which its caller reads itself.</summary>
    public static IReadOnlyList<string> SlotTrees(string? except = null)
    {
        var found = new List<string>();
        var root = Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "worker-gate");
        if (!Directory.Exists(root)) return found;
        try
        {
            foreach (var gate in Directory.EnumerateDirectories(root))
            {
                if (except is not null && OrcaPlaces.Same(gate, except)) continue;
                foreach (var file in Directory.EnumerateFiles(gate, "run-*.json"))
                    if (Read(file) is { } e && OrcaSeat.Runs(e.Pid, e.Started)) found.Add(e.Worktree);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found;
    }

    string SlotFile(string label) => Path.Combine(folder, $"run-{label}.json");

    void WriteSlot(string label, string worktree) => Write(SlotFile(label), Own(label, worktree));

    static JsonObject Own(string label, string worktree)
    {
        using var me = Process.GetCurrentProcess();
        return new JsonObject
        {
            ["label"] = label, ["pid"] = me.Id, ["started"] = new DateTimeOffset(me.StartTime).ToString("O", CultureInfo.InvariantCulture), ["worktree"] = worktree,
        };
    }

    static void Write(string file, JsonObject o)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var next = $"{file}.{Guid.NewGuid():N}.partial";
        File.WriteAllText(next, o.ToJsonString(), new UTF8Encoding(false));
        File.Move(next, file, overwrite: true);
    }

    static Entry? Read(string file)
    {
        try
        {
            if (Settings.Json(File.ReadAllText(file)) is not JsonObject o) return null;
            string Text(string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            var pid = o["pid"] is JsonValue p && p.TryGetValue<int>(out var n) ? n : 0;
            var started = DateTimeOffset.TryParse(Text("started"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : DateTimeOffset.MinValue;
            return Text("label") is { Length: > 0 } label ? new(file, label, pid, started, Text("worktree"), File.GetLastWriteTime(file)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Takes back every waiting ticket of order, of every repository's gate, under that gate's mutex, so the queued worker it
    /// stands for never starts: the poller of the process that queued it sees its ticket gone and tells its main so. Returns a line per
    /// ticket taken back.</summary>
    public static IReadOnlyList<string> DropOrder(long order)
    {
        var notes = new List<string>();
        if (order <= 0) return notes;
        var root = Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "worker-gate");
        if (!Directory.Exists(root)) return notes;
        foreach (var gate in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(gate);
            if (name.Length < 13) continue;
            var mutex = new Mutex(false, @"Local\nst-worker-gate-" + name[^12..]);
            try
            {
                try { if (!mutex.WaitOne(MutexMs)) continue; }
                catch (AbandonedMutexException) { }
                try
                {
                    foreach (var file in Directory.EnumerateFiles(gate, "wait-*.json"))
                    {
                        try
                        {
                            if (Settings.Json(File.ReadAllText(file)) is not JsonObject o || o["order"] is not JsonValue v || !v.TryGetValue<long>(out var of) || of != order) continue;
                            var label = o["label"] is JsonValue l && l.TryGetValue<string>(out var s) ? s : Path.GetFileName(file);
                            File.Delete(file);
                            notes.Add($"the queued worker {label} of order {order} was taken out of the worker queue of {name[..^13]} before it started");
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
                    }
                }
                finally { mutex.ReleaseMutex(); }
            }
            finally { mutex.Dispose(); }
        }
        return notes;
    }

    /// <summary>The workers every repository's queue admitted whose worktree is made, with that worktree: each slot file of every gate whose
    /// hiring process still runs. The editor start reads them, without the gates' mutexes, since a slot file is written whole by a move,
    /// so it never refuses for memory the editor of a worker the queue already counted.</summary>
    public static IReadOnlyList<(string Label, string Worktree)> Admitted()
    {
        var found = new List<(string, string)>();
        var root = Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "worker-gate");
        if (!Directory.Exists(root)) return found;
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "run-*.json", SearchOption.AllDirectories))
                if (Read(file) is { Worktree.Length: > 0 } e && OrcaSeat.Runs(e.Pid, e.Started)) found.Add((e.Label, e.Worktree));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found;
    }

    /// <summary>Holds the repository's mutex, so two processes never admit a worker into the same free slot.</summary>
    Held Hold()
    {
        var mutex = new Mutex(false, @"Local\nst-worker-gate-" + key);
        try
        {
            if (!mutex.WaitOne(MutexMs)) { mutex.Dispose(); throw new InvalidOperationException($"the worker gate of {main} stayed held for {MutexMs / 1000} s"); }
        }
        // A process that ended holding it leaves it to the next.
        catch (AbandonedMutexException) { }
        return new Held(mutex);
    }

    sealed class Held(Mutex mutex) : IDisposable
    {
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}

/// <summary>The removal of a worker's worktree once its tab closed, as Orca's worktree rm does it, again when a process that just ended
/// still held a file, and finished when it stopped halfway: Git dropped the worktree and its files went, but the folder, held by a
/// process whose current folder it was, stayed, and Orca still lists it, as consumer-worker-145540-2 of before-2026-jam stood.</summary>
public static class WorktreeClearing
{
    const int Tries = 3;

    const int PauseMs = 3000;

    /// <summary>Removes the worktree at folder, keeping its branch; returns null once it is gone, else why it was kept.</summary>
    public static string? Remove(IOrca orca, string folder)
    {
        var main = OrcaPlaces.Checkout(folder);
        string? why = null;
        for (var i = 0; i < Tries; i++)
        {
            if (i > 0) Thread.Sleep(PauseMs);
            why = OrcaWorktrees.Remove(orca, folder);
            if (why is null || !Linked(folder)) break;
        }
        if (!Husk(folder, main)) return why;
        // What is left holds no file and Git no longer has it, so nothing is lost: the empty folder goes, and so does Orca's entry. A
        // process whose current folder it is holds it, so the ones nst or the worker started end first (order 186).
        var (_, left) = FolderHolders.EndOurs(folder);
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try { if (OrcaWorktrees.Lists(orca, folder)) orca.Call("worktree", "rm", "--worktree", "path:" + OrcaPlaces.Slash(folder), "--force"); }
        catch (InvalidOperationException e) { return $"Git removed it, but Orca kept its entry: {e.Message}"; }
        if (Directory.Exists(folder))
        {
            left = left.Count > 0 ? left : FolderHolders.Of(folder);
            return "Git removed it and Orca dropped it, but its empty folder is still held"
                + (left.Count > 0 ? " by " + string.Join("; ", left.Select(h => FolderHolders.Describe(h) + (h.Ours ? "" : ", not started by nst or a worker, so left running"))) : " by a process nst cannot name");
        }
        return null;
    }

    /// <summary>Whether folder is still a worktree linked to its repository: its .git file is there.</summary>
    static bool Linked(string folder) => File.Exists(Path.Combine(folder, ".git"));

    /// <summary>Whether what is left at folder is a removal stopped halfway: no file under it, and the repository checked out at main,
    /// when known, lists no worktree there.</summary>
    static bool Husk(string folder, string? main)
    {
        try
        {
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any()) return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        if (main is null) return true;
        var (code, said, _) = Proc.Run("git", ["-C", main, "worktree", "list", "--porcelain"], main, 30000);
        if (code != 0) return false;
        return !said.Split('\n').Where(l => l.StartsWith("worktree ", StringComparison.Ordinal)).Any(l => OrcaPlaces.Same(l["worktree ".Length..].Trim(), folder));
    }
}

/// <summary>Keeps the title of the Orca tab an nst agent runs in: Orca titles an agent's tab from the agent's first prompt or as claude
/// once it sees the claude inside, so the tab of the producer main read as its opening words. The producer's tab is titled
/// producer-main, as a repository's consumer main's is consumer-main-repository, and any other agent's keeps the title it was opened
/// with, as its worker label; nst puts it back whenever Orca changed it.</summary>
/// <remarks>Orca's rename alone does not hold on every tab (order 170, checked 2026-12-18 with orca terminal list and show): on a tab
/// with no title of its own, such as the one skim's switch runs the producer in, the title orca terminal list and the sidebar show
/// is the console title the tab's programs set, and the claude nst starts as the engine shares this process's console and sets it to
/// claude, while the rename lands only in what orca terminal show reports. So a title given, the producer's, is also held as this
/// console's title. Any other agent's tab keeps only the rename, since nst reads the agentIdentity Orca takes from that console title
/// to know an agent runs in a consumer's tab.</remarks>
public static class OrcaTitle
{
    /// <summary>The title of the producer main's tab.</summary>
    public const string ProducerMain = "producer-main";

    /// <summary>How often the console title is looked at.</summary>
    const int ConsoleMs = 1000;

    /// <summary>How often the tab's title is looked at in Orca, in console looks.</summary>
    const int OrcaEvery = 5;

    /// <summary>Starts keeping the title of this process's Orca tab: title, or, when null, the title the tab holds now, before the agent
    /// starts; nothing outside Orca.</summary>
    public static void Keep(string? title)
    {
        if (Environment.GetEnvironmentVariable(OrcaSeat.HandleVariable) is not { Length: > 0 } handle) return;
        // A title given is this console's title from the start, before the engine first sets its own.
        if (title is not null) HoldConsole(title);
        new Thread(() =>
        {
            // The console title is held even when Orca's CLI cannot be reached; only the rename needs it.
            IOrca? orca;
            try { orca = OrcaCli.Of(Settings.Machine()); }
            catch (Exception) { orca = null; }
            if (orca is null && title is null) return;
            var kept = title;
            for (var look = 0; ; look++)
            {
                if (title is not null) HoldConsole(title);
                if (orca is not null && look % OrcaEvery == 0)
                {
                    try
                    {
                        var now = OrcaCli.Items(orca.Call("terminal", "list"), "terminals").FirstOrDefault(t => OrcaCli.Text(t, "handle") == handle) is { } tab
                            ? OrcaCli.Text(tab, "title") : null;
                        // A tab Orca no longer lists has nothing to keep.
                        if (now is null) return;
                        kept ??= now.Length > 0 && now != "claude" ? now : null;
                        if (kept is null) return;
                        if (now != kept) orca.Call("terminal", "rename", "--terminal", handle, "--title", kept);
                    }
                    // A look that failed is tried again; nothing here may end the agent's process.
                    catch (Exception) { }
                }
                Thread.Sleep(ConsoleMs);
            }
        }) { IsBackground = true, Name = "tab title" }.Start();
    }

    /// <summary>Sets this process's console title to title when a program sharing the console, as the engine's claude, changed it.</summary>
    static void HoldConsole(string title)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (Console.Title != title) Console.Title = title;
        }
        // A process with no console of its own has no title to hold.
        catch (Exception e) when (e is IOException or InvalidOperationException or PlatformNotSupportedException or UnauthorizedAccessException) { }
    }
}

public static partial class UnityActions
{
    /// <summary>The memory one hidden editor is counted to take, in MB, the share the worker queue and the editor start reserve for it:
    /// the UnityEditorShareMB setting, whose source Directory.Build.props names beside its value.</summary>
    static ulong ShareMb => (ulong)Settings.Positive("UnityEditorShareMB");

    /// <summary>What the worker queue and the editor start both count, read the same way for both: every hidden editor nst started that
    /// runs on any checkout, starting ones too, since its process is there from its start; the memory each holds now, its Unity process and
    /// the Unity helpers whose command line names its project, each at most one share, so an editor still loading is never counted with
    /// memory it has not taken yet; the physical memory free now; and, of admitted, the worktree of each worker a queue admitted, "" for
    /// one not made yet, those whose worktree no running editor lies in, which are promised an editor.</summary>
    public static EditorCount CountEditors(IReadOnlyList<string> admitted)
    {
        var editors = AllNstEditors();
        var share = ShareMb;
        var held = HeldMb(editors).Aggregate(0UL, (sum, mb) => sum + Math.Min(share, mb));
        var promised = admitted.Count(w => w.Length == 0 || !editors.Any(e => Within(e.Project, Norm(w))));
        // Each repository's resident check editor holds one editor's place always: while it runs it is among the editors, and while it is
        // down, as between its end and the producer's sweep that starts it again, its share is promised to it, so no worker takes it.
        promised += ResidentProjects().Count(p => !editors.Any(e => string.Equals(e.Project, Norm(p), StringComparison.OrdinalIgnoreCase)));
        return new(FreeMb(), held, editors.Count, promised, share);
    }

    /// <summary>The project of every resident check editor nst keeps, as its check list names them, each whose folder stands.</summary>
    static IReadOnlyList<string> ResidentProjects()
    {
        var file = CheckList();
        try { return File.Exists(file) ? [.. File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0 && Directory.Exists(l))] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The working set in MB of each of editors: its Unity process and every Unity helper, such as its asset import worker, its
    /// IL post-processing runner, its build backend and Burst's compiler, whose command line names its project. Processes are read once.</summary>
    static ulong[] HeldMb(List<(int Pid, string Project)> editors)
    {
        var held = new ulong[editors.Count];
        if (editors.Count == 0) return held;
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                string name;
                long bytes;
                try { name = process.ProcessName; bytes = process.WorkingSet64; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { continue; }
                var own = editors.FindIndex(e => e.Pid == process.Id);
                if (own < 0)
                {
                    if (!name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("bee_backend", StringComparison.OrdinalIgnoreCase)
                        && !name.Equals("bcl", StringComparison.OrdinalIgnoreCase)) continue;
                    var line = CommandLine(process.Id);
                    own = editors.FindIndex(e => Names(line, e.Project));
                    if (own < 0) continue;
                }
                held[own] += (ulong)Math.Max(0, bytes) / (1024 * 1024);
            }
        return held;
    }

    /// <summary>Whether a hidden editor may start on project now, by the rule the worker queue shares, and the line saying why: it may when
    /// no hidden editor nst started runs on any checkout, since at least one must always be able to run; when project lies in the worktree
    /// of a worker a repository's queue admitted, since the queue reserved that worker's share when it admitted it; when Windows does not
    /// say how much is free; and else only when the cap has room for one editor more beside those running and those promised to admitted
    /// workers, so a start outside the queue never takes a share the queue promised.</summary>
    public static (bool May, string Why) StartRoom(string project)
    {
        var at = Norm(project);
        var count = CountEditors(WorkerGate.SlotTrees());
        var admitted = count.Running == 0 ? null : WorkerGate.Admitted().Where(w => Within(at, Norm(w.Worktree))).Select(w => w.Label).FirstOrDefault();
        return StartRule(at, count, admitted);
    }

    /// <summary>The rule of <see cref="StartRoom"/> on what it counted: project, the count, and the label of the admitted worker whose
    /// worktree project lies in or null.</summary>
    public static (bool May, string Why) StartRule(string project, EditorCount count, string? admitted)
    {
        if (count.Running == 0)
            return (true, $"{count.Said}, but no hidden editor nst started runs on any checkout, so this one starts whatever the free memory, since at least one must always be able to run");
        if (admitted is not null)
            return (true, $"{count.Said}, and {project} lies in the worktree of the worker {admitted}, whose share the worker queue reserved when it admitted it, so its editor starts");
        if (count.Free is null) return (true, $"{count.Said}, so the editor starts as before the count");
        if (count.Room > 0) return (true, $"{count.Said}, so one more fits");
        return (false, $"{count.Said}, and {project} is in no worktree of a worker the queue admitted, so there is no room for its editor");
    }
}

/// <summary>What the worker queue and the editor start count, by the one rule both share: Free, the physical memory free now in MB, null
/// when Windows does not say; HeldMb, what the hidden editors nst started hold now, each at most one share; Running, how many of them run,
/// starting ones too; Promised, how many editors workers already admitted are promised, none of which runs yet, and each resident check editor that is down; ShareMb, one editor's
/// share. Cap, how many editors the memory holds, is (Free + HeldMb) over ShareMb and at least one, and Room, what is left of it for one
/// more, is Cap less Running and Promised, so with nothing running or promised there is always room for the first.</summary>
public sealed record EditorCount(ulong? Free, ulong HeldMb, int Running, int Promised, ulong ShareMb)
{
    /// <summary>The count where there is no gate, off Windows: room without end.</summary>
    public static readonly EditorCount Open = new(ulong.MaxValue / 2, 0, 0, 0, 1);

    public int Cap => (int)Math.Min(int.MaxValue, Math.Max(1UL, ((Free ?? 0) + HeldMb) / Math.Max(1UL, ShareMb)));

    public int Room => Math.Max(0, Cap - Running - Promised);

    /// <summary>The count in one line, for the queue's answer and the editor start's.</summary>
    public string Said =>
        $"{(Free is { } mb ? $"{mb} MB of memory is free" : "the free memory could not be read")} and the {Running} hidden editors nst started hold {HeldMb} MB, "
        + $"so the memory holds {Cap} editors of about {ShareMb} MB; {Running} run and {Promised} more are promised to workers the queue admitted or to a resident check editor that is down";
}

public static partial class UnityActions
{

    /// <summary>Ends the Unity helper processes that still run on folder once its editor closed, such as its asset import worker, shader
    /// compiler and build backend: each logs to the worktree's own Logs folder, so it is no editor nst lists, and one left running holds
    /// the worktree's files and folders, so the worktree cannot be removed. Only processes of Unity's whose command line names folder go.</summary>
    public static void EndLeftovers(TextWriter output, string folder)
    {
        var root = Norm(folder);
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                string name;
                try { name = process.ProcessName; }
                catch (InvalidOperationException) { continue; }
                if (!name.StartsWith("Unity", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("bee_backend", StringComparison.OrdinalIgnoreCase)) continue;
                if (!Names(CommandLine(process.Id), root)) continue;
                try
                {
                    process.Kill(entireProcessTree: true);
                    output.WriteLine(process.WaitForExit(EndWaitMs) ? $"ended {name} (pid {process.Id}), left running on {root}" : $"{name} (pid {process.Id}) on {root} was told to end but still runs");
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
    }

    /// <summary>Whether line names folder root itself, with back or forward slashes, and not a folder whose name only starts with it.</summary>
    static bool Names(string line, string root)
    {
        foreach (var form in new[] { root, root.Replace('\\', '/') })
            for (var at = line.IndexOf(form, StringComparison.OrdinalIgnoreCase); at >= 0; at = line.IndexOf(form, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                var end = at + form.Length;
                if (end == line.Length || line[end] is '\\' or '/' or '"' or ' ' or '\'') return true;
            }
        return false;
    }
}
