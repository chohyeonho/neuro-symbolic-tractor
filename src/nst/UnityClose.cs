using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Closes the hidden Unity editors nst started, so a finished order's or worker's editor gives its memory back: one on a
/// checkout by hand, those in a worktree before it is cleared, and those in worktrees no work stands in when an editor start lacks memory.</summary>
/// <remarks>An editor counts as nst's only when its command line opens the checkout and logs to nst's own log under its state, as
/// Start writes it; no other editor is touched.</remarks>
public static partial class UnityActions
{
    /// <summary>The code the pipeline server's script eval runs to quit the editor: the exit waits for the next editor update, so the
    /// server answers first and the editor then saves nothing and ends as when its window closes.</summary>
    const string QuitCode = "UnityEditor.EditorApplication.delayCall += () => UnityEditor.EditorApplication.Exit(0); return \"quitting\";";

    /// <summary>How long nst waits on the server's answer to the quit call.</summary>
    static readonly TimeSpan QuitAskTimeout = TimeSpan.FromSeconds(15);

    [NstAction("unity-close", "end the hidden Unity editor nst started on a checkout, so its memory comes back: checkout is the Unity project's folder, a full path; its pipeline server is asked to quit first, and an editor not gone within UnityCloseWaitMs has its process ended; prints one line per step and the free memory after; an editor nst did not start is never touched, and when nst started none there that still runs it says so in one line and ends 0; on a repository's resident check editor it first releases what runs on it, each with a line in the check queue's queue.log: a running batch's calls wait again and the batch leaves, and the compile request kept for the editor is forgotten, so the next call asks it again of the editor then up", 8)]
    public static int Close(TextWriter output, string checkout)
    {
        if (!OperatingSystem.IsWindows()) { output.WriteLine("unity-close runs only on Windows, where the hidden editor starts"); return 1; }
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkout));
        var pids = NstEditors(project);
        if (pids.Count == 0) { output.WriteLine($"nst started no editor on {project} that still runs, so there is nothing to close"); return 0; }
        // A check editor that ends takes with it what ran on it, so its queue is released before it goes: no call then waits on a
        // compile or a batch of an editor that is gone.
        if (IsCheckProject(project) && MainOf(project) is { } main)
        {
            try
            {
                using (Hold(main))
                    ReleaseCheck(output, Path.Combine(StateDir(), "unity-check", Key(main)), CompileState(project), DateTimeOffset.Now, "unity-close ended the check editor it ran on");
            }
            catch (InvalidOperationException e) { output.WriteLine($"the check queue of {main} was not released: {e.Message}"); }
        }
        var ok = true;
        foreach (var pid in pids) ok &= Quit(output, project, pid);
        output.WriteLine(FreeLine());
        return ok ? 0 : 1;
    }

    /// <summary>Releases what runs on a check editor that ends, for why, each with a line in the queue's log: a running batch's
    /// tickets wait again and its file leaves, the compile request kept in compileFile is forgotten, and the ticket with the turn asks
    /// its package resolve again. The caller holds the queue's lock. A call still waiting on that compile sees its request gone and ends.</summary>
    public static void ReleaseCheck(TextWriter output, string queue, string compileFile, DateTimeOffset now, string why)
    {
        var tickets = Directory.Exists(queue) ? Tickets(queue) : [];
        var batchFile = BatchFile(queue);
        if (File.Exists(batchFile))
        {
            var id = ReadObject(batchFile) is { } running ? Text(running["id"]) : "";
            var back = 0;
            foreach (var (file, t) in tickets.Where(t => Text(t.Ticket["phase"]) == "batched"))
            {
                Reset(t);
                File.WriteAllText(file, t.ToJsonString());
                back++;
            }
            File.Delete(batchFile);
            var line = $"the batch {Short(id)} on the check editor left the check queue: {why}, so its {back} call{(back == 1 ? "" : "s")} still in the queue wait{(back == 1 ? "s" : "")} again";
            output.WriteLine(line);
            Logged(queue, now, line);
        }
        var head = tickets.FirstOrDefault(t => Text(t.Ticket["phase"]) != "done");
        var whose = head.Ticket is { } first ? $"; {Text(first["what"])} of {Text(first["worker"])} is first in the queue" : "";
        if (head.Ticket is { } turn && Text(turn["phase"]) == "packages" && turn["packagesStarted"] is not null)
        {
            turn.Remove("packagesStarted");
            File.WriteAllText(head.File, turn.ToJsonString());
            var line = $"the package resolve {Text(turn["what"])} of {Text(turn["worker"])} waited on was forgotten: {why}, so its next call asks it again";
            output.WriteLine(line);
            if (Directory.Exists(queue)) Logged(queue, now, line);
        }
        if (File.Exists(compileFile))
        {
            try { File.Delete(compileFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var line = $"the compile request kept for the check editor was forgotten: {why}, so the next call asks it again of the editor then up{whose}";
            output.WriteLine(line);
            if (Directory.Exists(queue)) Logged(queue, now, line);
        }
    }

    /// <summary>Lets go at once of what a worker's worktree holds in its repository's check queue, as worker-stop and order-cancel end
    /// its worker, so no call behind waits on a call no one will make again: every ticket of tree leaves the queue, each with a line in
    /// the queue's log saying why, and the running batch leaves too when none of its calls is left, or when one of tree's tickets was in
    /// it and no live process runs it and none holds its lease, as when the stopped worker's own call ran it; its other calls then wait
    /// again and are gathered anew by the next call. A batch another live call runs goes on without tree's calls. Returns the lines
    /// said, none when tree held nothing there; tree must still stand, so call it before the worktree is removed.</summary>
    public static IReadOnlyList<string> ReleaseWorker(string tree, string why)
    {
        try
        {
            var folder = Norm(tree);
            if (!Directory.Exists(folder) || MainOf(folder) is not { } main) return [];
            var queue = Path.Combine(StateDir(), "unity-check", Key(main));
            if (!Directory.Exists(queue)) return [];
            using (Hold(main))
                return ReleaseWorkerIn(queue, folder, DateTimeOffset.Now, why, (pid, started) => OrcaSeat.Runs(pid, started), () => DriveLease.Held(main));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return [$"the check queue's share of {tree} was not let go: {ChatWindow.Line(e.Message)}"];
        }
    }

    /// <summary>ReleaseWorker on the queue folder queue, the caller holding the queue's lock: runs says whether a process of that id
    /// started then still runs, and leased whether a process holds the running batch's lease now.</summary>
    public static List<string> ReleaseWorkerIn(string queue, string tree, DateTimeOffset now, string why, Func<int, DateTimeOffset, bool> runs, Func<bool> leased)
    {
        var said = new List<string>();
        var tickets = Tickets(queue);
        var batchFile = BatchFile(queue);
        var running = ReadObject(batchFile);
        var id = running is null ? null : Text(running["id"]);
        var wasIn = false;
        bool Same(string worker) => worker.Length > 0 && string.Equals(Norm(worker), Norm(tree), StringComparison.OrdinalIgnoreCase);
        foreach (var (file, t) in tickets)
        {
            if (!Same(Text(t["worker"]))) continue;
            if (id is not null && Text(t["phase"]) == "batched" && Text(t["batch"]) == id) wasIn = true;
            File.Delete(file);
            var line = $"the queued {Text(t["what"])} of {Text(t["worker"])} left the check queue: {why}";
            said.Add(line);
            Logged(queue, now, line);
        }
        if (running is null || id is null) return said;
        var rest = tickets.Where(t => File.Exists(t.File) && Text(t.Ticket["phase"]) == "batched" && Text(t.Ticket["batch"]) == id).ToList();
        var driven = Int(running["runner"]) is > 0 and var pid && DateTimeOffset.TryParse(Text(running["runnerStarted"]), out var born) && runs(pid, born);
        if (rest.Count > 0 && !(wasIn && !driven && !leased())) return said;
        foreach (var (file, t) in rest)
        {
            Reset(t);
            File.WriteAllText(file, t.ToJsonString());
        }
        File.Delete(batchFile);
        var left = rest.Count == 0
            ? $"the batch {Short(id)} on the check editor left the check queue: none of its calls is left in the queue, since {why}"
            : $"the batch {Short(id)} on the check editor left the check queue: no live process runs it once {why}, so its {rest.Count} other call{(rest.Count == 1 ? "" : "s")} wait{(rest.Count == 1 ? "s" : "")} again";
        said.Add(left);
        Logged(queue, now, left);
        return said;
    }

    /// <summary>Closes every hidden editor nst started on folder or on a Unity project inside it, as unity-close does, before the
    /// worktree folder is cleared; writes nothing when there is none.</summary>
    public static void CloseIn(TextWriter output, string folder)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var found = AllNstEditors().Where(e => Within(e.Project, root)).ToList();
        if (found.Count == 0) return;
        foreach (var (pid, project) in found) Quit(output, project, pid);
        output.WriteLine(FreeLine());
    }

    /// <summary>When memory is short for a start on project: closes every hidden editor nst started whose checkout lies in a linked
    /// worktree that no Queued, Handing or Handed order and no Orca tab with an agent stands in, one line each; returns how many went.</summary>
    static int CloseIdle(TextWriter output, string project)
    {
        var editors = AllNstEditors().Where(e => !string.Equals(e.Project, project, StringComparison.OrdinalIgnoreCase)).ToList();
        if (editors.Count == 0) return 0;
        if (Busy(output) is not { } busy) return 0;
        var closed = 0;
        foreach (var (pid, other) in editors)
        {
            if (WorktreeOf(other) is not { } tree) continue;
            // The repository's resident check editor is never closed for memory: it is the one that always runs.
            if (IsCheckProject(other)) continue;
            if (busy.Any(b => Within(b, tree) || Within(tree, b))) continue;
            output.WriteLine($"memory is short, so the editor nst started on {other} (pid {pid}) is closed: its worktree {tree} has no working order or worker");
            if (Quit(output, other, pid)) closed++;
        }
        return closed;
    }

    /// <summary>The folders work stands in: each Queued, Handing or Handed order's folder in every order journal under nst's state,
    /// and each folder of an Orca terminal an agent runs in; null after one line saying why when Orca's terminals cannot be listed,
    /// so no editor is closed on a guess.</summary>
    static List<string>? Busy(TextWriter output)
    {
        var folders = new List<string>();
        foreach (var (_, journal) in OrderJournal.Earlier(""))
        {
            try { folders.AddRange(journal.Records().Where(r => r.State is OrderState.Queued or OrderState.Handing or OrderState.Handed).Select(r => Norm(r.Folder))); }
            catch (InvalidOperationException e) { output.WriteLine($"an order journal could not be read, so no idle editor is closed: {e.Message}"); return null; }
        }
        try
        {
            var orca = new OrcaCli(OrcaCli.Installed, Settings.Positive("HerdrTimeoutMs"));
            foreach (var t in OrcaCli.Items(orca.Call("terminal", "list"), "terminals"))
            {
                var path = OrcaCli.Text(t, "worktreePath");
                var agent = t["agentIdentity"] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : t["agentIdentity"] is null ? "" : "agent";
                if (path.Length > 0 && agent.Length > 0) folders.Add(Norm(path));
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            output.WriteLine($"Orca's terminals could not be listed, so no idle editor is closed: {e.Message}");
            return null;
        }
        return folders;
    }

    static string Norm(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    /// <summary>Whether path is root or lies inside it.</summary>
    static bool Within(string path, string root) =>
        string.Equals(path, root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>The linked worktree project lies in: the nearest folder up from it whose .git is a file, or null when the nearest
    /// .git is a repository's own folder or there is none.</summary>
    static string? WorktreeOf(string project)
    {
        for (var dir = new DirectoryInfo(project); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (File.Exists(git)) return Norm(dir.FullName);
            if (Directory.Exists(git)) return null;
        }
        return null;
    }

    /// <summary>Every running Unity editor nst started, with the project it opened: each whose command line logs to nst's own logs folder.</summary>
    static List<(int Pid, string Project)> AllNstEditors()
    {
        var logs = $"-logFile \"{Path.Combine(StateDir(), "unity-logs")}{Path.DirectorySeparatorChar}";
        const string opens = "-projectPath \"";
        var found = new List<(int, string)>();
        foreach (var process in Process.GetProcessesByName("Unity"))
            using (process)
            {
                var line = CommandLine(process.Id);
                if (!line.Contains(logs, StringComparison.OrdinalIgnoreCase)) continue;
                var at = line.IndexOf(opens, StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                var start = at + opens.Length;
                var end = line.IndexOf('"', start);
                if (end <= start) continue;
                found.Add((process.Id, Norm(line[start..end])));
            }
        return found;
    }

    /// <summary>Ends the editor pid nst started on project: asks its pipeline server to quit, waits UnityCloseWaitMs, and ends the
    /// process when it has not gone; one line per step. False when it could not be ended.</summary>
    static bool Quit(TextWriter output, string project, int pid)
    {
        var asked = false;
        if (Up(project) is { } server && server.Pid == pid)
        {
            using var http = new HttpClient { Timeout = QuitAskTimeout };
            var reply = Exec(http, server, "script eval", new JsonObject { ["code"] = QuitCode, ["timeout"] = 10 });
            asked = true;
            var said = reply is null ? "no answer, as when it ends before answering"
                : reply["success"] is JsonValue ok && ok.TryGetValue<bool>(out var yes) && yes ? "it answered that it quits" : Said(reply);
            output.WriteLine($"asked the pipeline server of the editor nst started on {project} (pid {pid}, port {server.Port}) to quit: {said}");
        }
        else output.WriteLine($"the editor nst started on {project} (pid {pid}) has no pipeline server up, so its process is ended without asking");
        var wait = Settings.Positive("UnityCloseWaitMs");
        try
        {
            using var editor = Process.GetProcessById(pid);
            if (asked && editor.WaitForExit(wait)) { output.WriteLine($"the editor (pid {pid}) quit"); return true; }
            editor.Kill(entireProcessTree: true);
            if (!editor.WaitForExit(EndWaitMs)) { output.WriteLine($"the editor (pid {pid}) was told to end but still runs after {EndWaitMs / 1000} s"); return false; }
            output.WriteLine(asked ? $"the editor (pid {pid}) had not quit within {wait / 1000} s, so its process was ended" : $"the editor (pid {pid}) was ended");
            return true;
        }
        catch (ArgumentException) { output.WriteLine($"the editor (pid {pid}) is gone"); return true; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (!Runs(pid)) { output.WriteLine($"the editor (pid {pid}) is gone"); return true; }
            output.WriteLine($"the editor (pid {pid}) could not be ended: {e.Message}");
            return false;
        }
    }

    /// <summary>The physical memory free now in MB, or null when Windows does not say.</summary>
    static ulong? FreeMb()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) ? memory.AvailPhys / (1024 * 1024) : null;
    }

    static string FreeLine() => FreeMb() is { } free ? $"{free} MB of memory is free now" : "the free memory could not be read";
}
