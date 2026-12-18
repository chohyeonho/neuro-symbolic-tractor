using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>What is left of the worker queue a Unity repository's consumer workers once waited in, while each was promised a hidden
/// editor's share of memory: a worker starts no Unity editor, since unity-test and unity-recompile from its worktree run on the
/// repository's one resident check editor in turn, so every worker is admitted the moment it is hired, its worktree and tab made at once,
/// and none counts against the memory (order 225). An nst from before kept each admitted worker as a slot file and each waiting one as a
/// ticket file in a folder of the repository's under nst's state, read and written under a mutex of the repository's; Flush clears what
/// such an nst left, and DropOrder still takes back the tickets of an order that ends.</summary>
/// <remarks>No other cap stands in the queue's place: a worker holds only its own Claude Code and nst agent, a few hundred MB, and the
/// consumer main that hires it decides how many it hands work to.</remarks>
public static class WorkerGate
{
    /// <summary>How long a process waits for a gate's mutex.</summary>
    const int MutexMs = 30000;

    /// <summary>Whether the repository checked out at main is a Unity project: it holds ProjectSettings/ProjectVersion.txt.</summary>
    public static bool IsUnity(string main) => File.Exists(Path.Combine(main, "ProjectSettings", "ProjectVersion.txt"));

    /// <summary>The folder under nst's state that holds the gate folder of each repository an nst from before queued workers for.</summary>
    static string Root() => Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "worker-gate");

    /// <summary>What a slot or ticket file holds: whose worker it is and the process that hired it.</summary>
    sealed record Entry(string Label, int Pid, DateTimeOffset Started);

    /// <summary>Clears what the worker queue of an nst from before left under nst's state, under each gate's mutex, so no worker waits on
    /// memory any longer: every slot file goes, since a slot was the promise of an editor's share to an admitted worker and no worker holds
    /// one now, so a queue an older nst still polls in a running process counts none and lets its waiting workers start as far as its own
    /// count of the free memory has room; and every ticket whose hiring process ended goes, since its launch ended with that process. A
    /// ticket whose older nst still runs stays for that nst's poller, which alone holds its launch: the ticket file holds no task. Runs at
    /// each worker hire, at each worker sweep and at install, so the first nst of this kind clears it. Returns a line per ticket that still
    /// waits in a running older nst.</summary>
    public static IReadOnlyList<string> Flush() => Flush(Root(), (pid, started) => OrcaSeat.Runs(pid, started));

    /// <summary><see cref="Flush()"/> on the gate folders under root, runs saying whether a hiring process still runs.</summary>
    public static IReadOnlyList<string> Flush(string root, Func<int, DateTimeOffset, bool> runs)
    {
        var notes = new List<string>();
        if (!OperatingSystem.IsWindows() || !Directory.Exists(root)) return notes;
        foreach (var gate in Directory.EnumerateDirectories(root))
            Under(gate, () =>
            {
                foreach (var file in Directory.EnumerateFiles(gate, "*.json"))
                {
                    var name = Path.GetFileName(file);
                    if (name.StartsWith("run-", StringComparison.Ordinal)) { Delete(file); continue; }
                    if (!name.StartsWith("wait-", StringComparison.Ordinal)) continue;
                    if (Read(file) is not { } e || !runs(e.Pid, e.Started)) { Delete(file); continue; }
                    notes.Add($"the worker {e.Label} still waits in the worker queue of {Repo(gate)} that the older nst of pid {e.Pid} polls: its slots were cleared, "
                        + "so that nst starts it as its own count of the free memory has room; once its consumer main runs on this nst, workers start at once");
                }
            });
        return notes;
    }

    /// <summary>Takes back every waiting ticket of order an nst from before left, of every repository's gate, under that gate's mutex, so
    /// the queued worker it stands for never starts: the poller of the process that queued it sees its ticket gone and tells its main so.
    /// Returns a line per ticket taken back.</summary>
    public static IReadOnlyList<string> DropOrder(long order)
    {
        var notes = new List<string>();
        var root = Root();
        if (order <= 0 || !Directory.Exists(root)) return notes;
        foreach (var gate in Directory.EnumerateDirectories(root))
            Under(gate, () =>
            {
                foreach (var file in Directory.EnumerateFiles(gate, "wait-*.json"))
                {
                    try
                    {
                        if (Settings.Json(File.ReadAllText(file)) is not JsonObject o || o["order"] is not JsonValue v || !v.TryGetValue<long>(out var of) || of != order) continue;
                        var label = o["label"] is JsonValue l && l.TryGetValue<string>(out var s) ? s : Path.GetFileName(file);
                        File.Delete(file);
                        notes.Add($"the queued worker {label} of order {order} was taken out of the worker queue of {Repo(gate)} before it started");
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
                }
            });
        return notes;
    }

    /// <summary>Takes back the waiting ticket of the worker labelled label an nst from before left, of every repository's gate, under
    /// that gate's mutex, as DropOrder does for an order's, so that queued worker never starts. Returns a line per ticket taken back.</summary>
    public static IReadOnlyList<string> DropWorker(string label)
    {
        var notes = new List<string>();
        var root = Root();
        if (label.Length == 0 || !Directory.Exists(root)) return notes;
        foreach (var gate in Directory.EnumerateDirectories(root))
            Under(gate, () =>
            {
                foreach (var file in Directory.EnumerateFiles(gate, "wait-*.json"))
                {
                    if (Read(file) is not { } e || e.Label != label) continue;
                    Delete(file);
                    notes.Add($"the queued worker {label} was taken out of the worker queue of {Repo(gate)} before it started");
                }
            });
        return notes;
    }

    /// <summary>The repository's name a gate folder, named name-key, holds.</summary>
    static string Repo(string gate) => Path.GetFileName(gate) is { Length: > 13 } name ? name[..^13] : Path.GetFileName(gate);

    /// <summary>Runs work under the mutex of the gate folder at gate, the one an nst from before read and wrote it under, so no poller of
    /// one reads it halfway; a gate whose mutex stays held is passed over.</summary>
    static void Under(string gate, Action work)
    {
        var name = Path.GetFileName(gate);
        if (name.Length < 13) return;
        using var mutex = new Mutex(false, @"Local\nst-worker-gate-" + name[^12..]);
        try
        {
            try { if (!mutex.WaitOne(MutexMs)) return; }
            // A process that ended holding it leaves it to the next.
            catch (AbandonedMutexException) { }
            try { work(); }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static Entry? Read(string file)
    {
        try
        {
            if (Settings.Json(File.ReadAllText(file)) is not JsonObject o) return null;
            string Text(string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            var pid = o["pid"] is JsonValue p && p.TryGetValue<int>(out var n) ? n : 0;
            var started = DateTimeOffset.TryParse(Text("started"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : DateTimeOffset.MinValue;
            return Text("label") is { Length: > 0 } label ? new(label, pid, started) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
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
    /// <summary>The memory one hidden editor is counted to take, in MB, the share the editor start reserves for it: the UnityEditorShareMB
    /// setting, whose source Directory.Build.props names beside its value.</summary>
    static ulong ShareMb => (ulong)Settings.Positive("UnityEditorShareMB");

    /// <summary>What the editor start counts: every hidden editor nst started that runs on any checkout, starting ones too, since its process
    /// is there from its start; the memory each holds now, its Unity process and the Unity helpers whose command line names its project,
    /// each at most one share, so an editor still loading is never counted with memory it has not taken yet; the physical memory free now;
    /// and each resident check editor that is down, which is promised its share. No worker is counted: a worker starts no editor.</summary>
    public static EditorCount CountEditors()
    {
        var editors = AllNstEditors();
        var share = ShareMb;
        var held = HeldMb(editors).Aggregate(0UL, (sum, mb) => sum + Math.Min(share, mb));
        // Each repository's resident check editor holds one editor's place always: while it runs it is among the editors, and while it is
        // down, as between its end and the producer's sweep that starts it again, its share is promised to it, so no other editor takes it.
        var promised = ResidentProjects().Count(p => !editors.Any(e => string.Equals(e.Project, Norm(p), StringComparison.OrdinalIgnoreCase)));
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

    /// <summary>Whether a hidden editor may start on project now, and the line saying why: it may when no hidden editor nst started runs on
    /// any checkout, since at least one must always be able to run; when Windows does not say how much is free; and else only when the
    /// memory has room for one editor more beside those running and the resident check editors promised theirs. A worker's worktree never
    /// comes here, since its checks go to the resident check editor.</summary>
    public static (bool May, string Why) StartRoom(string project) => StartRule(Norm(project), CountEditors());

    /// <summary>The rule of <see cref="StartRoom"/> on what it counted: project and the count.</summary>
    public static (bool May, string Why) StartRule(string project, EditorCount count)
    {
        if (count.Running == 0)
            return (true, $"{count.Said}, but no hidden editor nst started runs on any checkout, so this one starts whatever the free memory, since at least one must always be able to run");
        if (count.Free is null) return (true, $"{count.Said}, so the editor starts as before the count");
        if (count.Room > 0) return (true, $"{count.Said}, so one more fits");
        return (false, $"{count.Said}, so there is no room for the editor of {project}");
    }
}

/// <summary>What the editor start counts: Free, the physical memory free now in MB, null when Windows does not say; HeldMb, what the hidden
/// editors nst started hold now, each at most one share; Running, how many of them run, starting ones too; Promised, how many resident
/// check editors are down, each promised its share; ShareMb, one editor's share. Cap, how many editors the memory holds, is (Free + HeldMb)
/// over ShareMb and at least one, and Room, what is left of it for one more, is Cap less Running and Promised, so with nothing running or
/// promised there is always room for the first.</summary>
public sealed record EditorCount(ulong? Free, ulong HeldMb, int Running, int Promised, ulong ShareMb)
{
    public int Cap => (int)Math.Min(int.MaxValue, Math.Max(1UL, ((Free ?? 0) + HeldMb) / Math.Max(1UL, ShareMb)));

    public int Room => Math.Max(0, Cap - Running - Promised);

    /// <summary>The count in one line, for the editor start's answer.</summary>
    public string Said =>
        $"{(Free is { } mb ? $"{mb} MB of memory is free" : "the free memory could not be read")} and the {Running} hidden editors nst started hold {HeldMb} MB, "
        + $"so the memory holds {Cap} editors of about {ShareMb} MB; {Running} run and {Promised} more are promised to resident check editors that are down";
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
