using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Shows a repository's check queue as it stands, since the queue lies under nst's state, which no agent reads by read: each
/// ticket, the running batch and the end of queue.log.</summary>
/// <remarks>It only reads: no ticket is written, dropped or given the turn, no file that is no ticket is removed, and the queue's lock is
/// not taken, so it answers while a call holds the queue too; a ticket being written at that moment shows as unreadable once.</remarks>
public static partial class UnityActions
{
    /// <summary>How many of queue.log's last lines unity-queue prints.</summary>
    public const int QueueLogLines = 20;

    [NstAction("unity-queue", "print the check queue of a Unity repository as it stands, changing nothing, since no agent can read nst's state folder by read: checkout is a folder of the repository, a full path, its own checkout, its check worktree or any worktree of it, a worker's too; prints the queue's folder, then each ticket oldest first, a waiting one with its place and a result kept unread as result: its call (the action and its args) and worktree, its ticket file, commit and phase, when it came, when its turn came, when it was last called, whether its owner nst agent and the process running it live, whether its worktree is still there, and whether it is done, with its code; then the batch running on the check editor, with its phase (merge, packages, compile or tests), times, runner, whether a process holds its lease and so runs it now, and calls, each with what the batch gave it so far and a unity-test call with where its tests stand (run once the compile passes, run now, wait behind earlier ones, passed or failed on the merged commit, or not run there), or that none runs; then the last 20 lines of queue.log, the calls and batches that left the queue unread; it writes, drops and starts nothing, makes no check worktree and takes no turn", 8)]
    public static int QueueShown(TextWriter output, string checkout)
    {
        var folder = Norm(checkout);
        if (!Directory.Exists(folder)) { output.WriteLine($"there is no folder {folder}"); return 1; }
        if (MainOf(folder) is not { } main) { output.WriteLine($"{folder} lies in no git repository nst can name the main checkout of, so it has no check queue"); return 1; }
        var queue = Path.Combine(StateDir(), "unity-check", Key(main));
        output.WriteLine($"the check queue of {main} is {queue}");
        QueueReport(output, queue, DateTimeOffset.Now, (pid, started) => OrcaSeat.Runs(pid, started), () => DriveLease.Held(main));
        return 0;
    }

