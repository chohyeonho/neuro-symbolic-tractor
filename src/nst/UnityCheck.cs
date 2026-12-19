using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The one resident check editor of a Unity repository, which every worker shares in turn instead of starting its own: it
/// stands in the repository's check worktree, the editor folder of its Orca workspace, made once by nst from the repository's own
/// checkout and never removed by a sweep, since every sweep removes only worktrees named consumer-worker- or an order's own.</summary>
/// <remarks>unity-test and unity-recompile called on a worker's worktree run on the check worktree, one turn at a time: each call holds a
/// ticket in the repository's queue under nst's state, the oldest ticket has the turn, and a call behind it returns at once with its place.
/// A turn with no other call waiting checks out the worker's HEAD commit, detached; the unity-recompile and unity-test calls that
/// piled up meanwhile run together as one batch, merged and compiled once, in UnityCheckBatch.cs. The worker's own worktree is never
/// touched: nothing of it is committed or stashed, and an uncommitted change is only named.</remarks>
public static partial class UnityActions
{
    /// <summary>Where a worker's Unity call runs: the repository's main checkout, its check worktree, the check editor's project inside
    /// it, the worker's worktree, and why the check worktree cannot be used, when it cannot.</summary>
    public sealed record CheckSpot(string Main, string Root, string Project, string Worker, string? Problem);

    /// <summary>What a turn on the check editor runs through, so a turn can be tried without an editor: the queue's folder, the call's
    /// deadline, the editor's script eval (null when none is up), the package step (project, ask, started, deadline), and the compile,
    /// which gives this compile's raw error lines, as CompileOn does; then, each left out by a turn tried without them: Owner, the nst
    /// agent the call comes from, kept in its ticket (none when null); Runs, whether a process of that id started then still runs (every
    /// one does when null); Now, the clock; Unread, how long a ticket whose turn came, or a result, waits for its owner's call (the
    /// CheckTurnUnreadMs setting when null); Self, the process that runs the turn now (this process when null); and Restart, which ends
    /// the check editor and starts it again when it gives no answer on the way out of play mode, returning what it did in one line
    /// (no restart when null), with Sleep, the wait between two asks on that way (the thread's sleep when null); and Leased, whether
    /// a process holds the lease of the queue's batch now, so runs it (the lease itself is tried when null); and Tests, which runs
    /// the tests of a unity-test call of a batch on the check project as it stands (output, project, the call's arguments as its
    /// ticket keeps them, deadline), with no checkout and no compile of its own; when null no unity-test call joins a batch.</summary>
    public sealed record CheckHooks(
        string Queue,
        DateTime Deadline,
        Func<Func<string, string?>?> Eval,
        Func<TextWriter, string, bool, DateTime, DateTime, int> Packages,
        Func<TextWriter, string, DateTime, (int Code, List<string>? Errors)> Compile,
        Func<(int Pid, DateTimeOffset Started)?>? Owner = null,
        Func<int, DateTimeOffset, bool>? Runs = null,
        Func<DateTimeOffset>? Now = null,
        TimeSpan? Unread = null,
        Func<(int Pid, DateTimeOffset Started)>? Self = null,
        Func<string>? Restart = null,
        Action<TimeSpan>? Sleep = null,
        Func<bool>? Leased = null,
        Func<TextWriter, string, string[], DateTime, int>? Tests = null)
    {
        /// <summary>The clock the way out of play mode is timed by, the hooks' own Now when given.</summary>
        public DateTime PlayClock() => Now is { } now ? now().UtcDateTime : DateTime.UtcNow;

        /// <summary>The wait between two asks on the way out of play mode, the thread's own sleep when none is given.</summary>
        public void PlaySleep(TimeSpan span) { if (Sleep is { } sleep) sleep(span); else Thread.Sleep(span); }
    }

    /// <summary>The name of a repository's check worktree folder in its Orca workspace.</summary>
    const string CheckFolder = "editor";

