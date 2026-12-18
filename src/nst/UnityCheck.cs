using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The one resident check editor of a Unity repository, which every worker shares in turn instead of starting its own: it
/// stands in the repository's check worktree, the editor folder of its Orca workspace, made once by nst from the repository's own
/// checkout and never removed by a sweep, since every sweep removes only worktrees named consumer-worker- or an order's own.</summary>
/// <remarks>unity-test and unity-recompile called on a worker's worktree check out the worker's HEAD commit, detached, in the check
/// worktree and run there, one call at a time: each call holds a ticket in the repository's queue under nst's state, the oldest ticket
/// has the turn, and a call behind it returns at once with its place. The worker's own worktree is never touched: nothing of it is
/// committed or stashed, and an uncommitted change is only named.</remarks>
public static partial class UnityActions
{
    /// <summary>Where a worker's Unity call runs: the repository's main checkout, its check worktree, the check editor's project inside
    /// it, the worker's worktree, and why the check worktree cannot be used, when it cannot.</summary>
    sealed record CheckSpot(string Main, string Root, string Project, string Worker, string? Problem);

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

    /// <summary>How long a ticket whose caller stopped calling keeps its place: the ticket with the turn twice a call's cap and five minutes,
    /// so a call still running keeps it, and a waiting one an hour.</summary>
    static TimeSpan StaleTurn() => TimeSpan.FromMilliseconds(2 * Settings.Positive("EngineToolTimeoutMs")) + TimeSpan.FromMinutes(5);

    static readonly TimeSpan StaleWait = TimeSpan.FromHours(1);

