using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>One worker run in an Orca tab as nst keeps it on disk until its answer is delivered: the worker's label, its Orca terminal,
/// its nst agent session, its worktree (null for a producer's worker), its whole task, the label of the main that hired it, when it
/// started, whether its line was delivered, the process that hired it (whose thread delivers the line while it runs), and the line once
/// a sweep cleared the worker but found no tab of its parent to take it, and the order its main worked on when it hired it, 0 when
/// none was known, as for a producer's worker.</summary>
public sealed record WorkerRecord(string Label, string Handle, string Session, string? Worktree, string Task, string Parent,
    DateTimeOffset Started, bool Delivered, int OwnerPid, DateTimeOffset OwnerStarted, string? Line, long Order = 0);

/// <summary>The records of the workers in Orca tabs of one agents' session, one JSON file each beside the session's tab files, so a
/// worker whose main's process ended or restarted while it worked still has its answer delivered and its tab and worktree cleared: the
/// thread that hired it does that while its process runs, and a sweep does it once that process is gone.</summary>
public static class OrcaWorkerRecords
{
    /// <summary>The parent label of a producer main's worker.</summary>
    public const string ProducerParent = "producer";

    /// <summary>The start of every consumer worker's tab label.</summary>
    public const string WorkerLead = "consumer-worker-";

    /// <summary>How often the producer and each consumer main sweep, at most.</summary>
    public const int SweepMs = 30000;

    /// <summary>How long a record a sweep took stays taken before another sweep may take it, as when the sweeping process ended.</summary>
    static readonly TimeSpan StaleClaim = TimeSpan.FromMinutes(10);

    const string Claimed = ".taken";

    /// <summary>The folder of the worker records of the agents' session.</summary>
    public static string Folder(string session) => Path.ChangeExtension(OrderJournal.Of(session), ".orca-workers");

    static string FileOf(string session, string label) => Path.Combine(Folder(session), label + ".json");