    /// <summary>The check spot of project when it lies in a linked worktree of a Unity repository other than the check worktree, making
    /// the check worktree from the worktree's HEAD when it is missing; null when the call runs on project itself, as on a main checkout.</summary>
    static CheckSpot? CheckPlace(TextWriter output, string project)
    {
        if (EditorVersion(project) is null || WorktreeOf(project) is not { } tree || IsCheckProject(project)) return null;
        if (OrcaPlaces.Checkout(tree) is not { } main) return null;
        main = Norm(main);
        var root = Norm(Path.Combine(OrcaWorkerRecords.Workspaces, Path.GetFileName(main), CheckFolder));
        var check = Norm(Path.Combine(root, Path.GetRelativePath(tree, project)));
        string? problem = null;
        if (!File.Exists(Path.Combine(root, ".git")))
        {
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
                problem = $"{root} exists and is no git worktree, so the check worktree cannot be made there; move that folder away";
            else if (HeadOf(tree) is not { } head) problem = $"the HEAD commit of {tree} cannot be read";
            else
            {
                var (code, said, err) = Proc.Run("git", ["-C", main, "worktree", "add", "--detach", root, head], main, 900000);
                if (code != 0) problem = $"git worktree add of the check worktree {root} failed: {(err + " " + said).Trim()}";
                else output.WriteLine($"made the check worktree {root} of {main} at {head[..7]}, where the repository's resident check editor runs");
            }
        }
        if (problem is null) Remember(check);
        return new(main, root, check, tree, problem);
    }

    /// <summary>Whether project lies in a repository's check worktree, the editor folder of an Orca workspace.</summary>
    static bool IsCheckProject(string project) =>
        WorktreeOf(Norm(project)) is { } tree && string.Equals(Path.GetFileName(tree), CheckFolder, StringComparison.OrdinalIgnoreCase)
        && Path.GetDirectoryName(Path.GetDirectoryName(tree)) is { } top && string.Equals(Norm(top), Norm(OrcaWorkerRecords.Workspaces), StringComparison.OrdinalIgnoreCase);

    /// <summary>The file listing every check editor's project, so the producer's sweep starts each again when it is not running.</summary>
    static string CheckList() => Path.Combine(StateDir(), "unity-check", "projects.txt");