    /// <summary>Runs one call of a worker on the repository's check editor in its turn: queues it, and when it has the turn, checks out
    /// the worker's HEAD there, compiles first for a test, and runs it until it ends or the deadline comes, keeping the turn while it runs.</summary>
    static int Turn(TextWriter output, CheckSpot spot, string action, string[] args, Func<TextWriter, string, DateTime, int> run)
    {
        if (spot.Problem is { } problem) { output.WriteLine(problem); return 1; }
        var deadline = Deadline();
        if (HeadOf(spot.Worker) is not { } head) { output.WriteLine($"the HEAD commit of {spot.Worker} cannot be read"); return 1; }
        var dirty = Uncommitted(spot.Worker);
        if (dirty.Count > 0)
            output.WriteLine($"{spot.Worker} has uncommitted changes, which this check does not see, since it runs on the commit {head[..7]}; commit them and call again to check them: {string.Join(", ", dirty.Take(20))}{(dirty.Count > 20 ? $" and {dirty.Count - 20} more" : "")}");
        var what = $"{action} {string.Join(" ", args.Where(a => a.Length > 0))}".Trim();
        var queue = Path.Combine(StateDir(), "unity-check", Key(spot.Main));
        Directory.CreateDirectory(queue);
        var mine = Path.Combine(queue, Key(spot.Worker + "|" + action + "|" + string.Join("|", args)) + ".json");
        string phase;
        using (Hold(spot.Main))
        {
            var now = DateTimeOffset.Now;
            var tickets = new List<(string File, JsonObject Ticket)>();
            foreach (var file in Directory.GetFiles(queue, "*.json"))
            {
                JsonObject? t;
                try { t = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { t = null; }
                if (t is null) { File.Delete(file); continue; }
                tickets.Add((file, t));
            }
            tickets = tickets.OrderBy(t => Text(t.Ticket["made"]), StringComparer.Ordinal).ToList();
            for (var i = 0; i < tickets.Count; i++)
            {
                var (file, t) = tickets[i];
                if (string.Equals(file, mine, StringComparison.OrdinalIgnoreCase)) continue;
                var touched = DateTimeOffset.TryParse(Text(t["touched"]), out var at) ? at : DateTimeOffset.MinValue;
                // A ticket whose worktree is gone, as a worker's removed after its answer, has no one to call for it again.
                var gone = !Directory.Exists(Text(t["worker"]));
                if (!gone && now - touched <= (i == 0 ? StaleTurn() : StaleWait)) continue;
                output.WriteLine($"the queued {Text(t["what"])} of {Text(t["worker"])} left the check queue: {(gone ? "its worktree is gone" : $"no call came for it since {touched:HH:mm:ss}")}");
                File.Delete(file);
            }
            tickets = tickets.Where(t => File.Exists(t.File)).ToList();
            var own = tickets.FirstOrDefault(t => string.Equals(t.File, mine, StringComparison.OrdinalIgnoreCase)).Ticket;
            if (own is null)
            {
                own = new JsonObject { ["worker"] = spot.Worker, ["what"] = what, ["made"] = now.ToString("o"), ["phase"] = "waiting" };
                tickets.Add((mine, own));
            }
            if (Text(own["head"]) != head) { own["head"] = head; own["phase"] = "waiting"; }
            own["touched"] = now.ToString("o");
            File.WriteAllText(mine, own.ToJsonString());
            var place = tickets.FindIndex(t => string.Equals(t.File, mine, StringComparison.OrdinalIgnoreCase));
            if (place > 0)
            {
                var first = tickets[0].Ticket;
                output.WriteLine($"waiting in the check queue of {spot.Main}: place {place + 1} of {tickets.Count}, behind {Text(first["what"])} of {Text(first["worker"])} on the check editor {spot.Project}; go on with other work and call {what} on {spot.Worker} again to run or read it in its turn");
                if (Rouse(spot.Project) is { } said) output.WriteLine($"the check editor was not running, so it was started: {said}");
                return 1;
            }
            phase = Text(own["phase"]);
        }

        void Mark(string to, Action<JsonObject>? more = null)
        {
            using (Hold(spot.Main))
                if (File.Exists(mine) && JsonNode.Parse(File.ReadAllText(mine)) is JsonObject t) { t["phase"] = to; t["touched"] = DateTimeOffset.Now.ToString("o"); more?.Invoke(t); File.WriteAllText(mine, t.ToJsonString()); }
        }
        JsonObject? Ticket()
        {
            using (Hold(spot.Main))
                return File.Exists(mine) ? JsonNode.Parse(File.ReadAllText(mine)) as JsonObject : null;
        }
        int Done(int code)
        {
            int left;
            using (Hold(spot.Main)) { if (File.Exists(mine)) File.Delete(mine); left = Directory.GetFiles(queue, "*.json").Length; }
            output.WriteLine($"the turn on the check editor ends{(left > 0 ? $"; {left} call{(left == 1 ? "" : "s")} wait{(left == 1 ? "s" : "")} behind it" : "")}");
            return code;
        }
        int Kept()
        {
            Mark(phase);
            output.WriteLine($"this call keeps its turn on the check editor {spot.Project}; call {what} on {spot.Worker} again to read it");
            return 1;
        }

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
            using var http = new HttpClient { Timeout = RequestTimeout };
            Func<string, string?>? eval = Up(spot.Project) is not null ? code => EvalOn(http, spot.Project, code) : null;
            if (EditModeThenCheckout(output, eval, () => DateTime.UtcNow, Thread.Sleep, CheckOut) != 0) return Done(1);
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
            var packages = Packages(output, spot.Project, PackagesState(spot.Project), ask, started, deadline, ResolveOn);
            if (packages == Going) return Kept();
            phase = "checkedout";
            Mark(phase, t => { if (packages != 0) t["packagesFailed"] = true; });
        }
        // A failed resolve is told apart from the compile, which still runs once, and the call ends failed even when the compile passes.
        var resolveFailed = Ticket()?["packagesFailed"]?.GetValue<bool>() == true;
        if (action == "unity-test" && phase == "checkedout")
        {
            var compiled = RecompileOn(output, spot.Project, deadline);
            if (compiled == Going) return Kept();
            if (compiled != 0) { output.WriteLine($"the tests were not run, since the scripts of {head[..7]} did not compile{(resolveFailed ? ", after the package resolve failed as said above" : "")}"); return Done(1); }
            phase = "compiled";
            Mark(phase);
        }
        var ran = run(output, spot.Project, deadline);
        if (ran == Going) return Kept();
        if (resolveFailed) output.WriteLine($"the package resolve of {head[..7]} failed, as said above, so this call ends failed whatever its {(action == "unity-test" ? "tests" : "compile")} gave");
        return Done(resolveFailed ? 1 : ran);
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
