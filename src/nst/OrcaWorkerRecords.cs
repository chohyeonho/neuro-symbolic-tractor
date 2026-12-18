using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>One worker run in an Orca tab as nst keeps it on disk until its answer is delivered: the worker's label, its Orca terminal,
/// its nst agent session, its worktree (null for a producer's worker), its whole task, the label of the main that hired it, when it
/// started, whether its line was delivered, the process that hired it (whose thread delivers the line while it runs), and the line once
/// a sweep cleared the worker but found no tab of its parent to take it.</summary>
public sealed record WorkerRecord(string Label, string Handle, string Session, string? Worktree, string Task, string Parent,
    DateTimeOffset Started, bool Delivered, int OwnerPid, DateTimeOffset OwnerStarted, string? Line);

/// <summary>The records of the workers in Orca tabs of one agents' session, one JSON file each beside the session's tab files, so a
/// worker whose main's process ended or restarted while it worked still has its answer delivered and its tab and worktree cleared: the
/// thread that hired it does that while its process runs, and a sweep does it once that process is gone.</summary>
public static class OrcaWorkerRecords
{
    /// <summary>The parent label of a producer main's worker.</summary>
    public const string ProducerParent = "producer";

    /// <summary>The start of every consumer worker's tab label.</summary>
    public const string WorkerLead = "consumer-worker-";

    /// <summary>How often the producer sweeps, at most.</summary>
    public const int SweepMs = 30000;

    /// <summary>How long a record a sweep took stays taken before another sweep may take it, as when the sweeping process ended.</summary>
    static readonly TimeSpan StaleClaim = TimeSpan.FromMinutes(10);

    const string Claimed = ".taken";

    /// <summary>The folder of the worker records of the agents' session.</summary>
    public static string Folder(string session) => Path.ChangeExtension(OrderJournal.Of(session), ".orca-workers");

    static string FileOf(string session, string label) => Path.Combine(Folder(session), label + ".json");

    /// <summary>The folder Orca makes its worktrees under.</summary>
    public static string Workspaces => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "orca", "workspaces");

    /// <summary>A new record of worker label, hired by this process for parent.</summary>
    public static WorkerRecord New(string label, string session, string? worktree, string task, string parent)
    {
        using var me = Process.GetCurrentProcess();
        return new(label, "", session, worktree, task, parent, DateTimeOffset.Now, false, me.Id, new DateTimeOffset(me.StartTime), null);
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
                ["ownerPid"] = r.OwnerPid, ["ownerStarted"] = r.OwnerStarted.ToString("O", CultureInfo.InvariantCulture), ["line"] = r.Line,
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
            return new(Text("label") ?? "", Text("handle") ?? "", Text("session") ?? "", Text("worktree"), Text("task") ?? "", Text("parent") ?? "",
                Time("started"), delivered, pid, Time("ownerStarted"), Text("line"));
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

    /// <summary>Marks the taken record label delivered, then drops it.</summary>
    public static void Done(string session, string label)
    {
        var taken = FileOf(session, label) + Claimed;
        if (Read(taken) is { } r) Write(taken, r with { Delivered = true });
        try { File.Delete(taken); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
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
        foreach (var (found, taken, written) in All(session))
        {
            if (found.Delivered || !whose(found.Parent)) continue;
            if (taken)
            {
                if (DateTime.Now - written > StaleClaim) Release(session, found);
                continue;
            }
            // While the process that hired the worker runs, its thread delivers the line.
            if (found.OwnerPid > 0 && OrcaSeat.Runs(found.OwnerPid, found.OwnerStarted)) continue;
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
                Close(orca, r);
                if (r.Worktree is { } tree && Directory.Exists(tree) && OrcaWorktrees.Leave(orca, tree) is { } kept) line += $"\n\nIts worktree {tree} was kept: {kept}";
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
    static void Close(IOrca orca, WorkerRecord r)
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

    static bool Under(string path, string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return full.StartsWith(top, StringComparison.OrdinalIgnoreCase);
    }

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
                const string lead = "Your folder is ";
                var end = task.IndexOf(", a worktree", StringComparison.Ordinal);
                if (task.StartsWith(lead, StringComparison.Ordinal) && end > lead.Length && OrcaPlaces.Same(task[lead.Length..end], path)) return true;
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
        return notes;
    }
}