    static void Remember(string check)
    {
        var file = CheckList();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var _ = Hold("list");
        var known = File.Exists(file) ? File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0).ToList() : [];
        if (known.Any(k => string.Equals(k, check, StringComparison.OrdinalIgnoreCase))) return;
        known.Add(check);
        File.WriteAllLines(file, known);
    }

    /// <summary>Starts the check editor of every check worktree nst made that has no editor up, without waiting for it, as the producer's
    /// sweep does; returns a line per editor started.</summary>
    public static IReadOnlyList<string> KeepCheckEditors()
    {
        var notes = new List<string>();
        var file = CheckList();
        if (!File.Exists(file)) return notes;
        foreach (var project in File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0))
            if (Rouse(project) is { } said) notes.Add($"nst: the resident check editor of {project} was not running, so nst started it again: {said}");
        return notes;
    }

    /// <summary>Starts the check editor on project when none has it open, without waiting for its server, keeping the hidden desktop open
    /// on a thread of its own until the server answers or the editor ends; returns what the start said, or null when it was up already.</summary>
    static string? Rouse(string project)
    {
        if (!Directory.Exists(project) || EditorVersion(project) is not { } version || Up(project) is not null || Held(project)) return null;
        var said = new StringWriter();
        var pid = Start(said, project, version, out var desktop);
        if (desktop != IntPtr.Zero)
            new Thread(() =>
            {
                var until = DateTime.UtcNow + TimeSpan.FromMinutes(30);
                while (DateTime.UtcNow < until && Runs(pid) && Up(project) is null) Thread.Sleep(5000);
                CloseDesktop(desktop);
            }) { IsBackground = true, Name = "check editor desktop" }.Start();
        return string.Join(" ", said.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The HEAD commit of folder's repository, or null when git cannot read it.</summary>
    static string? HeadOf(string folder)
    {
        var (code, said, _) = Proc.Run("git", ["-C", folder, "rev-parse", "HEAD"], folder, 30000);
        return code == 0 && said.Trim().Length >= 7 ? said.Trim() : null;
    }

    /// <summary>The changed or untracked paths of folder's worktree, as git status lists them.</summary>
    static List<string> Uncommitted(string folder)
    {
        var (code, said, _) = Proc.Run("git", ["-C", folder, "status", "--porcelain"], folder, 60000);
        return code != 0 ? [] : said.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Length > 3 ? l[3..].Trim() : l.Trim()).ToList();
    }

    /// <summary>How long a waiting ticket and a batch's member keep their place with no call: an hour. A batch holds the turn while a
    /// process runs it, its runner alive or its lease held, and once none does only for Unread, as a ticket whose turn came.</summary>
    static readonly TimeSpan StaleWait = TimeSpan.FromHours(1);

    /// <summary>The setting, in the machine file or else Directory.Build.props, of how long a ticket whose turn came, or a result kept
    /// for its owner, waits for its owner's call before it leaves the queue.</summary>
    public const string UnreadSetting = "CheckTurnUnreadMs";

    /// <summary>How long a ticket whose turn came and that no call runs now, or a result not read yet, waits for its owner's call: the
    /// machine file's CheckTurnUnreadMs when it is a positive whole number, else the setting's own, three minutes. A ticket a call
    /// runs now, its runner process alive, is kept however long that call takes.</summary>
    static TimeSpan Unread()
    {
        try
        {
            if (Settings.Machine().TryGetValue(UnreadSetting, out var set) && set.Count > 0
                && int.TryParse(set[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms) && ms > 0)
                return TimeSpan.FromMilliseconds(ms);
        }
        catch (InvalidOperationException) { }
        return TimeSpan.FromMilliseconds(Settings.Positive(UnreadSetting));
    }

    /// <summary>The nst agent a call comes from: this process when its command line names an agent, else the nearest process above it
    /// that does, with when it started; null when there is none, as for a call typed by hand.</summary>
    static (int Pid, DateTimeOffset Started)? CallerAgent()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var ids = new List<long> { Environment.ProcessId };
            ids.AddRange(ShellChildren.Above(ShellChildren.Snapshot(), Environment.ProcessId, ShellChildren.Born));
            foreach (var id in ids)
            {
                var line = CommandLine((int)id);
                if (!line.Contains("nst", StringComparison.OrdinalIgnoreCase) || !line.Contains(" agent ", StringComparison.OrdinalIgnoreCase)) continue;
                using var process = Process.GetProcessById((int)id);
                return ((int)id, new DateTimeOffset(process.StartTime));
            }
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception) { }
        return null;
    }

    /// <summary>This process and when it started, as the runner of a turn is kept in its ticket.</summary>
    static (int Pid, DateTimeOffset Started) ThisProcess()
    {
        using var me = Process.GetCurrentProcess();
        return (me.Id, new DateTimeOffset(me.StartTime));
    }

    /// <summary>The queue's log, one line per ticket or batch that left the queue without its owner reading it; no .json, so no ticket.</summary>
    public static string QueueLog(string queue) => Path.Combine(queue, "queue.log");

    static void Logged(string queue, DateTimeOffset now, string line)
    {
        try { File.AppendAllText(QueueLog(queue), $"{now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}", new UTF8Encoding(false)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string Minutes(TimeSpan span) => span.TotalSeconds < 120 ? $"{span.TotalSeconds:0} s" : $"{span.TotalMinutes:0.#} min";

    /// <summary>Runs one call of a worker on the repository's check editor in its turn, through the real editor, packages and compile.</summary>
    static int Turn(TextWriter output, CheckSpot spot, string action, string[] args, Func<TextWriter, string, DateTime, int>? run)
    {
        using var http = new HttpClient { Timeout = RequestTimeout };
        var hooks = new CheckHooks(Path.Combine(StateDir(), "unity-check", Key(spot.Main)), Deadline(),
            () => Up(spot.Project) is not null ? code => EvalOn(http, spot.Project, code) : null,
            (o, project, ask, started, deadline) => Packages(o, project, PackagesState(project), ask, started, deadline, ResolveOn),
            CompileOn, CallerAgent, (pid, started) => OrcaSeat.Runs(pid, started),
            Restart: () => RestartCheckEditor(http, spot.Project, action, Deadline()),
            // A unity-test call of a batch, run by whichever of the batch's calls runs it, from the arguments its ticket keeps:
            // the mode, the filter and the filter's kind, as Test hands them to Turn.
            Tests: (o, project, a, deadline) => TestOn(o, project, a.Length > 0 ? a[0] : "EditMode", a.Length > 0 && a[0] == "PlayMode" ? "playmode" : "editor",
                a.Length > 1 ? a[1] : "", a.Length > 2 && a[2].Length > 0 ? a[2] : "Assembly", deadline));
        return TurnOn(output, spot, action, args, hooks, run);
    }

    /// <summary>Ends the check editor nst started on project, as unity-close does, and starts it again as the resident check editor is
    /// started, whatever the free memory, waiting for its pipeline server until the deadline; returns what was done, in one line. An
    /// editor nst did not start is not touched, and none is then started.</summary>
    static string RestartCheckEditor(HttpClient http, string project, string action, DateTime deadline)
    {
        var said = new StringWriter();
        var pids = NstEditors(project);
        if (pids.Count == 0) said.WriteLine($"nst started no editor on {project} that still runs, so none was ended");
        foreach (var pid in pids) Quit(said, project, pid);
        // The lock file of an ended editor is free a moment after its process is gone.
        for (var i = 0; i < 10 && Held(project); i++) Thread.Sleep(1000);
        if (Open(said, http, project, action, deadline) is { } server) said.WriteLine($"the check editor is ready again: pid {server.Pid}, port {server.Port}");
        return string.Join("; ", said.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0));
    }

    /// <summary>Runs one call of a worker on the repository's check editor in its turn: queues it, and when it has the turn, either runs it
    /// alone, checking out the worker's HEAD, compiling first for a test, until it ends or the deadline comes, keeping the turn while it
    /// runs; or, with others waiting, runs every waiting unity-recompile and unity-test as one batch; a call whose batch ended reads
    /// its own share. run is the call's run on the check project, the compile's report when null.</summary>
    public static int TurnOn(TextWriter output, CheckSpot spot, string action, string[] args, CheckHooks hooks, Func<TextWriter, string, DateTime, int>? run = null, bool again = false)
    {
        if (spot.Problem is { } problem) { output.WriteLine(problem); return 1; }
        run ??= (o, project, deadline) => Reported(o, project, hooks.Compile(o, project, deadline));
        var deadline = hooks.Deadline;
        if (HeadOf(spot.Worker) is not { } head) { output.WriteLine($"the HEAD commit of {spot.Worker} cannot be read"); return 1; }
        var dirty = again ? [] : Uncommitted(spot.Worker);
        if (dirty.Count > 0)
            output.WriteLine($"{spot.Worker} has uncommitted changes, which this check does not see, since it runs on the commit {head[..7]}; commit them and call again to check them: {string.Join(", ", dirty.Take(20))}{(dirty.Count > 20 ? $" and {dirty.Count - 20} more" : "")}");
        var what = $"{action} {string.Join(" ", args.Where(a => a.Length > 0))}".Trim();
        var queue = hooks.Queue;
        Directory.CreateDirectory(queue);
        var mine = Path.Combine(queue, Key(spot.Worker + "|" + action + "|" + string.Join("|", args)) + ".json");
        var batchFile = BatchFile(queue);
        string phase;
        JsonObject? batch = null;
        var clock = hooks.Now ?? (() => DateTimeOffset.Now);
        var runs = hooks.Runs ?? ((_, _) => true);
        var self = hooks.Self ?? ThisProcess;
        // Whether the process a ticket keeps under key, its owner or its runner, still runs; null when the ticket keeps none.
        bool? Alive(JsonObject t, string key) =>
            Int(t[key]) is > 0 and var pid && DateTimeOffset.TryParse(Text(t[key + "Started"]), out var born) ? runs(pid, born) : null;
        using (Hold(spot.Main))
        {
            var now = clock();
            var unread = hooks.Unread ?? Unread();
            var tickets = Tickets(queue);
            var running = ReadObject(batchFile);
            // A batch a call runs now is kept however long: its runner process alive, or its lease held, which every nst holds while
            // it runs a batch, one from before batches kept their runner too, so a batch whose file keeps no runner is told by the
            // lease alone. One a call left in order, marked idle, waits for a call of its members as a ticket whose turn came does,
            // whatever its phase; one cut, its process gone with no idle mark, leaves at once.
            var driven = running is null ? null : Alive(running, "runner");
            var held = unread;
            // This call, when it is one of the batch's own, is the call that came for it.
            var member = running is not null && ReadObject(mine) is { } self0 && Text(self0["phase"]) == "batched" && Text(self0["batch"]) == Text(running["id"]);
            var ran = DateTimeOffset.MinValue;
            var leased = running is not null && driven != true && (hooks.Leased ?? (() => DriveLease.Held(spot.Main)))();
            // A batch no process runs that no call left in order, with no idle mark, was cut: the process that ran it ended, as a
            // stopped worker's or one ended at its tool's limit, so no one goes on with it, and it leaves at once with the next call of
            // any, its own calls too, which wait again and are gathered anew; a call takes it over only while it holds its lease.
            if (running is not null && driven != true && !leased && running["idle"] is null)
            {
                var runner = Int(running["runner"]) is > 0 and var gone ? $"the process that ran it, pid {gone}, ended" : "no process runs it and none holds its lease";
                var line = $"the batch {Short(Text(running["id"]))} on the check editor left the check queue: {runner} before it left the turn, so its calls wait again";
                output.WriteLine(line);
                Logged(queue, now, line);
                File.Delete(batchFile);
                running = null;
            }
            else if (running is not null && driven != true && !member && !leased && (!DateTimeOffset.TryParse(Text(running["touched"]), out ran) || now - ran > held))
            {
                var line = $"the batch {Short(Text(running["id"]))} on the check editor left the check queue: no process runs it and no call of its members came within {Minutes(held)}, since {ran:HH:mm:ss}, so its calls wait again";
                output.WriteLine(line);
                Logged(queue, now, line);
                File.Delete(batchFile);
                running = null;
            }
            var active = 0;
            foreach (var (file, t) in tickets)
            {
                var state = Text(t["phase"]);
                // A member of a batch that is no longer running, as one cut off, waits again.
                if (state == "batched" && (running is null || Text(t["batch"]) != Text(running["id"]))) { Reset(t); state = "waiting"; File.WriteAllText(file, t.ToJsonString()); }
                var front = state != "done" && active == 0;
                if (state != "done") active++;
                // The ticket with the turn, which no batch holds: when its turn came is kept once, so its owner has the whole time from then.
                var turn = front && state != "batched";
                if (turn && t["turnAt"] is null) { t["turnAt"] = now.ToString("o"); File.WriteAllText(file, t.ToJsonString()); }
                if (string.Equals(file, mine, StringComparison.OrdinalIgnoreCase)) continue;
                var touched = DateTimeOffset.TryParse(Text(t["touched"]), out var at) ? at : DateTimeOffset.MinValue;
                if (turn && DateTimeOffset.TryParse(Text(t["turnAt"]), out var came) && came > touched) touched = came;
                // A ticket whose worktree is gone, as a worker's removed after its answer, has no one to call for it again, and neither
                // has one whose owner, the nst agent it came from, ended.
                var gone = !Directory.Exists(Text(t["worker"]));
                var ended = !gone && Alive(t, "owner") == false;
                // A turn a call runs now, its process alive, is kept however long since its ticket was last written.
                var busy = turn && Alive(t, "runner") == true;
                var limit = turn || state == "done" ? unread : StaleWait;
                if (!gone && !ended && (busy || now - touched <= limit)) continue;
                var why = gone ? "its worktree is gone"
                    : ended ? $"its owner, the nst agent of pid {Int(t["owner"])}, ended"
                    : state == "done" ? $"its result was not read within {Minutes(unread)}, since {touched:HH:mm:ss}"
                    : turn ? $"its turn came and no call came for it within {Minutes(unread)}, since {touched:HH:mm:ss}; its owner's next call queues it again"
                    : $"no call came for it since {touched:HH:mm:ss}";
                var left = $"the queued {Text(t["what"])} of {Text(t["worker"])} left the check queue: {why}";
                output.WriteLine(left);
                Logged(queue, now, left);
                File.Delete(file);
                // The next ticket has the turn from now.
                if (state != "done") active--;
            }
            tickets = tickets.Where(t => File.Exists(t.File)).ToList();
            // A batch none of whose calls is left in the queue has no one to run it, so the turn goes on.
            if (running is not null && !tickets.Any(t => Text(t.Ticket["phase"]) == "batched" && Text(t.Ticket["batch"]) == Text(running["id"])))
            {
                var line = $"the batch {Short(Text(running["id"]))} on the check editor left the check queue: none of its calls is left in the queue";
                output.WriteLine(line);
                Logged(queue, now, line);
                File.Delete(batchFile);
                running = null;
            }
            var own = tickets.FirstOrDefault(t => string.Equals(t.File, mine, StringComparison.OrdinalIgnoreCase)).Ticket;
            if (own is null)
            {
                own = new JsonObject { ["worker"] = spot.Worker, ["what"] = what, ["made"] = now.ToString("o"), ["phase"] = "waiting" };
                tickets.Add((mine, own));
            }
            if (Text(own["head"]) != head) { own["head"] = head; Reset(own); }
            own["touched"] = now.ToString("o");
            // The call's arguments as they were given, empty ones too, so another call of a batch can run this call's tests; a ticket
            // made by an nst from before tickets kept them gets them with its owner's next call, and until then runs alone.
            own["args"] = new JsonArray(args.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray());
            // The nst agent the call comes from, so a ticket whose owner ended leaves the queue with the next call of any other.
            if (hooks.Owner?.Invoke() is { } owner) { own["owner"] = owner.Pid; own["ownerStarted"] = owner.Started.ToString("o"); }
            // A call whose batch ended reads its own share of it, once.
            if (Text(own["phase"]) == "done")
            {
                File.Delete(mine);
                output.WriteLine(Text(own["said"]));
                return Int(own["code"]);
            }
            // A call its batch sent to run alone is told why, once.
            if (own["note"] is { } note) { output.WriteLine(Text(note)); own.Remove("note"); }
            File.WriteAllText(mine, own.ToJsonString());
            var queued = tickets.Where(t => Text(t.Ticket["phase"]) != "done").ToList();
            var place = queued.FindIndex(t => string.Equals(t.File, mine, StringComparison.OrdinalIgnoreCase));
            if (running is not null)
            {
                var id = Text(running["id"]);
                if (Text(own["phase"]) == "batched" && Text(own["batch"]) == id) batch = running;
                else
                {
                    var members = queued.Count(t => Text(t.Ticket["phase"]) == "batched");
                    var ahead = queued.Take(place).Count(t => Text(t.Ticket["phase"]) != "batched");
                    output.WriteLine($"{Harness.QueueWaitLead}{spot.Main}: place {members + ahead + 1} of {queued.Count}, behind the batch {Short(id)} of {members} call{(members == 1 ? "" : "s")} on the check editor {spot.Project}; go on with other work and call {what} on {spot.Worker} again to run or read it in its turn");
                    if (Rouse(spot.Project) is { } said) output.WriteLine($"the check editor was not running, so it was started: {said}");
                    return 1;
                }
            }
            else if (place > 0)
            {
                var first = queued[0].Ticket;
                output.WriteLine($"{Harness.QueueWaitLead}{spot.Main}: place {place + 1} of {queued.Count}, behind {Text(first["what"])} of {Text(first["worker"])} on the check editor {spot.Project}; go on with other work and call {what} on {spot.Worker} again to run or read it in its turn");
                if (Rouse(spot.Project) is { } said) output.WriteLine($"the check editor was not running, so it was started: {said}");
                return 1;
            }
            // The call with the turn takes every call that waits with it into one batch, unity-test calls too, unless it was sent to
            // run alone or is a unity-test this nst cannot run for another call; a call that runs on its own HEAD, as one sent to run
            // alone, still takes the calls that wait on the same commit, so they share its one checkout and compile.
            else if (Text(own["phase"]) == "waiting" && (action == "unity-recompile" || action == "unity-test" && hooks.Tests is not null))
            {
                if (own["alone"] is null) batch = Gather(output, spot, queued, batchFile, now, self(), hooks.Tests is not null);
                batch ??= GatherOwn(output, queued, head, batchFile, now, self(), hooks.Tests is not null);
            }
            phase = Text(own["phase"]);
            if (batch is null)
            {
                var me = self();
                // Another call of the same owner that runs this turn now keeps it; this one only reads it later.
                if (Alive(own, "runner") == true && Int(own["runner"]) != me.Pid)
                {
                    output.WriteLine($"the turn on the check editor {spot.Project} is {spot.Worker}'s and another call of it runs {what} now; call {what} on {spot.Worker} again to read it");
                    return 1;
                }
                // The process that runs the turn, so no other call takes the ticket for one its owner left while this call still runs.
                own["runner"] = me.Pid;
                own["runnerStarted"] = me.Started.ToString("o");
                File.WriteAllText(mine, own.ToJsonString());
            }
        }
        if (batch is not null) return DriveBatch(output, spot, action, args, hooks, run, what, batch);
        try { return Go(); }
        finally
        {
            // The call ended, so the ticket it leaves, when it kept its turn, waits for its owner's next call from now.
            using (Hold(spot.Main))
                if (ReadObject(mine) is { } t && t["runner"] is not null) { t.Remove("runner"); t.Remove("runnerStarted"); File.WriteAllText(mine, t.ToJsonString()); }
        }

        void Mark(string to, Action<JsonObject>? more = null)
        {
            using (Hold(spot.Main))
                if (File.Exists(mine) && JsonNode.Parse(File.ReadAllText(mine)) is JsonObject t) { t["phase"] = to; t["touched"] = clock().ToString("o"); more?.Invoke(t); File.WriteAllText(mine, t.ToJsonString()); }
        }
        JsonObject? Ticket()
        {
            using (Hold(spot.Main))
                return File.Exists(mine) ? JsonNode.Parse(File.ReadAllText(mine)) as JsonObject : null;
        }
        int Done(int code)
        {
            int left;
            using (Hold(spot.Main)) { if (File.Exists(mine)) File.Delete(mine); left = Waiting(queue); }
            output.WriteLine($"the turn on the check editor ends{(left > 0 ? $"; {left} call{(left == 1 ? "" : "s")} wait{(left == 1 ? "s" : "")} behind it" : "")}");
            return code;
        }
        int Kept()
        {
            Mark(phase);
            output.WriteLine($"this call keeps its turn on the check editor {spot.Project}; call {what} on {spot.Worker} again to read it");
            return 1;
        }

        int Go()
        {
        output.WriteLine($"the turn on the check editor {spot.Project} is {spot.Worker}'s, for {what} on {head[..7]}");
        if (phase == "waiting" || !string.Equals(HeadOf(spot.Root), head, StringComparison.OrdinalIgnoreCase))
        {
            int CheckOut()
            {
                // The check worktree is nst's own: what an editor wrote there is dropped, so the worker's commit is checked as it is.
                var (code, said, err) = Proc.Run("git", ["-C", spot.Root, "checkout", "--detach", "--force", head], spot.Root, 600000);
                if (code != 0) { output.WriteLine($"git checkout of {head[..7]} in the check worktree {spot.Root} failed: {(err + " " + said).Trim()}"); return 1; }
                output.WriteLine($"checked out {head[..7]} of {spot.Worker}, detached, in the check worktree {spot.Root}");
                return 0;
            }
            // An editor left in play mode takes no compile and runs no test, so it is brought into edit mode, its play mode start scene
            // cleared, before the commit changes; one that stays in play mode keeps its commit, and the turn is let go.
            // An editor that gives no answer on the way is restarted once, and the call goes on with the one started.
            if (EditModeThenCheckout(output, hooks.Eval(), hooks.PlayClock, hooks.PlaySleep, CheckOut, hooks.Restart) != 0) return Done(1);
            phase = "packages";
            Mark(phase, t => { t.Remove("packagesStarted"); t.Remove("packagesFailed"); });
        }
        if (phase == "packages")
        {
            // A checkout that changed the package files is resolved by the check editor before anything compiles; the first call of
            // the step asks for the resolve, and a call after one that kept its turn waits on it without asking again.
            var ask = !DateTimeOffset.TryParse(Text(Ticket()?["packagesStarted"]), out var since);
            var started = ask ? DateTime.UtcNow : since.UtcDateTime;
            if (ask) Mark(phase, t => t["packagesStarted"] = DateTimeOffset.Now.ToString("o"));
            var packages = hooks.Packages(output, spot.Project, ask, started, deadline);
            if (packages == Going) return Kept();
            phase = "checkedout";
            Mark(phase, t => { if (packages != 0) t["packagesFailed"] = true; });
        }
        // A failed resolve is told apart from the compile, which still runs once, and the call ends failed even when the compile passes.
        var resolveFailed = Ticket()?["packagesFailed"]?.GetValue<bool>() == true;
        if (action == "unity-test" && phase == "checkedout")
        {
            var compiled = Reported(output, spot.Project, hooks.Compile(output, spot.Project, deadline));
            if (compiled == Going) return Kept();
            if (compiled != 0) { output.WriteLine($"the tests were not run, since the scripts of {head[..7]} did not compile{(resolveFailed ? ", after the package resolve failed as said above" : "")}"); return Done(1); }
            phase = "compiled";
            Mark(phase);
        }
        var result = run(output, spot.Project, deadline);
        if (result == Going) return Kept();
        if (resolveFailed) output.WriteLine($"the package resolve of {head[..7]} failed, as said above, so this call ends failed whatever its {(action == "unity-test" ? "tests" : "compile")} gave");
        return Done(resolveFailed ? 1 : result);
        }
    }

    /// <summary>The queue's tickets, oldest first; a file that is no ticket is dropped.</summary>
    static List<(string File, JsonObject Ticket)> Tickets(string queue)
    {
        var tickets = new List<(string File, JsonObject Ticket)>();
        foreach (var file in Directory.GetFiles(queue, "*.json"))
        {
            if (ReadObject(file) is { } t) tickets.Add((file, t));
            else File.Delete(file);
        }
        return tickets.OrderBy(t => Text(t.Ticket["made"]), StringComparer.Ordinal).ToList();
    }

    /// <summary>How many calls wait in the queue, a share not read yet left out.</summary>
    static int Waiting(string queue) => Tickets(queue).Count(t => Text(t.Ticket["phase"]) != "done");

    /// <summary>A ticket made to wait again from the start, as when its commit changed: no batch, share, run alone or spare kept.</summary>
    static void Reset(JsonObject ticket)
    {
        ticket["phase"] = "waiting";
        foreach (var key in new[] { "batch", "said", "code", "alone", "spared", "note", "packagesStarted", "packagesFailed" }) ticket.Remove(key);
    }

    /// <summary>A JSON object file, or null when it is missing or no object.</summary>
    static JsonObject? ReadObject(string file)
    {
        try { return File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null; }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>A short key of a path or a call, for a file or mutex name.</summary>
    static string Key(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToLowerInvariant())))[..12];

    /// <summary>Holds the check queue's mutex of what, released when disposed.</summary>
    static Lease Hold(string what) => new(new Mutex(false, @"Local\nst-unity-check-" + Key(what)));

    sealed class Lease : IDisposable
    {
        readonly Mutex mutex;
        readonly bool owned;

        public Lease(Mutex mutex)
        {
            this.mutex = mutex;
            try { owned = mutex.WaitOne(30000); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned) { mutex.Dispose(); throw new InvalidOperationException("the check queue's lock was not free within 30 seconds"); }
        }

        public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
    }
}