    /// <summary>The main checkout of the repository folder lies in: the nearest folder up from it holding .git, itself when that is the
    /// repository's own folder, else the checkout its worktree belongs to; null when there is none.</summary>
    static string? MainOf(string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git)) return Norm(dir.FullName);
            if (File.Exists(git)) return OrcaPlaces.Checkout(Norm(dir.FullName)) is { } main ? Norm(main) : null;
        }
        return null;
    }

    /// <summary>Prints the queue folder's tickets, running batch and the last lines of its log, reading only: now is the clock the ages
    /// are told against, runs says whether a process of that id started then still runs (not told when null), and leased whether a
    /// process holds the running batch's lease now, which every nst holds while it runs a batch (not told when null).</summary>
    public static void QueueReport(TextWriter output, string queue, DateTimeOffset now, Func<int, DateTimeOffset, bool>? runs = null, Func<bool>? leased = null)
    {
        if (!Directory.Exists(queue)) { output.WriteLine($"there is no folder {queue} yet: no call has queued for this repository's check editor"); return; }
        var tickets = new List<(string File, JsonObject Ticket)>();
        var unreadable = new List<string>();
        foreach (var file in Directory.GetFiles(queue, "*.json"))
        {
            if (ReadObject(file) is { } t) tickets.Add((file, t));
            else unreadable.Add(Path.GetFileName(file));
        }
        tickets = tickets.OrderBy(t => Text(t.Ticket["made"]), StringComparer.Ordinal).ToList();
        string When(JsonNode? node, string none) =>
            DateTimeOffset.TryParse(Text(node), out var at) ? $"{at:yyyy-MM-dd HH:mm:ss} ({Minutes(now - at)} ago)" : none;
        string Lives(JsonObject t, string key)
        {
            var pid = Int(t[key]);
            if (pid <= 0) return "none kept";
            if (!DateTimeOffset.TryParse(Text(t[key + "Started"]), out var born)) return $"pid {pid}, its start not kept";
            return runs is null ? $"pid {pid}" : runs(pid, born) ? $"pid {pid}, lives" : $"pid {pid}, ended";
        }
        var results = tickets.Count(t => Text(t.Ticket["phase"]) == "done");
        var calls = tickets.Count - results;
        output.WriteLine($"{calls} call{(calls == 1 ? "" : "s")} in the queue, {results} result{(results == 1 ? "" : "s")} kept unread{(unreadable.Count > 0 ? $", {unreadable.Count} file{(unreadable.Count == 1 ? "" : "s")} not readable as a ticket now: {string.Join(", ", unreadable)}" : "")}");
        var place = 0;
        foreach (var (file, t) in tickets)
        {
            var phase = Text(t["phase"]);
            var done = phase == "done";
            var worker = Text(t["worker"]);
            output.WriteLine($"{(done ? "result" : $"place {++place}")}: {Text(t["what"])} of {worker}");
            output.WriteLine($"  ticket {Path.GetFileName(file)}, commit {Seven(Text(t["head"]))}, phase {(phase.Length > 0 ? phase : "none")}{(Text(t["batch"]).Length > 0 ? $", batch {Short(Text(t["batch"]))}" : "")}{(t["alone"] is not null ? ", runs alone" : "")}{(t["spared"] is not null ? ", spared once from a failed batch" : "")}");
            output.WriteLine($"  came {When(t["made"], "at a time not kept")}; turn came {When(t["turnAt"], "not yet")}; last called {When(t["touched"], "at a time not kept")}");
            output.WriteLine($"  owner agent: {Lives(t, "owner")}; runner: {Lives(t, "runner")}; worktree {(Directory.Exists(worker) ? "there" : "gone")}");
            output.WriteLine(done ? $"  done: code {Int(t["code"])}, its result of {Text(t["said"]).Length} characters kept for its owner's next call" : "  not done");
        }
        if (ReadObject(BatchFile(queue)) is not { } batch) output.WriteLine(File.Exists(BatchFile(queue)) ? $"the batch file {BatchFile(queue)} is not readable now" : "no batch runs on the check editor");
        else
        {
            var members = Members(batch);
            output.WriteLine($"batch {Short(Text(batch["id"]))} runs on the check editor: phase {Text(batch["phase"])}, {members.Count} call{(members.Count == 1 ? "" : "s")} on {Text(batch["tipRef"])} {Seven(Text(batch["tip"]))}{(Text(batch["commit"]).Length > 0 ? $", throwaway commit {Seven(Text(batch["commit"]))}" : "")}");
            output.WriteLine($"  made {When(batch["made"], "at a time not kept")}; last run {When(batch["touched"], "at a time not kept")}; runner: {Lives(batch, "runner")}{(batch["idle"] is not null ? "; no call runs it now" : "")}{(leased is null ? "" : leased() ? "; a process holds its lease, so a call runs it now" : "; no process holds its lease, so no call runs it now")}");
            // Each call with what the batch gave it so far, and a unity-test call with where its tests stand: before the compile
            // ends none has run, then they run one at a time in the order the calls came.
            var (shares, alone, again, testing) = (KeptShares(batch), KeptAlone(batch), KeptAgain(batch), Text(batch["phase"]) == "tests");
            var next = testing ? members.FirstOrDefault(m => m.IsTest && !shares.ContainsKey(m.Ticket) && !alone.ContainsKey(m.Ticket) && !again.ContainsKey(m.Ticket)) : null;
            foreach (var m in members)
            {
                var stands = alone.ContainsKey(m.Ticket) ? "runs again alone" : again.ContainsKey(m.Ticket) ? "waits again for the next batch" : shares.TryGetValue(m.Ticket, out var share) ? $"{share.Outcome}, code {share.Code}" : "";
                var tests = !m.IsTest ? ""
                    : (batch["tests"] as JsonObject)?[m.Ticket] is { } ended ? $"tests {Text(ended)}"
                    : stands.Length > 0 ? "tests not run on the merged commit"
                    : !testing ? "tests run once the batch's compile passes"
                    : ReferenceEquals(m, next) ? "tests run now on the merged commit" : "tests wait behind the batch's earlier unity-test calls";
                output.WriteLine($"  {m.What} of {m.Worker}, commit {Seven(m.Head)}, ticket {Path.GetFileName(m.Ticket)}{(stands.Length > 0 ? $", {stands}" : "")}{(tests.Length > 0 ? $", {tests}" : "")}");
            }
        }
        var log = QueueLog(queue);
        if (!File.Exists(log)) { output.WriteLine($"no {log} yet: nothing left the queue unread"); return; }
        try
        {
            var lines = ReadShared(log).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            output.WriteLine($"the last {Math.Min(QueueLogLines, lines.Length)} of {lines.Length} lines of {log}:");
            foreach (var line in lines.TakeLast(QueueLogLines)) output.WriteLine($"  {line}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"{log} could not be read: {e.Message}"); }
    }
}
