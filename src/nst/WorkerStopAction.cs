using System.Runtime.Versioning;

namespace Nst;

public static partial class WorkerStop
{
    /// <summary>How long the record of a stopped worker stays taken after its agent ended, at least: the thread that hired it looks
    /// every half second whether its agent runs, and tries once to take the record.</summary>
    const int HoldMs = 1500;

    [NstAction("worker-stop", "stop one worker you hired, at once, without cancelling its order: tab is the tab name the worker call answered with, such as producer-worker-022644-24 or consumer-worker-021728-113; reason, why, in a sentence. Its nst agent, the claude in its tab and the hidden Unity editor nst started in its worktree end, its tab closes, and a worker still waiting in the worker queue leaves it; its tickets in a Unity check queue leave it at once, each with a line, and a batch on the check editor that one of them was in lets go of the turn when no live process runs it then, as when its own call ran it, its other calls waiting again, while the resident check editor is untouched. Its commits stay on its branch, and what it committed since it was hired is printed, on which branch and which commits are on origin. The uncommitted files of a worktree made for it are kept as order-cancel keeps them: the files under the Unity editor's own folders (Library, Temp, Logs, UserSettings, obj) are dropped, every other one is moved, keeping its path, under the order's <id>_left when its record names an order, else under Home's tmp/orders/<session>/stopped_left/<worktree name>, the assets and settings the editor may have rewritten by itself under editor_rewrites/ there, with a patch of every tracked change as tracked.patch, the place printed, and the worktree is removed, its branch kept; a worker in a folder that is no worktree made for it, as a producer's worker in a checkout, has only its processes ended and its tab closed, no file moved, and the output says the folder is left as it stands, with its git status. The order is untouched: its other workers and its consumer main go on. Instead of an answer, the tab that hired the worker gets one line, nst: the worker in the <tab> tab was stopped: <reason>, with its commits and where its files went, and its record is closed as delivered, so no sweep delivers or clears it again; when no tab of the one that hired it takes the line, the record keeps it and the next sweep delivers it. The tab that hired the worker, as its record's parent names it, and the producer may stop it: a consumer main or a worker naming a worker another tab hired is refused in one line; a tab name no record holds is refused in one line that names the workers that run now; a worker that already ended, or whose answer was delivered, is said so and ends 0. To take back a whole order with all its workers use order-cancel", 3)]
    public static int Stop(TextWriter output, string tab, string reason)
    {
        var machine = Settings.Machine();
        var session = AgentPanes.SessionName(AgentPanes.Home(machine, Environment.CurrentDirectory));
        var role = OwnHand.Role();
        try
        {
            var orca = OrcaCli.Of(machine);
            var files = AgentFiles.Of(machine);
            var (caller, id) = OperatingSystem.IsWindows() ? Caller(files, role) : (null, null);
            return Stop(output, session, tab, reason, role, caller, Real(orca, files, machine, session, caller, id));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"nst: worker-stop failed: {ChatWindow.Line(e.Message)}");
            return 1;
        }
    }

    /// <summary>The folder the uncommitted files of a stopped worker with no order are moved into: stopped_left beside swept_left, in
    /// Home's tmp/orders/(session), else beside the session's order journal.</summary>
    public static string StoppedLeft(string session)
    {
        var swept = OrcaWorkerRecords.SweptLeft(session);
        return Path.GetFileName(swept) == "swept_left" && Path.GetDirectoryName(swept) is { Length: > 0 } dir
            ? Path.Combine(dir, "stopped_left")
            : Path.ChangeExtension(OrderJournal.Of(session), ".stopped_left");
    }

    /// <summary>The label of the tab of the nst agent session this process runs under, as a worker's record names its parent, and that
    /// session's id: a consumer main's label is its repository's, a plain consumer's is made of its session id; null for any other.</summary>
    [SupportedOSPlatform("windows")]
    static (string? Label, string? Id) Caller(AgentFiles files, string? role)
    {
        if (role is null) return (null, null);
        try
        {
            var snapshot = ShellChildren.Snapshot();
            foreach (var pid in ShellChildren.Above(snapshot, Environment.ProcessId, ShellChildren.Born))
            {
                if (files.Session((int)pid) is not { } id) continue;
                if (role == AgentPanes.ConsumerMainRole) return (OrcaChain.MainLabel(OrcaPlaces.Checkout(Environment.CurrentDirectory) ?? Environment.CurrentDirectory), id);
                var head = id.Substring(0, Math.Min(8, id.Length));
                if (role == AgentPanes.ConsumerTab) return ("consumer-" + head, id);
                return (null, id);
            }
        }
        catch (InvalidOperationException) { }
        return (null, null);
    }

    /// <summary>The hooks that act on this machine, for the session's records, with the calling tab's label and session id.</summary>
    static WorkerStopHooks Real(IOrca orca, AgentFiles files, IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string session, string? caller, string? callerId)
    {
        string? Folder(WorkerRecord r)
        {
            if (r.Worktree is { Length: > 0 } tree) return tree;
            try
            {
                foreach (var t in OrcaCli.Items(orca.Call("terminal", "list"), "terminals"))
                {
                    var same = r.Handle.Length > 0 ? OrcaCli.Text(t, "handle") == r.Handle : OrcaCli.Text(t, "title") == r.Label;
                    if (same && OrcaCli.Text(t, "worktreePath") is { Length: > 0 } path) return path;
                }
            }
            catch (InvalidOperationException) { }
            return null;
        }
        // What the stopped worker's worktree held in its repository's check queue, let go once its agent ended.
        var released = new List<string>();
        int EndAgent(WorkerRecord r)
        {
            // Only an editor in a worktree made for the worker is its own; a checkout's editor, and the resident check editor, stay.
            if (r.Worktree is { } tree && Directory.Exists(tree) && OperatingSystem.IsWindows())
            {
                try { UnityActions.CloseIn(TextWriter.Null, tree); }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
            }
            var ended = r.Session.Length > 0 ? OrcaWorkerRecords.EndAgent(r.Session) : 0;
            // Its calls in the check queue leave it now, and a batch its own call ran lets go of the turn, so no call behind waits on
            // calls no one makes again; this runs before its worktree is cleared, while the worktree still names its repository.
            if (r.Worktree is { } own && Directory.Exists(own) && OperatingSystem.IsWindows()) released.AddRange(UnityActions.ReleaseWorker(own, $"its worker {r.Label} was stopped"));
            return ended;
        }
        string Files(WorkerRecord r, string? folder)
        {
            if (r.Worktree is { Length: > 0 } tree)
            {
                if (!Directory.Exists(tree)) return $"its worktree {tree} was gone already, so no file was moved";
                var left = r.Order > 0 ? WorkerOrder.LeftFolder(session, r.Order) : StoppedLeft(session);
                var (removed, note) = WorkerOrder.Finish(orca, tree, left);
                if (removed) WorkerOrder.Forget(session, tree);
                // A worktree that stays is the order's, which clears it when it ends.
                else WorkerOrder.Keep(session, r.Order, tree);
                return $"its worktree {tree}: {note}";
            }
            if (folder is null || !Directory.Exists(folder)) return "the folder it worked in is not known, since its tab was gone already, so no file was moved";
            var lead = $"its folder {folder} is no worktree made for it, so nst moved no file and left it as it stands: ";
            if (WorkerOrder.Status(folder) is not { } entries) return lead + "git status could not be read there";
            if (entries.Count == 0) return lead + "git status shows no uncommitted file";
            var more = entries.Count > 20 ? $", and {entries.Count - 20} more" : "";
            var plural = entries.Count == 1 ? "" : "s";
            return lead + $"git status shows {entries.Count} uncommitted file{plural}, its own or another's: "
                + string.Join(", ", entries.Take(20).Select(e => e.Code.Trim() + " " + e.Path)) + more;
        }
        Action<string>? Reach(string parent)
        {
            if (parent == OrcaWorkerRecords.ProducerParent) return OrcaSeat.Live(session) is null ? null : line => OrcaSeat.Post(session, line);
            // The tab that calls is the one that hired the worker: the line goes to its own session's inbox.
            if (caller == parent && callerId is { Length: > 0 } own) return line => OrcaSeat.Drop(OrcaSeat.Inbox(files, own), line);
            if (Handoff.InOrca(session, machine) is { } tabs && tabs.Find(parent) is OrcaAgent agent && agent.Running() && agent.Session is { Length: > 0 } id)
                return line => OrcaSeat.Drop(OrcaSeat.Inbox(files, id), line);
            return null;
        }
        string? Work(WorkerRecord r, string? folder)
        {
            if (folder is null || !Directory.Exists(folder) || ConsumerWork.Of(folder, r.Started) is not { } did) return null;
            return r.Worktree is null ? did + "\nthat folder is shared, so a commit made there since it was hired may be another's" : did;
        }
        return new(
            r => r.Session.Length == 0 || new OrcaAgent(r.Handle, r.Session, files).Running(),
            Folder,
            Work,
            EndAgent,
            r => OrcaWorkerRecords.Close(orca, r),
            Files,
            label => [.. (OperatingSystem.IsWindows() ? WorkerGate.DropWorker(label) : Array.Empty<string>()), .. released],
            Reach,
            HoldMs);
    }
}