    /// <summary>The folder Orca makes its worktrees under.</summary>
    public static string Workspaces => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "orca", "workspaces");

    /// <summary>A new record of worker label, hired by this process for parent while it works on order, 0 when none is known.</summary>
    public static WorkerRecord New(string label, string session, string? worktree, string task, string parent, long order = 0)
    {
        using var me = Process.GetCurrentProcess();
        return new(label, "", session, worktree, task, parent, DateTimeOffset.Now, false, me.Id, new DateTimeOffset(me.StartTime), null, order);
    }

    // The order a worker is for is the one its worker call names (WorkerOrder.Of), never the earliest order out on its main: a main
    // holds several orders at once, and that guess kept a worker with an order it was not for, so that order's end ended it.

    /// <summary>Ends every worker whose record names order and that is still out, and one whose record names no order that the order's main hired while it held the order, as the comment below says: its hidden Unity editor closes, its nst agent and the claude under it
    /// are ended, its tab closes and its worktree is cleared as an answered worker's, and its record is dropped, so the thread that hired
    /// it delivers nothing more; then its waiting tickets leave the worker queue. A worktree that holds work stays and goes into kept with
    /// why. Returns a line per worker ended and per ticket taken back.</summary>
    /// <remarks>A record a thread or a sweep has taken is being delivered, its worker done, and is left to it.</remarks>
    public static IReadOnlyList<string> EndOrder(IOrca orca, string session, long order, List<(string Tree, string Why)> kept)
    {
        var notes = new List<string>();
        if (order <= 0) return notes;
        string? left = null;
        // A record whose order names this order is ended. A record with no order is this order's too when the order's main hired it while it worked on this order, between its hand and
        // now, its close, and no other order of that main, still open, had been handed by then, so it can be no other's; when one was,
        // it is cleared only once its answer was delivered, never ended by a guess.
        OrderRecord? of = null;
        List<OrderRecord> others = [];
        try
        {
            var records = new OrderJournal(OrderJournal.Of(session)).Records();
            of = records.LastOrDefault(x => x.Id == order);
            if (of is not null) others = [.. records.Where(x => x.Id != order && (x.Tab ?? $"consumer-{x.Id}") == (of.Tab ?? $"consumer-{of.Id}") && Open.Contains(x.State))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        var main = of is null ? null : of.Tab ?? $"consumer-{of.Id}";
        bool Unnamed(WorkerRecord r) => r.Order == 0 && of?.HandedAt is { } handed && r.Parent == main && r.Started >= handed && r.Started <= DateTimeOffset.Now;
        bool Sure(WorkerRecord r) => !others.Any(x => x.HandedAt is { } at && at <= r.Started);
        foreach (var (r, taken, _) in All(session))
        {
            if (taken) continue;
            var mine = r.Order == order || Unnamed(r) && Sure(r);
            if (r.Delivered && (mine || Unnamed(r)))
            {
                // Its answer was delivered already; what of its tab and worktree still stands is cleared, and its record dropped.
                if (!Claim(session, r.Label)) continue;
                var stays = Clear(orca, session, r);
                if (stays is not null && r.Worktree is { } w) kept.Add((w, stays));
                Drop(session, r.Label);
                notes.Add($"the worker {r.Label} of order {order}, whose answer was delivered: its tab closed" + (r.Worktree is null ? "" : $", its worktree {r.Worktree}: {stays ?? "removed"}"));
                continue;
            }
            if (!mine || r.Delivered || !Claim(session, r.Label)) continue;
            var tree = r.Worktree is { } t && Directory.Exists(t) ? t : null;
            if (tree is not null && OperatingSystem.IsWindows())
            {
                try { UnityActions.CloseIn(TextWriter.Null, tree); }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
            }
            var ended = r.Session.Length > 0 ? EndAgent(r.Session) : 0;
            // Its calls in the check queue leave it now, and a batch its own call ran lets go of the turn, before its worktree is cleared.
            if (tree is not null && OperatingSystem.IsWindows()) notes.AddRange(UnityActions.ReleaseWorker(tree, $"its worker {r.Label} ended with order {order}"));
            try { Close(orca, r); }
            catch (Exception e) when (e is InvalidOperationException or IOException) { }
            // The order ended, so its worker's worktree is cleared even when it holds uncommitted files: the editor's own rewrites are
            // dropped and every other file moved under the order's left folder, so no worktree stays without a tab.
            string? why = null;
            if (tree is not null)
            {
                try
                {
                    var (removed, note) = WorkerOrder.Finish(orca, tree, left ??= WorkerOrder.LeftFolder(session, order));
                    why = note;
                    if (removed) WorkerOrder.Forget(session, tree);
                }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { why = "it stays: " + ChatWindow.Line(e.Message); }
                if (why is not "removed") kept.Add((tree, why));
            }
            // Dropped, not marked delivered, so the thread that hired it finds no record to take and delivers nothing more.
            Drop(session, r.Label);
            notes.Add($"the worker {r.Label} of order {order}: {ended} process{(ended == 1 ? "" : "es")} of its nst agent ended, its tab closed"
                + (tree is null ? "" : $", its worktree {tree}: {why}"));
        }
        // The worktrees the order's earlier workers left with uncommitted files after they answered are cleared the same way.
        notes.AddRange(WorkerOrder.EndOrder(orca, session, order, kept));
        if (OperatingSystem.IsWindows()) notes.AddRange(WorkerGate.DropOrder(order));
        return notes;
    }

    /// <summary>Appends to o's result document, made when it is missing, a ## 남은 worktree section naming each worktree of o's workers
    /// that stayed with why, one a line, so the reader knows what is left to clear; none is no section.</summary>
    public static void LeftWorkers(OrderRecord o, IReadOnlyList<(string Tree, string Why)> kept)
    {
        if (kept.Count == 0 || (o.Report ?? o.Document) is not { Length: > 0 } document || Path.GetDirectoryName(document) is not { } dir || !Directory.Exists(dir)) return;
        var text = new StringBuilder("\n\n## 남은 worktree\n\n");
        foreach (var (tree, why) in kept) text.Append(tree).Append(": ").Append(why).Append('\n');
        try { File.AppendAllText(document, text.ToString(), new UTF8Encoding(false)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Ends, with every process under it, the nst agent whose command line names session id, the one a worker's tab runs, so
    /// its claude ends too; returns how many such agents it ended.</summary>
    public static int EndAgent(string id)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var ended = 0;
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    var line = UnityActions.CommandLine(p.Id);
                    if (!line.Contains(id, StringComparison.OrdinalIgnoreCase) || !line.Contains(" agent ", StringComparison.OrdinalIgnoreCase)) continue;
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(10000);
                    ended++;
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        return ended;
    }

    /// <summary>Writes record r, whole; false when the disk took nothing.</summary>
    public static bool Put(string session, WorkerRecord r) => Write(FileOf(session, r.Label), r);

    static bool Write(string file, WorkerRecord r)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var o = new JsonObject
            {
                ["label"] = r.Label, ["handle"] = r.Handle, ["session"] = r.Session, ["worktree"] = r.Worktree, ["task"] = r.Task,
                ["parent"] = r.Parent, ["started"] = r.Started.ToString("O", CultureInfo.InvariantCulture), ["delivered"] = r.Delivered,
                ["ownerPid"] = r.OwnerPid, ["ownerStarted"] = r.OwnerStarted.ToString("O", CultureInfo.InvariantCulture), ["line"] = r.Line, ["order"] = r.Order,
            };
            var next = $"{file}.{Guid.NewGuid():N}.partial";
            File.WriteAllText(next, o.ToJsonString(), new UTF8Encoding(false));
            File.Move(next, file, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static WorkerRecord? Read(string file)
    {
        try
        {
            if (Settings.Json(File.ReadAllText(file)) is not JsonObject o) return null;
            string? Text(string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            DateTimeOffset Time(string name) =>
                DateTimeOffset.TryParse(Text(name), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : DateTimeOffset.MinValue;
            var delivered = o["delivered"] is JsonValue d && d.TryGetValue<bool>(out var yes) && yes;
            var pid = o["ownerPid"] is JsonValue p && p.TryGetValue<int>(out var n) ? n : 0;
            var order = o["order"] is JsonValue w && w.TryGetValue<long>(out var id) ? id : 0;
            return new(Text("label") ?? "", Text("handle") ?? "", Text("session") ?? "", Text("worktree"), Text("task") ?? "", Text("parent") ?? "",
                Time("started"), delivered, pid, Time("ownerStarted"), Text("line"), order);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>Every record of the session, each with whether a sweep or a thread has taken it and when its file was written.</summary>
    public static IReadOnlyList<(WorkerRecord Record, bool Taken, DateTime Written)> All(string session)
    {
        var folder = Folder(session);
        if (!Directory.Exists(folder)) return [];
        var all = new List<(WorkerRecord, bool, DateTime)>();
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var taken = file.EndsWith(".json" + Claimed, StringComparison.OrdinalIgnoreCase);
            if (!taken && !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            if (Read(file) is { Label.Length: > 0 } r) all.Add((r, taken, File.GetLastWriteTime(file)));
        }
        return all;
    }

    /// <summary>Takes record label for whoever delivers its line, so the hiring thread and a sweep never both deliver it; false when
    /// another took it first or it is gone.</summary>
    public static bool Claim(string session, string label)
    {
        var file = FileOf(session, label);
        try
        {
            File.Move(file, file + Claimed);
            File.SetLastWriteTime(file + Claimed, DateTime.Now);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Puts a taken record back, as r now stands, for the next sweep.</summary>
    static void Release(string session, WorkerRecord r)
    {
        var file = FileOf(session, r.Label);
        if (!Write(file + Claimed, r)) return;
        try { File.Move(file + Claimed, file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Marks the taken record label delivered and puts it back, so a sweep and the end of its order know its answer was
    /// delivered: its tab is no agent at work, and what of its tab or worktree still stands is cleared; a sweep drops it once its tab
    /// and worktree are gone.</summary>
    public static void Done(string session, string label)
    {
        var file = FileOf(session, label);
        var taken = file + Claimed;
        if (Read(taken) is { } r && Write(taken, r with { Delivered = true }))
        {
            try { File.Move(taken, file, overwrite: true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        try { File.Delete(taken); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Takes record label for the thread that hired its worker, as Claim does, unless it is delivered already, as one
    /// worker-stop closed, which is put back and not taken; Line is the line the record holds already, as a stopped worker's whose
    /// parent had no tab to take it, which the thread then delivers as it is.</summary>
    public static (bool Taken, string? Line) TakeToDeliver(string session, string label)
    {
        if (!Claim(session, label)) return (false, null);
        var file = FileOf(session, label);
        if (Read(file + Claimed) is not { } r || !r.Delivered) return (true, Read(file + Claimed)?.Line);
        try { File.Move(file + Claimed, file, overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (false, null);
    }

    /// <summary>Puts back the taken record r of a worker worker-stop stopped, with the line that says so: delivered once its parent's
    /// tab took the line, so no sweep and no thread delivers it again and the next sweep only drops it, else not delivered, so the
    /// next sweep delivers that line to a tab of its parent.</summary>
    public static void Stopped(string session, WorkerRecord r, string? line, bool delivered)
    {
        var file = FileOf(session, r.Label);
        if (!Write(file + Claimed, r with { Line = line, Delivered = delivered })) return;
        try { File.Move(file + Claimed, file, overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Ends the agent of worker r, whose answer was delivered or whose order ended, even while its claude still runs, closes its
    /// tab and clears its worktree as Leave does, noting a worktree kept with uncommitted files for r's order; returns why the worktree
    /// was kept, or null.</summary>
    public static string? Clear(IOrca orca, string session, WorkerRecord r)
    {
        if (r.Session.Length > 0) EndAgent(r.Session);
        try { Close(orca, r); }
        catch (Exception e) when (e is InvalidOperationException or IOException) { }
        if (r.Worktree is not { } tree || !Directory.Exists(tree)) return null;
        string? why;
        try { why = OrcaWorktrees.Leave(orca, tree); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { why = ChatWindow.Line(e.Message); }
        if (why is not null && r.Order > 0) WorkerOrder.Keep(session, r.Order, tree);
        return why;
    }

    /// <summary>Drops record label, as when its tab never opened.</summary>
    public static void Drop(string session, string label)
    {
        foreach (var file in new[] { FileOf(session, label), FileOf(session, label) + Claimed })
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The line a worker's main is handed for it: its answer to task, or that it ended before it answered.</summary>
    public static string Line(string label, string task, string? answer) => answer is null
        ? $"nst: the worker in the {label} tab ended before it answered its task:\n{task}"
        : $"nst: the worker in the {label} tab answered its task:\n{task}\n\nIts answer:\n{answer}";

    /// <summary>Settles each record of a parent whose gives true that is not delivered, whose hiring process no longer runs, and whose
    /// worker answered or no longer runs: its line, its answer read from the worker's transcript, goes to the parent's current tab, which
    /// reach gives by the parent's label, and its tab closes and its worktree is cleared as the hiring thread would have; with no tab of
    /// the parent up the worker is still cleared and the record kept, its line with it, for the next sweep. A record whose worker still
    /// works is never touched. Returns a note per worker it cleared.</summary>
    public static IReadOnlyList<string> Sweep(IOrca orca, AgentFiles files, string session, Func<string, bool> whose, Func<string, Action<string>?> reach)
    {
        var notes = new List<string>();
        // What the worker queue of an nst from before left goes on each sweep, so a worker still waiting in it is let go (order 225).
        WorkerGate.Flush();
        foreach (var (found, taken, written) in All(session))
        {
            if (!whose(found.Parent)) continue;
            if (found.Delivered)
            {
                // Its answer was delivered: its tab counts as no agent at work, so it closes, its agent ended even while its claude still
                // runs, its worktree is cleared as Leave does, and the record is dropped.
                if (taken || !Claim(session, found.Label)) continue;
                try
                {
                    var stays = Clear(orca, session, found);
                    Drop(session, found.Label);
                    if (stays is not null) notes.Add($"nst: the worker in the {found.Label} tab of {found.Parent} had its answer delivered; nst closed its tab and kept its worktree {found.Worktree}: {stays}");
                }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { Release(session, found); }
                continue;
            }
            if (taken)
            {
                if (DateTime.Now - written > StaleClaim) Release(session, found);
                continue;
            }
            // While the process that hired the worker runs, its thread delivers the line; a record that holds its line already, as one
            // worker-stop stopped while no tab of its parent took the line, was cleared and waits only for a tab to deliver it to.
            if (found.Line is null && found.OwnerPid > 0 && OrcaSeat.Runs(found.OwnerPid, found.OwnerStarted)) continue;
            try { Settle(orca, files, session, found, reach, notes); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException) { }
        }
        return notes;
    }

    static void Settle(IOrca orca, AgentFiles files, string session, WorkerRecord r, Func<string, Action<string>?> reach, List<string> notes)
    {
        var cleared = false;
        if (r.Line is null)
        {
            var worker = new OrcaAgent(r.Handle, r.Session, files);
            var answer = r.Session.Length > 0 ? worker.Answer(r.Task) : null;
            if (answer is null && r.Session.Length > 0 && worker.Running()) return;
            if (!Claim(session, r.Label)) return;
            try
            {
                var line = Line(r.Label, r.Task, answer);
                if (r.Session.Length > 0) EndAgent(r.Session);
                Close(orca, r);
                if (r.Worktree is { } tree && Directory.Exists(tree) && OrcaWorktrees.Leave(orca, tree) is { } kept)
                {
                    // The worktree stays for the next worker of its order, which works there, and is cleared when the order ends.
                    WorkerOrder.Keep(session, r.Order, tree);
                    line += $"\n\nIts worktree {tree} was kept: {kept}" + (r.Order > 0 ? $"; the next worker of order {r.Order} works there, and it is cleared when that order ends" : "");
                }
                r = r with { Line = line };
                cleared = true;
            }
            catch (Exception) { Release(session, r); throw; }
        }
        else if (!Claim(session, r.Label)) return;
        Action<string>? to;
        try { to = reach(r.Parent); }
        catch (Exception) { Release(session, r); throw; }
        if (to is null)
        {
            Release(session, r);
            if (cleared) notes.Add($"nst: the worker in the {r.Label} tab of {r.Parent} ended while no process of {r.Parent} that hired it ran; nst closed its tab and cleared its worktree, and its answer waits for a tab of {r.Parent} to deliver it to");
            return;
        }
        try { to(r.Line!); }
        catch (Exception) { Release(session, r); throw; }
        Done(session, r.Label);
        notes.Add($"nst: the worker in the {r.Label} tab of {r.Parent} ended after the process that hired it did; nst delivered its answer to {r.Parent}'s current tab"
            + (cleared ? " and closed its tab and cleared its worktree" : ""));
    }

    /// <summary>Closes the worker's tab: its terminal, else the terminal titled by its label.</summary>
    public static void Close(IOrca orca, WorkerRecord r)
    {
        var handles = r.Handle.Length > 0 ? [r.Handle]
            : OrcaCli.Items(orca.Call("terminal", "list"), "terminals").Where(t => OrcaCli.Text(t, "title") == r.Label).Select(t => OrcaCli.Text(t, "handle")).Where(h => h.Length > 0).ToList();
        foreach (var handle in handles)
        {
            try { orca.Call("terminal", "close", "--terminal", handle, "--tab"); }
            catch (InvalidOperationException) { }
        }
    }

    /// <summary>Clears the consumer worker tabs no record names, as those opened before nst kept records: each Orca terminal titled as a
    /// consumer worker, with no agent in it, in a worktree under Orca's workspaces folder that is not a repository's own checkout and
    /// where no nst agent session works on that worktree's task. Its tab closes, the empty shell tabs and nst's hidden Unity editor
    /// there close, and its worktree is removed when git status shows it clean, leaving its branch. Returns a note per tab.</summary>
    public static IReadOnlyList<string> Orphans(IOrca orca, AgentFiles files, string session)
    {
        var named = All(session).Select(a => a.Record).ToList();
        var notes = new List<string>();
        foreach (var t in OrcaCli.Items(orca.Call("terminal", "list"), "terminals").ToList())
        {
            var title = OrcaCli.Text(t, "title");
            var handle = OrcaCli.Text(t, "handle");
            var path = OrcaCli.Text(t, "worktreePath");
            if (!title.StartsWith(WorkerLead, StringComparison.Ordinal) || handle.Length == 0 || path.Length == 0) continue;
            if (OrcaWorktrees.Identity(t["agentIdentity"]).Length > 0 || !Under(path, Workspaces)) continue;
            if (named.Any(r => r.Label == title || r.Handle == handle || r.Worktree is { } w && OrcaPlaces.Same(w, path))) continue;
            if (Directory.Exists(path) && OrcaPlaces.Checkout(path) is { } main && OrcaPlaces.Same(main, path)) continue;
            if (Directory.Exists(path) && Works(files, path)) continue;
            try { orca.Call("terminal", "close", "--terminal", handle, "--tab"); }
            catch (InvalidOperationException) { }
            string what;
            if (!Directory.Exists(path)) what = $"its worktree {path} was gone already";
            else if (OrcaWorktrees.Terminals(orca, path).Any(o => o.Agent.Length > 0 && o.Handle != handle)) what = $"kept its worktree {path}, where an agent still runs";
            else what = OrcaWorktrees.Leave(orca, path) is { } kept ? $"kept its worktree {path}: {kept}" : $"removed its worktree {path}, leaving its branch";
            notes.Add($"nst: the tab {title} was a consumer worker's whose agent had ended, opened before nst kept a record of each worker, so nst had no record of its task and its answer, if it gave one, was lost; nst closed the tab and {what}");
        }
        return notes;
    }

    /// <summary>How new a worktree is that the sweep of finished worktrees leaves alone: a worker's worktree is made before its record
    /// is written and its tab opened, so a worktree that young may be one whose worker is about to start.</summary>
    static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    /// <summary>The order states that leave an order open, so its folder is still worked on or may be handed again.</summary>
    static readonly OrderState[] Open = [OrderState.Queued, OrderState.Handing, OrderState.Handed, OrderState.Left];

    /// <summary>How long no file of a worker worktree that holds uncommitted or unpushed work has changed before the sweep clears it.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(30);

    /// <summary>The folder the sweep moves an old worker worktree's files into: swept_left in Home's tmp/orders/&lt;session&gt;, beside the
    /// session's result documents, else beside the session's order journal.</summary>
    public static string SweptLeft(string session)
    {
        try
        {
            var home = AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory);
            if (string.Equals(AgentPanes.SessionName(home), session, StringComparison.OrdinalIgnoreCase)) return Path.Combine(OrderShape.Documents(home, session), "swept_left");
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException) { }
        try
        {
            if (new OrderJournal(OrderJournal.Of(session)).Records().LastOrDefault(r => r.Document is { Length: > 0 })?.Document is { } doc && Path.GetDirectoryName(doc) is { Length: > 0 } dir)
                return Path.Combine(dir, "swept_left");
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException) { }
        return Path.ChangeExtension(OrderJournal.Of(session), ".swept_left");
    }

    /// <summary>Drops every session's note of which order the worktree at path belongs to, once the sweep removed it.</summary>
    static void ForgetNotes(string session, string path)
    {
        foreach (var (owner, _, tree) in WorkerOrder.NotedIn(State(session)))
            if (OrcaPlaces.Same(tree, path)) WorkerOrder.Forget(owner, tree);
    }

    /// <summary>Whether order id of session is still open: its last record in that session's journal is neither done nor cancelled, or,
    /// when that journal holds no such order, a record of id in an earlier session's journal is.</summary>
    static bool OrderOpen(string session, long id)
    {
        static bool Live(OrderRecord r) => r.State is not (OrderState.Done or OrderState.Cancelled);
        try
        {
            if (new OrderJournal(OrderJournal.Of(session)).Records().LastOrDefault(r => r.Id == id) is { } own) return Live(own);
            foreach (var (_, journal) in OrderJournal.Earlier(session))
            {
                try { if (journal.Records().LastOrDefault(r => r.Id == id) is { } r) return Live(r); }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException) { }
            }
        }
        // A journal that cannot be read may hold the order open, so the worktree stays.
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException) { return true; }
        return false;
    }

    /// <summary>Removes the worktrees of consumer workers nst made that are finished, so a worker whose tab is already gone leaves no
    /// worktree behind for good: each Orca worktree under Orca's workspaces folder whose folder name starts with consumer-worker-, that
    /// no open order of any session's journal and no undelivered worker record points to, made over Fresh ago, with no agent in any
    /// tab there, no agent session at work on it, no uncommitted change (git status --porcelain --untracked-files=all empty) and no
    /// commit missing from origin (git rev-list HEAD --not --remotes=origin empty), has its empty shell tabs and nst's hidden Unity
    /// editor there closed and is removed with orca worktree rm, its branch kept, as Leave does. One whose folder git no longer knows,
    /// with no .git and no file in it, is taken out of Orca's list the same way. Worktrees made by hand or by another tool, under
    /// any other name, are never touched. One that holds uncommitted changes or commits missing from origin, with nothing else keeping
    /// it and no file in it changed for Quiet, is cleared as an ended order's worker worktree is, by WorkerOrder.Finish: the Unity
    /// editor's own rewrites dropped, every other file and tracked.patch moved under sweptLeft (Home's tmp/orders/&lt;session&gt;/swept_left
    /// when not given), a HEAD on no branch kept as nst-left/&lt;name&gt;, then removed, so a worker worktree whose order ended before nst
    /// noted its order, or whose order's note is of an order now done or cancelled, does not stay for good. A worktree noted for an
    /// order still open (any state but done or cancelled) stays for that order's next worker. workspaces, when given, is the folder
    /// swept in place of Orca's workspaces folder, as for a check in a scratch folder. Returns a note per worktree removed and per one
    /// kept, with why. Another process's sweep running meanwhile, as the producer's and each consumer main's run every SweepMs, leaves
    /// this one with no note, since that sweep goes over the same worktrees now.</summary>
    /// <remarks>Each note goes to the tab that hired the worktree's worker, as its record names it, or to the producer when no record does: it
    /// is posted in worktree-notes.json, addressed to that tab, and a kept note is posted once for its worktree, its numbers aside, so
    /// no sweep of any process posts it again, while one made under Fresh ago is posted to no one. With mine, the sweep of a process
    /// running for tabs mine names, it returns the notes posted to those tabs by any sweep, this one or another process's, taking them
    /// out; with no mine, as for worktree-sweep, it returns the notes this sweep posted, leaving them for their tabs too.</remarks>
    public static IReadOnlyList<string> Finished(IOrca orca, AgentFiles files, string session, string? sweptLeft = null, string? workspaces = null, Func<string, bool>? mine = null) =>
        TryFinished(orca, files, session, sweptLeft, workspaces, mine) ?? (mine is null ? [] : KeptNotes.Take(State(session), mine));

    /// <summary>The file in nst's state folder every sweep of finished worktrees holds open, shared with no one, while it runs, so the
    /// producer, each consumer main and a worktree-sweep call never sweep at once nor clear the same worktree twice; the system lets
    /// go of it when its process ends, so a sweep cut off holds no later one back.</summary>
    public static string SweepLockFile(string session) => Path.Combine(State(session), "worktree-sweep.lock");

    /// <summary>The sweep lock, taken, or null when another sweep holds it.</summary>
    static FileStream? SweepLock(string session)
    {
        try
        {
            Directory.CreateDirectory(State(session));
            return new FileStream(SweepLockFile(session), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) { return null; }
    }

    /// <summary>Finished, under the sweep lock; null when another sweep holds it, so nothing was swept.</summary>
    public static IReadOnlyList<string>? TryFinished(IOrca orca, AgentFiles files, string session, string? sweptLeft = null, string? workspaces = null, Func<string, bool>? mine = null)
    {
        IReadOnlyList<string> said;
        using (var held = SweepLock(session))
        {
            if (held is null) return null;
            said = Sweeping(orca, files, session, sweptLeft, workspaces);
        }
        return mine is null ? said : KeptNotes.Take(State(session), mine);
    }

    static IReadOnlyList<string> Sweeping(IOrca orca, AgentFiles files, string session, string? sweptLeft, string? workspaces)
    {
        var notes = new List<string>();
        var root = workspaces ?? Workspaces;
        var swept = sweptLeft ?? SweptLeft(session);
        var pointed = Pointed(session);
        var records = Records(session);
        var delivered = records.Where(r => r.Delivered).ToList();
        var listed = OrcaCli.Items(orca.Call("worktree", "list"), "worktrees").Select(w => OrcaCli.Text(w, "path")).Where(p => p.Length > 0).ToList();
        // A worktree git knows that Orca does not list, as one Orca lost track of, is swept too, by its main checkout's git.
        var places = listed.Select(p => (Path: p, Main: (string?)null)).Concat(GitOnly(listed, root)).ToList();
        foreach (var (path, main) in places)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (!name.StartsWith(WorkerLead, StringComparison.Ordinal) || !Under(path, root)) continue;
            // Its notes go to the tab that hired its worker, the consumer main or the producer its record names, else to the producer.
            var to = records.LastOrDefault(r => r.Worktree is { } w && OrcaPlaces.Same(w, path))?.Parent is { Length: > 0 } hirer ? hirer : ProducerParent;
            // A worker whose answer was delivered has its agent ended and its tab closed first, even while its claude still runs.
            var answered = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in delivered.Where(r => r.Worktree is { } w && OrcaPlaces.Same(w, path)))
            {
                if (r.Handle.Length > 0) answered.Add(r.Handle);
                if (r.Session.Length > 0) EndAgent(r.Session);
                try { Close(orca, r); }
                catch (Exception e) when (e is InvalidOperationException or IOException) { }
            }
            // Why it stays, or null; and, for one that holds uncommitted or unpushed work but is old and used by nothing, what it holds,
            // so it is cleared as an ended order's worker worktree is.
            (string? Why, string? Holds) Judge()
            {
                if (pointed.FirstOrDefault(p => OrcaPlaces.Same(p.Folder, path) || Under(p.Folder, path)) is { Folder.Length: > 0 } by) return (by.Why, null);
                if (Directory.Exists(path) && DateTime.Now - Directory.GetCreationTime(path) < Fresh) return (Young, null);
                // A tab whose worker's answer was delivered is no agent at work, though its claude may still run.
                if (OrcaWorktrees.Terminals(orca, path).FirstOrDefault(t => t.Agent.Length > 0 && !answered.Contains(t.Handle)) is { } agent) return ($"an agent runs in its tab {agent.Handle}", null);
                if (Directory.Exists(path) && Works(files, path)) return ("an nst agent session works on its task", null);
                if (!Directory.Exists(path)) return (null, null);
                if (!File.Exists(Path.Combine(path, ".git")) && !Directory.Exists(Path.Combine(path, ".git")))
                    return (Directory.EnumerateFileSystemEntries(path).Any() ? "git no longer knows its folder, which still holds files" : null, null);
                var (code, said, error) = Proc.Run("git", ["-C", path, "status", "--porcelain", "--untracked-files=all"], path, 30000);
                if (code != 0) return ($"git status failed: {ChatWindow.Line((said + error).Trim())}", null);
                var dirty = said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
                var (ahead, list, aheadError) = Proc.Run("git", ["-C", path, "rev-list", "HEAD", "--not", "--remotes=origin"], path, 30000);
                if (ahead != 0) return ($"git rev-list failed: {ChatWindow.Line((list + aheadError).Trim())}", null);
                var unpushed = list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
                if (dirty == 0 && unpushed == 0) return (null, null);
                var holds = string.Join(" and ", new[] { dirty > 0 ? $"{dirty} uncommitted changes" : "", unpushed > 0 ? $"{unpushed} commits missing from origin" : "" }.Where(s => s.Length > 0));
                // A worker that left it may come back to it while its files still change; only a worktree quiet that long is cleared.
                if (LastChange(path) is { } at && DateTime.Now - at < Quiet) return ($"it holds {holds}, and a file in it changed at {at:yyyy-MM-dd HH:mm}, under {Quiet.TotalMinutes:0} minutes ago", null);
                return (null, holds);
            }
            try
            {
                var (why, holds) = Judge();
                // A worktree made under Fresh ago is said to no one: its worker is starting, and nothing is to be done about it.
                if (why == Young) continue;
                if (why is not null) { Say(notes, session, path, to, $"nst: kept the finished-worktree candidate {path}: {why}"); continue; }
                if (holds is not null)
                {
                    // An old worker worktree no tab, open order or undelivered worker record uses is cleared as an ended order's is: the
                    // editor's own rewrites dropped, every other file moved under swept_left, its HEAD kept on a branch, then removed.
                    var (removed, note) = WorkerOrder.Finish(orca, path, swept, main is null ? null : () => GitRemove(path, main));
                    if (removed)
                    {
                        KeptNotes.Forget(State(session), path);
                        ForgetNotes(session, path);
                        Say(notes, session, path, to, $"nst: swept the old worker worktree {path}, which no tab, open order or undelivered worker record used and where no file changed for {Quiet.TotalMinutes:0} minutes, though it held {holds}: {note}", once: false);
                    }
                    else Say(notes, session, path, to, $"nst: kept the old worker worktree {path}, which held {holds}: {note}");
                    continue;
                }
                string? left;
                if (main is not null) left = GitRemove(path, main);
                else if (Directory.Exists(path) && (File.Exists(Path.Combine(path, ".git")) || Directory.Exists(Path.Combine(path, ".git")))) left = OrcaWorktrees.Leave(orca, path);
                else
                {
                    try { OrcaWorktrees.CloseShells(orca, path); }
                    catch (InvalidOperationException) { }
                    // A folder git no longer knows and that holds no file is a removal stopped halfway: WorktreeClearing ends what nst or
                    // the worker left holding it, deletes it and takes it out of Orca's list, where orca worktree rm alone refuses it.
                    left = WorktreeClearing.Remove(orca, path);
                }
                if (left is null)
                {
                    KeptNotes.Forget(State(session), path);
                    ForgetNotes(session, path);
                    Say(notes, session, path, to, $"nst: removed the finished worktree {path}{(main is null ? "" : ", which Orca did not list, by git worktree remove in " + main + ",")} which no open order or agent used and which held nothing uncommitted or unpushed, leaving its branch", once: false);
                }
                else Say(notes, session, path, to, $"nst: kept the finished worktree {path}, as its removal was refused: {left}");
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { Say(notes, session, path, to, $"nst: kept the finished-worktree candidate {path}: {ChatWindow.Line(e.Message)}"); }
        }
        // A review round's worktree whose round ended without a review call after it, as one run once after its PR merged, goes too.
        SweepReviews(orca, session, listed, root, notes);
        return notes;
    }

    /// <summary>The worktrees named consumer-worker- in a repository's folder under Orca's workspaces folder that Orca does not list
    /// and git does: each folder with a .git file whose common git folder is a main checkout's .git, and whose path that checkout's
    /// git worktree list names, with that checkout; a folder git does not name, or a bare repository's, is left out.</summary>
    static List<(string Path, string? Main)> GitOnly(IReadOnlyList<string> listed, string workspaces)
    {
        var found = new List<(string, string?)>();
        if (!Directory.Exists(workspaces)) return found;
        foreach (var repo in Directory.EnumerateDirectories(workspaces))
        {
            try
            {
                foreach (var path in Directory.EnumerateDirectories(repo, WorkerLead + "*"))
                {
                    if (listed.Any(l => OrcaPlaces.Same(l, path)) || !File.Exists(Path.Combine(path, ".git"))) continue;
                    var (code, said, _) = Proc.Run("git", ["-C", path, "rev-parse", "--path-format=absolute", "--git-common-dir"], path, 30000);
                    if (code != 0 || said.Trim().Length == 0) continue;
                    var common = Path.TrimEndingDirectorySeparator(Path.GetFullPath(said.Trim()));
                    if (!Path.GetFileName(common).Equals(".git", StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(common) is not { } main) continue;
                    var (known, list, _) = Proc.Run("git", ["-C", main, "worktree", "list", "--porcelain"], main, 30000);
                    if (known != 0 || !list.Split('\n').Select(l => l.Trim()).Any(l => l.StartsWith("worktree ", StringComparison.Ordinal) && OrcaPlaces.Same(l["worktree ".Length..], path))) continue;
                    found.Add((Path.GetFullPath(path), main));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return found;
    }

    /// <summary>Removes a worktree Orca does not list with git worktree remove in its main checkout, without --force, so git itself
    /// refuses one with an uncommitted or untracked file, its branch kept; nst's hidden Unity editor there and its helpers end first,
    /// as Leave does. Returns null once removed, else why it stays.</summary>
    static string? GitRemove(string path, string main)
    {
        if (OperatingSystem.IsWindows())
        {
            try { UnityActions.CloseIn(TextWriter.Null, path); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
            try { UnityActions.EndLeftovers(TextWriter.Null, path); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }
        var (code, said, error) = Proc.Run("git", ["-C", main, "worktree", "remove", path], main, 600000);
        return code == 0 ? null : $"git worktree remove failed: {ChatWindow.Line((said + error).Trim())}";
    }

    /// <summary>The folders under a Unity project the editor writes for itself, left out of a worktree's last change, since an editor
    /// left running there changes them with no one at work.</summary>
    static readonly string[] EditorOwn = ["Library", "Temp", "Logs", "UserSettings", "obj", "MemoryCaptures"];

    /// <summary>When a file or folder in the worktree at path last changed, its .git and the editor's own folders at its root left out,
    /// or null when nothing in it can be read.</summary>
    static DateTime? LastChange(string path)
    {
        DateTime? last = null;
        var stack = new Stack<(string Dir, bool Top)>([(path, true)]);
        while (stack.Count > 0)
        {
            var (dir, top) = stack.Pop();
            try
            {
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    if (top && (entry.Name.Equals(".git", StringComparison.OrdinalIgnoreCase) || EditorOwn.Any(f => f.Equals(entry.Name, StringComparison.OrdinalIgnoreCase)))) continue;
                    if (last is null || entry.LastWriteTime > last) last = entry.LastWriteTime;
                    if (entry is DirectoryInfo d && (d.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push((d.FullName, false));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return last;
    }

    /// <summary>The state folder the session's journal stands in, shared by every nst process of this Home.</summary>
    static string State(string session) => Path.GetDirectoryName(OrderJournal.Of(session))!;

    /// <summary>Adds note for a worktree the sweep kept only when it is not the note last said for it, as KeptNotes keeps it beside nst's
    /// state, so the producer and each consumer main, which run sweeps of their own, say a kept worktree once and again only when why
    /// it is kept changes, whichever process or sweep says it.</summary>
    /// <summary>Posts a kept review worktree's note to the tab to, once for its form, as the sweep's kept notes are posted.</summary>
    public static void PostReviewNote(string session, string path, string to, string note) => KeptNotes.Post(State(session), path, to, note, once: true);

    /// <summary>The name review gives the Orca worktree of a round, review-pr-round, as PrActions.WorktreeName makes it.</summary>
    static readonly System.Text.RegularExpressions.Regex ReviewName = new(@"^review-\d+-\d+$");

    /// <summary>Sweeps the review worktrees Orca lists under root: one made over Fresh ago, with no agent in a tab there, as the
    /// reviewer program, and that PrActions.KeepWhy lets go, has its shell tabs closed and is removed as Leave does; else kept with why,
    /// its note going to the tab that started its round, as its round's record names it, else to the producer.</summary>
    static void SweepReviews(IOrca orca, string session, IReadOnlyList<string> listed, string root, List<string> notes) =>
        SweepReviews(orca, listed, root, notes, State(session), null, DateTime.Now);

    /// <summary>SweepReviews with what it reads from the machine given, so a test runs it on scratch folders: state is the state folder
    /// the notes are kept in, ledgers the folder of the rounds' records, nst's own when null, and now the time a worktree's age is
    /// measured at.</summary>
    internal static void SweepReviews(IOrca orca, IReadOnlyList<string> listed, string root, List<string> notes, string state, string? ledgers, DateTime now)
    {
        // As Say below, on the state folder given.
        void Say(List<string> said, string _, string path, string to, string note, bool once = true)
        {
            if (KeptNotes.Post(state, path, to, note, once)) said.Add(note);
        }
        const string session = "";
        foreach (var path in listed)
        {
            if (!ReviewName.IsMatch(Path.GetFileName(Path.TrimEndingDirectorySeparator(path))) || !Under(path, root) || !Directory.Exists(path)) continue;
            if (now - Directory.GetCreationTime(path) < Fresh) continue;
            var to = PrActions.ReviewParent(path, ledgers) ?? ProducerParent;
            try
            {
                string? why = OrcaWorktrees.Terminals(orca, path).FirstOrDefault(t => t.Agent.Length > 0) is { } agent ? $"its reviewer runs in its tab {agent.Handle}" : PrActions.KeepWhy(path);
                why ??= OrcaWorktrees.Leave(orca, path);
                if (why is null)
                {
                    KeptNotes.Forget(state, path);
                    Say(notes, session, path, to, $"nst: removed the review worktree {path}, where no reviewer ran and nothing was changed or unpushed", once: false);
                }
                else Say(notes, session, path, to, $"nst: kept the review worktree {path}: {why}");
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { Say(notes, session, path, to, $"nst: kept the review worktree {path}: {ChatWindow.Line(e.Message)}"); }
        }
    }

    static void Say(List<string> notes, string session, string path, string to, string note, bool once = true)
    {
        if (KeptNotes.Post(State(session), path, to, note, once)) notes.Add(note);
    }

    /// <summary>The why of a worktree made under Fresh ago, which the sweep keeps and says to no one.</summary>
    static string Young => $"it was made under {Fresh.TotalMinutes:0} minutes ago, so its worker may be starting";

    /// <summary>The lines a sweep says, each of which Finished hands to the tab its worktree's worker came from: a line of text holds
    /// only them when each of its lines starts with one of these, so a consumer main given only them has no work handed to it.</summary>
    static readonly string[] SweepLeads =
    [
        "nst: kept the finished-worktree candidate ", "nst: kept the finished worktree ", "nst: kept the old worker worktree ",
        "nst: swept the old worker worktree ", "nst: removed the finished worktree ",
    ];

    /// <summary>Whether text holds only lines a worktree sweep says, and at least one.</summary>
    public static bool OnlySweepNotes(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length > 0 && lines.All(l => SweepLeads.Any(s => l.StartsWith(s, StringComparison.Ordinal)));
    }

    /// <summary>The folders an open order of any session's journal, an undelivered worker record of any session, or a note of any
    /// session that a worktree belongs to an order still open points to, each with what points to it.</summary>
    static List<(string Folder, string Why)> Pointed(string session)
    {
        var pointed = new List<(string, string)>();
        foreach (var (name, journal) in OrderJournal.Earlier(session).Prepend((session, new OrderJournal(OrderJournal.Of(session)))))
        {
            try
            {
                var open = journal.Records().Where(r => Open.Contains(r.State)).ToList();
                foreach (var r in open.Where(r => r.Folder.Length > 0))
                    pointed.Add((r.Folder, $"order {r.Id} of {name}, {r.State.ToString().ToLowerInvariant()}, points to it"));
                // A worktree an open order's earlier worker left is kept for that order's next worker, which works there.
                foreach (var (order, tree) in WorkerOrder.Noted(name).Where(n => n.Tree.Length > 0 && open.Any(r => r.Id == n.Order)))
                    pointed.Add((tree, $"order {order} of {name} is still open and keeps it for its next worker"));
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException) { }
        }
        var state = Path.GetDirectoryName(OrderJournal.Of(session))!;
        if (Directory.Exists(state))
        {
            // Each session's records stand in <session>.orders.orca-workers, as Folder names it, so the session is the name less that end.
            const string end = ".orders.orca-workers";
            foreach (var folder in Directory.EnumerateDirectories(state, "*" + end))
            {
                var owner = Path.GetFileName(folder)[..^end.Length];
                foreach (var (r, _, _) in All(owner))
                    if (!r.Delivered && r.Worktree is { Length: > 0 } tree) pointed.Add((tree, $"the worker record {r.Label} of {owner}, not delivered yet, points to it"));
            }
            // A worktree an earlier worker left is kept for its order's next worker while that order is open; a note of an order done
            // or cancelled points to nothing, so its worktree is swept as one no note names.
            foreach (var (owner, order, tree) in WorkerOrder.NotedIn(state))
                if (OrderOpen(owner, order)) pointed.Add((tree, $"order {order} of {owner}, still open, noted it for its next worker"));
        }
        return pointed;
    }

    /// <summary>The records of any session in the state folder whose worker's answer was delivered.</summary>
    static List<WorkerRecord> Delivered(string session) => Records(session).Where(r => r.Delivered).ToList();

    /// <summary>The records of every session in the state folder.</summary>
    static List<WorkerRecord> Records(string session)
    {
        var found = new List<WorkerRecord>();
        var state = State(session);
        if (!Directory.Exists(state)) return found;
        const string end = ".orders.orca-workers";
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(state, "*" + end))
                foreach (var (r, _, _) in All(Path.GetFileName(folder)[..^end.Length]))
                    found.Add(r);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found;
    }

    static bool Under(string path, string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return full.StartsWith(top, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The line of a consumer worker's task that names its worktree, a new one's or one worked in again.</summary>
    static readonly Regex TaskFolder = new(@"^Your folder is (.+?), (?:a worktree of its own|the worktree an earlier worker)", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>Whether a running nst agent session was handed a consumer worker's task for the worktree at path.</summary>
    static bool Works(AgentFiles files, string path)
    {
        if (!Directory.Exists(files.Sessions)) return false;
        foreach (var record in Directory.EnumerateFiles(files.Sessions, "*.json"))
        {
            try
            {
                if (!int.TryParse(Path.GetFileNameWithoutExtension(record), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || !OrcaSeat.Runs(pid)) continue;
                if (files.Session(pid) is not { } id || files.Transcript(id) is not { } transcript || !File.Exists(transcript)) continue;
                // Shared with the running agent's appends: File.ReadLines shares for reading alone, and a main's append on it ended that main.
                var first = TranscriptFile.First(transcript);
                if (first is null || Settings.Json(first)?["message"]?["content"] is not JsonValue v || !v.TryGetValue<string>(out var task)) continue;
                // A new worktree's task starts Your folder is <tree>, a worktree; one worked in again is headed by the files an earlier
                // worker left, and its line reads Your folder is <tree>, the worktree an earlier worker left (OrcaWorkers in Orca.cs).
                if (TaskFolder.Match(task) is { Success: true } m && OrcaPlaces.Same(m.Groups[1].Value, path)) return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) { }
        }
        return false;
    }

    /// <summary>The producer's sweep, over every record of the session and the worker tabs no record names: a consumer main's worker
    /// goes to that main's current tab through its session's inbox, found by its label in mains, the producer's tabs, and a producer's
    /// worker to producer.</summary>
    public static IReadOnlyList<string> FromProducer(IOrca orca, AgentFiles files, string session, OrcaTabs mains, Action<string> producer)
    {
        Action<string>? Reach(string parent)
        {
            if (parent == ProducerParent) return producer;
            if (mains.Find(parent) is not OrcaAgent agent || !agent.Running() || agent.Session is not { Length: > 0 } id) return null;
            return text => OrcaSeat.Drop(OrcaSeat.Inbox(files, id), text);
        }
        var notes = new List<string>();
        try { notes.AddRange(Sweep(orca, files, session, _ => true, Reach)); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        try { notes.AddRange(Orphans(orca, files, session)); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        try { notes.AddRange(Finished(orca, files, session, mine: p => p == ProducerParent)); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        return notes;
    }

    [NstAction("worktree-sweep", "run once the sweep the producer and each consumer main run every SweepMs on a thread of their own, and nst runs after each order ends: remove each worktree under Orca's workspaces folder named consumer-worker-, made by nst for a consumer main's worker, that no open order of any session's journal and no undelivered worker record points to, made over ten minutes ago, with no agent in any tab there or nst agent session on its task, no uncommitted change and no commit missing from origin, closing its empty shell tabs and nst's hidden Unity editor there first and keeping its branch, as orca worktree rm does; the tab of a worker whose answer was delivered, its record kept as delivered, counts as no agent there even while its claude still runs: its nst agent and that claude are ended, its tab closed, its worktree cleared as when its answer was delivered, kept for its order's next worker when it holds uncommitted files, and its record dropped; one whose folder git no longer knows and that holds no file leaves Orca's list the same way; one named so in a repository's folder there that git knows and Orca does not list is removed under the same checks by git worktree remove, without --force, in its main checkout; a worker worktree left with uncommitted files is noted with the order its worker call named, its next worker works there, and that order's end clears it, dropping only the files under the Unity editor's own folders (Library, Temp, Logs, UserSettings, obj) and moving every other file under the order's <id>_left, the assets and settings the editor may have rewritten by itself under its editor_rewrites/, so the sweep keeps it while that order is open; one that holds uncommitted files or commits missing from origin and that no open order, no order's note and no undelivered worker record names, with no agent in any tab there, made over ten minutes ago and with no file in it changed for 30 minutes, the editor's own Library, Temp, Logs, UserSettings and obj left out, as one a worker left before workers kept their order, is cleared the same way: only the files under the Unity editor's own folders (Library, Temp, Logs, UserSettings, obj) dropped, every other file copied, keeping its path, the assets and settings the editor may have rewritten by itself under editor_rewrites/, with a patch of every tracked change as tracked.patch, under Home's tmp/orders/<session>/swept_left/<worktree name>, a HEAD on no branch kept as branch nst-left/<worktree name>, and the worktree removed, its branch kept, through orca worktree rm when Orca lists it, else git worktree remove, with a line naming where its files went and which; a worktree named review-<pr>-<round> there, made by review for a round, is removed too, its shell tabs closed first, when it was made over ten minutes ago, no reviewer runs in a tab there, git status shows nothing in it and its HEAD holds no commit missing from origin, else kept with why, its note going once to the tab that started the round, as the round's record names it, else to the producer; worktrees under any other name, made by hand or by another tool, are never touched; one whose folder git no longer knows and that still stands, empty, has the processes holding it that nst or a worker started, such as a Unity helper whose current folder it is, ended first, and any other holder named and left; prints a line per worktree removed, and per one kept, with why, once: each note goes only to the tab that hired the worktree's worker, as its worker record names it, else to the producer, a kept worktree's note once for each why, its numbers aside, whichever sweep or nst process finds it, as worktree-notes.json beside nst's state keeps what was said for each and the notes waiting for their tab, and one made under ten minutes ago is said to no one; a consumer main handed only such notes is not told to start work on them; two sweeps never run at once, so none clears a worktree another clears: while one runs it holds worktree-sweep.lock beside nst's state, and a sweep that finds it held sweeps nothing, this call saying so in one line", 3)]
    public static int SweepOnce(TextWriter output)
    {
        var machine = Settings.Machine();
        var session = AgentPanes.SessionName(AgentPanes.Home(machine, Environment.CurrentDirectory));
        IReadOnlyList<string>? notes;
        try { notes = TryFinished(OrcaCli.Of(machine), AgentFiles.Of(machine), session); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"worktree-sweep: {ChatWindow.Line(e.Message)}");
            return 1;
        }
        if (notes is null)
        {
            output.WriteLine($"worktree-sweep: another nst process's sweep runs now and holds {SweepLockFile(session)}, so this one swept nothing; that sweep goes over the same worktrees, so call again once it ends to read what stands");
            return 0;
        }
        foreach (var note in notes) output.WriteLine(note);
        if (notes.Count == 0) output.WriteLine($"worktree-sweep: no worktree removed, and nothing new about one kept: the last note said for each kept worktree stands in {KeptNotes.FileIn(State(session))}");
        return 0;
    }
}
