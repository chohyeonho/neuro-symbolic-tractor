using System.Diagnostics;
using System.Globalization;

namespace Nst;

/// <summary>What worker-stop does to the machine, each step a hook, so its rule is tried with no real tab or process: whether the
/// worker's agent still runs; the folder it works in; what it committed there since it was hired; the ending of its hidden Unity editor,
/// its nst agent and the claude under it, returning how many agents ended; the closing of its tab; what becomes of its files, given the
/// folder, as one line; the taking of its waiting ticket out of the worker queue; how a line reaches the tab labelled by a parent, null
/// when no such tab takes one; and how long the record stays taken after the agent ended, so the thread of an nst from before that
/// hired it finds the record taken and delivers nothing of its own.</summary>
public sealed record WorkerStopHooks(
    Func<WorkerRecord, bool> Running,
    Func<WorkerRecord, string?> Folder,
    Func<WorkerRecord, string?, string?> Work,
    Func<WorkerRecord, int> EndAgent,
    Action<WorkerRecord> CloseTab,
    Func<WorkerRecord, string?, string> Files,
    Func<string, IReadOnlyList<string>> Unqueue,
    Func<string, Action<string>?> Reach,
    int HoldMs);

/// <summary>The stopping of one hired worker at once, its order untouched: order-cancel takes back a whole order with every worker of
/// it, and a worker hired for no order had no name to be ended by, so the producer could not stop the one worker it meant (order 293).</summary>
public static partial class WorkerStop
{
    /// <summary>The line the tab that hired a stopped worker gets instead of its answer.</summary>
    public static string Line(string label, string reason, string task, string? work, string files) =>
        $"nst: the worker in the {label} tab was stopped: {reason}\nIt gave no answer; hand its task again with worker when the work is still wanted.\n"
        + (work is null ? "" : $"Its commits until it was stopped: {work}\n")
        + $"Its files: {files}\n\nIts task was:\n{task}";

    static string Of(WorkerRecord r) => r.Order > 0 ? $" for order {r.Order.ToString(CultureInfo.InvariantCulture)}" : "";

    /// <summary>Stops the worker in the tab labelled tab of session for reason, as the action says, through hooks; role is the nst agent
    /// role of the session that calls, null for the owner's own call, and caller the label of that session's tab as a worker's record
    /// names its parent, null when it is not known. Prints what it did and returns the action's code.</summary>
    public static int Stop(TextWriter output, string session, string tab, string reason, string? role, string? caller, WorkerStopHooks hooks)
    {
        tab = tab.Trim();
        reason = ChatWindow.Line(reason).Trim();
        if (tab.Length == 0 || reason.Length == 0)
        {
            output.WriteLine("nst: worker-stop refused, nothing was stopped: give the worker's tab name and the reason it is stopped");
            return 1;
        }
        var free = role is null || role == AgentPanes.ProducerTab;
        var all = OrcaWorkerRecords.All(session);
        var at = all.Where(a => a.Record.Label == tab).ToList();
        if (at.Count == 0)
        {
            // A worker an nst from before still holds in the worker queue has a ticket and no record yet.
            if (free && hooks.Unqueue(tab) is { Count: > 0 } queued)
            {
                foreach (var note in queued) output.WriteLine($"worker [{tab}]: {ChatWindow.Line(note)}");
                return 0;
            }
            var run = all.Where(a => !a.Record.Delivered).Select(a => $"{a.Record.Label} (hired by {a.Record.Parent}{Of(a.Record)})").ToList();
            var names = run.Count == 0 ? "none" : string.Join(", ", run);
            output.WriteLine($"nst: worker-stop refused, nothing was stopped: no worker record names the tab {tab}; the workers that run now: {names}");
            return 1;
        }
        var (r, taken, _) = at.First();
        if (!free && caller != r.Parent)
        {
            var who = caller ?? $"a {role} agent";
            output.WriteLine($"nst: worker-stop refused, nothing was stopped: the worker {tab} was hired by {r.Parent}, and this session is {who}; only the tab that hired a worker and the producer stop it");
            return 1;
        }
        if (r.Delivered)
        {
            output.WriteLine($"worker [{tab}]: it had already ended and its line was delivered to {r.Parent}, so nothing was stopped");
            return 0;
        }
        if (taken || !hooks.Running(r) || !OrcaWorkerRecords.Claim(session, tab))
        {
            output.WriteLine($"worker [{tab}]: it had already ended, so nothing was stopped; its line comes to {r.Parent} from the nst that hired it, else from the next sweep");
            return 0;
        }
        string files;
        string? work = null;
        int ended;
        var clock = Stopwatch.StartNew();
        try
        {
            var folder = hooks.Folder(r);
            try { work = hooks.Work(r, folder); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { work = "not read: " + ChatWindow.Line(e.Message); }
            ended = hooks.EndAgent(r);
            clock.Restart();
            try { hooks.CloseTab(r); }
            catch (Exception e) when (e is InvalidOperationException or IOException) { }
            try { files = hooks.Files(r, folder); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { files = $"nst could not clear {folder}, so it stays as it is: {ChatWindow.Line(e.Message)}"; }
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // The record goes back as it was, so the thread that hired the worker or a sweep still settles it.
            OrcaWorkerRecords.Stopped(session, r, r.Line, false);
            output.WriteLine($"nst: worker-stop failed on the worker {tab}: {ChatWindow.Line(e.Message)}");
            return 1;
        }
        var queue = hooks.Unqueue(tab);
        var line = Line(tab, reason, r.Task, work, files);
        // The thread of the nst that hired it tries once to take the record when it sees the agent gone; it stays taken until then.
        var wait = hooks.HoldMs - clock.ElapsedMilliseconds;
        if (wait > 0) Thread.Sleep((int)wait);
        Action<string>? to = null;
        string? missed = null;
        try { to = hooks.Reach(r.Parent); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { missed = ChatWindow.Line(e.Message); }
        if (to is not null)
        {
            try { to(line); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { missed = ChatWindow.Line(e.Message); to = null; }
        }
        OrcaWorkerRecords.Stopped(session, r, line, to is not null);
        var plural = ended == 1 ? "" : "es";
        output.WriteLine($"worker [{tab}]: stopped: {reason}");
        output.WriteLine($"worker [{tab}]: hired by {r.Parent}{Of(r)}; {ended} process{plural} of its nst agent ended, with the claude under it, and its tab closed");
        if (work is not null) foreach (var l in work.Split('\n')) output.WriteLine($"worker [{tab}]: its work: {ChatWindow.Line(l)}");
        output.WriteLine($"worker [{tab}]: its files: {ChatWindow.Line(files)}");
        foreach (var note in queue) output.WriteLine($"worker [{tab}]: {ChatWindow.Line(note)}");
        if (r.Order > 0) output.WriteLine($"worker [{tab}]: order {r.Order} is untouched: its other workers and its consumer main go on; nst reverted nothing");
        else output.WriteLine($"worker [{tab}]: no order was touched; nst reverted nothing");
        if (to is not null) output.WriteLine($"worker [{tab}]: the line that it was stopped was delivered to {r.Parent}, and its record is closed as delivered");
        else
        {
            var why = missed is null ? "" : $" ({missed})";
            output.WriteLine($"worker [{tab}]: no tab of {r.Parent} took the line that it was stopped{why}; its record keeps the line, and the next sweep delivers it to a tab of {r.Parent}");
        }
        return 0;
    }
}
