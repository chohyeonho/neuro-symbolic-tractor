using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The check editor's batch: the unity-recompile and unity-test calls that piled up in a repository's check queue while the
/// check editor ran another call are run together, in one turn, merged and compiled once, instead of one turn and one compile each.</summary>
/// <remarks>When a call gets the turn and at least one other call waits, every waiting one joins its batch, a unity-test whose ticket
/// keeps its arguments too. Once the one compile passes, the tests of each unity-test call run in turn on the merged commit with no
/// second compile: a call whose tests pass gets them as its share, and one whose tests fail there is told so and runs again alone, on
/// its own HEAD in its turn, which tells whether the failure is its own; when the compile fails in other calls' files a unity-test
/// call runs again alone too, its tests not run. The unity-recompile calls get their shares once the compile ends. The
/// check worktree checks out the repository's integration tip detached, the commit of each call is merged onto it in the order they came,
/// as one throwaway commit that no branch holds and nothing pushes, and the editor compiles it once. A call whose commit conflicts is told
/// so with its files and left out. Each error of the compile is told to the one call whose commit changed its file since the tip; an error
/// in a file several calls changed, or none of them, runs again alone each call it may belong to that has no error of its own, on its own
/// HEAD in its turn; a call with no error of its own passes. Each call's share is kept in its ticket, which its next call reads, and the
/// whole batch is written under the queue's batches folder. A call alone in the queue runs on its own HEAD as before.</remarks>
public static partial class UnityActions
{
    /// <summary>The file of the batch running on a check queue's editor; not a .json, so no ticket is read from it.</summary>
    static string BatchFile(string queue) => Path.Combine(queue, "running.batch");

    /// <summary>The folder each ended batch is written into, one file per batch, its calls and what each was told.</summary>
    public static string BatchRecords(string queue) => Path.Combine(queue, "batches");

    static string Short(string text) => text.Length > 8 ? text[..8] : text;

    static string Seven(string commit) => commit.Length > 7 ? commit[..7] : commit;

    /// <summary>A call of a batch: its ticket file, its worktree, the commit it asked to check and the call.</summary>
    sealed record BatchMember(string Ticket, string Worker, string Head, string What, string[] Args)
    {
        /// <summary>The action the call is, the first word of what: unity-recompile or unity-test.</summary>
        public string Action => What.Split(' ')[0];

        public bool IsTest => Action == "unity-test";
    }

    /// <summary>What a batch tells one call: its code, its text, and passed, failed, conflict or alone (run again alone).</summary>
    sealed record BatchShare(int Code, string Said, string Outcome);

    /// <summary>The repository's integration tip a batch merges onto: origin/develop, else the branch origin/HEAD names, else origin/main,
    /// else origin/master, as the repository's refs hold them now; null when it has none of them.</summary>
    public static (string Ref, string Commit)? IntegrationTip(string repo)
    {
        string? CommitOf(string name)
        {
            var (code, said, _) = Proc.Run("git", ["-C", repo, "rev-parse", "--verify", "--quiet", name + "^{commit}"], repo, 30000);
            return code == 0 && said.Trim().Length >= 7 ? said.Trim() : null;
        }
        var names = new List<string> { "origin/develop" };
        var (headCode, headSaid, _) = Proc.Run("git", ["-C", repo, "symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD"], repo, 30000);
        if (headCode == 0 && headSaid.Trim().Length > 0) names.Add(headSaid.Trim());
        names.AddRange(["origin/main", "origin/master"]);
        foreach (var name in names)
            if (CommitOf(name) is { } commit) return (name, commit);
        return null;
    }

    /// <summary>Makes the batch of every unity-recompile and unity-test call waiting in queued, when there are two or more and the
    /// repository has an integration tip: marks their tickets as its members and writes the batch file; null when no batch is made.
    /// A unity-test joins only when tests is true, this nst able to run another call's tests, and its ticket keeps its arguments,
    /// which a ticket made by an nst from before tickets kept them does not: that one runs alone in its turn, as it always did.</summary>
    static JsonObject? Gather(TextWriter output, CheckSpot spot, List<(string File, JsonObject Ticket)> queued, string batchFile, DateTimeOffset now, (int Pid, DateTimeOffset Started) runner, bool tests = false)
    {
        // A ticket's what is the call with its arguments, as unity-recompile <checkout>, so its first word names the action.
        static string ActionOf(JsonObject t) => Text(t["what"]).Split(' ')[0];
        var gathered = queued.Where(t => (ActionOf(t.Ticket) == "unity-recompile" || tests && ActionOf(t.Ticket) == "unity-test" && t.Ticket["args"] is JsonArray)
            && Text(t.Ticket["phase"]) == "waiting" && t.Ticket["alone"] is null && Text(t.Ticket["head"]).Length >= 7).ToList();
        if (gathered.Count < 2) return null;
        var testers = gathered.Count(g => ActionOf(g.Ticket) == "unity-test");
        var kinds = testers == 0 ? "unity-recompile calls" : testers == gathered.Count ? "unity-test calls" : $"calls ({gathered.Count - testers} unity-recompile, {testers} unity-test)";
        if (IntegrationTip(spot.Root) is not { } tip)
        {
            output.WriteLine($"{gathered.Count} {kinds} wait, yet {spot.Main} has none of origin/develop, origin/HEAD, origin/main and origin/master to merge them onto, so they run one at a time on their own HEAD commits");
            return null;
        }
        var id = Guid.NewGuid().ToString("N");
        var members = new JsonArray();
        foreach (var (file, t) in gathered)
        {
            t["phase"] = "batched";
            t["batch"] = id;
            File.WriteAllText(file, t.ToJsonString());
            members.Add(new JsonObject { ["ticket"] = file, ["worker"] = Text(t["worker"]), ["head"] = Text(t["head"]), ["what"] = Text(t["what"]), ["args"] = t["args"]?.DeepClone() ?? new JsonArray() });
        }
        var batch = new JsonObject
        {
            ["id"] = id, ["made"] = now.ToString("o"), ["touched"] = now.ToString("o"), ["tipRef"] = tip.Ref, ["tip"] = tip.Commit,
            ["phase"] = "merge", ["members"] = members,
            // The call that makes the batch runs it first, so no other call takes it for one its callers left.
            ["runner"] = runner.Pid, ["runnerStarted"] = runner.Started.ToString("o"),
        };
        File.WriteAllText(batchFile, batch.ToJsonString());
        output.WriteLine($"{gathered.Count} {kinds} waited for the check editor, so they run as one batch {Short(id)}: each commit merged onto {tip.Ref} {Seven(tip.Commit)} in one throwaway commit, detached in the check worktree and pushed nowhere, compiled once{(testers > 0 ? ", the tests of each unity-test call then run in turn on that commit with no second compile" : "")}, and each call told its own share: {string.Join(", ", gathered.Select(g => $"{Path.GetFileName(Text(g.Ticket["worker"]))} {Seven(Text(g.Ticket["head"]))}"))}");
        return batch;
    }

    /// <summary>Makes the batch of every unity-recompile and unity-test call waiting on head, the commit the call with the turn runs on
    /// its own, when there are two or more: a ticket sent to run alone joins it too, since each of them runs on that same commit, so
    /// several calls of one worker on one commit share one checkout and one compile instead of one turn each. The batch's tip is head
    /// itself, nothing is merged onto it, and what its compile and tests give is each call's own, never a reason to run alone again.
    /// A unity-test joins only when tests is true and its ticket keeps its arguments; null when no batch is made.</summary>
    static JsonObject? GatherOwn(TextWriter output, List<(string File, JsonObject Ticket)> queued, string head, string batchFile, DateTimeOffset now, (int Pid, DateTimeOffset Started) runner, bool tests = false)
    {
        static string ActionOf(JsonObject t) => Text(t["what"]).Split(' ')[0];
        var gathered = queued.Where(t => (ActionOf(t.Ticket) == "unity-recompile" || tests && ActionOf(t.Ticket) == "unity-test" && t.Ticket["args"] is JsonArray)
            && Text(t.Ticket["phase"]) == "waiting" && string.Equals(Text(t.Ticket["head"]), head, StringComparison.OrdinalIgnoreCase)).ToList();
        if (gathered.Count < 2) return null;
        var id = Guid.NewGuid().ToString("N");
        var members = new JsonArray();
        foreach (var (file, t) in gathered)
        {
            t["phase"] = "batched";
            t["batch"] = id;
            File.WriteAllText(file, t.ToJsonString());
            members.Add(new JsonObject { ["ticket"] = file, ["worker"] = Text(t["worker"]), ["head"] = Text(t["head"]), ["what"] = Text(t["what"]), ["args"] = t["args"]?.DeepClone() ?? new JsonArray() });
        }
        var batch = new JsonObject
        {
            ["id"] = id, ["made"] = now.ToString("o"), ["touched"] = now.ToString("o"), ["tipRef"] = "its own HEAD", ["tip"] = head, ["own"] = true,
            ["phase"] = "merge", ["members"] = members,
            ["runner"] = runner.Pid, ["runnerStarted"] = runner.Started.ToString("o"),
        };
        File.WriteAllText(batchFile, batch.ToJsonString());
        output.WriteLine($"{gathered.Count} calls wait on the commit {Seven(head)}, so they run as one batch {Short(id)} on that commit itself, checked out once, detached in the check worktree, and compiled once, the tests of each unity-test call then run in turn with no second compile: {string.Join(", ", gathered.Select(g => Text(g.Ticket["what"])))}");
        return batch;
    }

    /// <summary>A batch's calls as its file keeps them; a member with no args, as of a batch an nst from before batches held unity-test
    /// calls made, is a unity-recompile, which has none.</summary>
    static List<BatchMember> Members(JsonObject batch) =>
        (batch["members"] as JsonArray ?? []).OfType<JsonObject>().Select(m => new BatchMember(Text(m["ticket"]), Text(m["worker"]), Text(m["head"]), Text(m["what"]),
            (m["args"] as JsonArray ?? []).Select(a => Text(a)).ToArray())).ToList();

    /// <summary>The shares a batch's file keeps from its compile on, while the tests of its unity-test calls still run.</summary>
    static Dictionary<string, BatchShare> KeptShares(JsonObject batch)
    {
        var shares = new Dictionary<string, BatchShare>(StringComparer.OrdinalIgnoreCase);
        foreach (var (ticket, node) in batch["shares"] as JsonObject ?? new JsonObject())
            if (node is JsonObject s) shares[ticket] = new(Int(s["code"]), Text(s["said"]), Text(s["outcome"]));
        return shares;
    }

    /// <summary>The calls a batch's file keeps as sent to run again alone, each with why.</summary>
    static Dictionary<string, string> KeptAlone(JsonObject batch)
    {
        var alone = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (ticket, node) in batch["alone"] as JsonObject ?? new JsonObject()) alone[ticket] = Text(node);
        return alone;
    }

    /// <summary>The calls a batch's file keeps as sent to wait again for the next batch, each with why: calls whose compile failed only
    /// through the errors of other calls, which the next batch leaves out.</summary>
    static Dictionary<string, string> KeptAgain(JsonObject batch)
    {
        var again = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (ticket, node) in batch["again"] as JsonObject ?? new JsonObject()) again[ticket] = Text(node);
        return again;
    }

    /// <summary>Keeps a batch's shares and the calls sent to run alone in its file, and, when again is given, the calls sent to wait
    /// again for the next batch; when it is not, what the file keeps of those stays as it is.</summary>
    static void KeepShares(JsonObject batch, Dictionary<string, BatchShare> shares, Dictionary<string, string> alone, Dictionary<string, string>? again = null)
    {
        var s = new JsonObject();
        foreach (var (ticket, share) in shares) s[ticket] = new JsonObject { ["code"] = share.Code, ["said"] = share.Said, ["outcome"] = share.Outcome };
        var a = new JsonObject();
        foreach (var (ticket, why) in alone) a[ticket] = why;
        batch["shares"] = s;
        batch["alone"] = a;
        if (again is null) return;
        var w = new JsonObject();
        foreach (var (ticket, why) in again) w[ticket] = why;
        batch["again"] = w;
    }

    /// <summary>Checks out the integration tip, detached and forced, in the check worktree root, and merges each member's commit onto it
    /// in turn, each as a merge commit of nst's own that no branch holds; a member whose merge fails is aborted and named with the files
    /// it conflicts in. Returns 1 when the tip cannot be checked out.</summary>
    static int MergeBatch(TextWriter output, string root, string tipRef, string tip, IReadOnlyList<BatchMember> members,
        out string commit, out List<string> merged, out Dictionary<string, string> conflicts)
    {
        merged = [];
        conflicts = new(StringComparer.OrdinalIgnoreCase);
        commit = "";
        var (code, said, err) = Proc.Run("git", ["-C", root, "checkout", "--detach", "--force", tip], root, 600000);
        if (code != 0) { output.WriteLine($"git checkout of {tipRef} {Seven(tip)} in the check worktree {root} failed: {(err + " " + said).Trim()}"); return 1; }
        foreach (var m in members)
        {
            var (mc, ms, me) = Proc.Run("git", ["-C", root, "-c", "user.name=nst", "-c", "user.email=nst@localhost", "-c", "commit.gpgsign=false",
                "merge", "--no-ff", "--no-edit", "-m", $"nst check batch: {Path.GetFileName(m.Worker)} {Seven(m.Head)} (throwaway, never pushed)", m.Head], root, 600000);
            if (mc == 0) { merged.Add(m.Ticket); continue; }
            var (_, unmerged, _) = Proc.Run("git", ["-C", root, "-c", "core.quotePath=false", "diff", "--name-only", "--diff-filter=U"], root, 60000);
            var files = unmerged.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            conflicts[m.Ticket] = files.Count > 0 ? $"it conflicts in {string.Join(", ", files)}" : $"git merge failed: {(me + " " + ms).Trim()}";
            Proc.Run("git", ["-C", root, "merge", "--abort"], root, 60000);
            Proc.Run("git", ["-C", root, "reset", "--hard", "--quiet"], root, 60000);
            output.WriteLine($"{Seven(m.Head)} of {m.Worker} was left out of the batch: {conflicts[m.Ticket]}");
        }
        commit = HeadOf(root) ?? "";
        output.WriteLine($"merged {merged.Count} of {members.Count} commits onto {tipRef} {Seven(tip)} as the throwaway commit {Seven(commit)}, detached in the check worktree {root}");
        return 0;
    }

    /// <summary>The files, relative to the repository with forward slashes, that head changed since it left tip: git diff tip...head.</summary>
    static HashSet<string> ChangedFiles(string root, string tip, string head)
    {
        var (code, said, _) = Proc.Run("git", ["-C", root, "-c", "core.quotePath=false", "diff", "--name-only", $"{tip}...{head}"], root, 120000);
        return code != 0 ? new(StringComparer.OrdinalIgnoreCase)
            : said.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A shown error line's file, relative to the project, as CommitErrors writes it: file:line:column code message.</summary>
    static readonly Regex ErrorPlace = new(@"^(?<file>[^:]+?):(?<line>\d+):(?<col>\d+) ", RegexOptions.Compiled);

    /// <summary>How a batch's errors fall to its calls: the errors of each call alone, the calls that run again alone, and the errors no
    /// one call could be told by, with the count and files of lines left out as CommitErrors leaves them; Named holds every call an
    /// error points at by a file its commit changed, alone or with others.</summary>
    public sealed record BatchJudgement(Dictionary<string, List<string>> Failed, HashSet<string> Alone, List<string> Unowned, int Left, List<string> LeftFiles, int Shown, HashSet<string> Named);

    /// <summary>Tells each error of a batch's compile to the call whose commit changed its file: changed gives each call's changed files,
    /// relative to the repository, and prefix is the project's folder in it, empty or ending in a slash. An error in a file of one call is
    /// that call's; one in a file of several calls, or of none, as outside every changed file or with no file, cannot be told, so each call
    /// it may be, those several or else every call, runs again alone unless it has an error of its own already.</summary>
    public static BatchJudgement JudgeBatch(IEnumerable<string> errors, string project, ICollection<string>? tracked, string prefix, IReadOnlyDictionary<string, HashSet<string>> changed)
    {
        var (shown, left, leftFiles) = CommitErrors(errors, project, tracked);
        var failed = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var unowned = new List<(string Line, List<string> Suspects)>();
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in shown)
        {
            var place = ErrorPlace.Match(line);
            var owners = place.Success ? changed.Where(c => c.Value.Contains(prefix + place.Groups["file"].Value)).Select(c => c.Key).ToList() : [];
            named.UnionWith(owners);
            if (owners.Count == 1)
            {
                if (!failed.TryGetValue(owners[0], out var list)) failed[owners[0]] = list = [];
                list.Add(line);
            }
            else unowned.Add((line, owners.Count > 1 ? owners : changed.Keys.ToList()));
        }
        var alone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, suspects) in unowned)
            foreach (var suspect in suspects)
                if (!failed.ContainsKey(suspect)) alone.Add(suspect);
        return new(failed, alone, unowned.Select(u => u.Line).ToList(), left, leftFiles, shown.Count, named);
    }

    /// <summary>Runs the batch this call is in, step by step as Turn runs one call: the merge, the package step and the compile, each kept
    /// in the batch file so the next call of any of its members goes on where it stopped, then tells each member its share and reads this
    /// call's own.</summary>
    static int DriveBatch(TextWriter output, CheckSpot spot, string action, string[] args, CheckHooks hooks, Func<TextWriter, string, DateTime, int> run, string what, JsonObject batch)
    {
        var id = Text(batch["id"]);
        var batchFile = BatchFile(hooks.Queue);
        using (var drive = DriveLease.Take(spot.Main))
        {
            if (drive is null)
            {
                output.WriteLine($"this call is in the batch {Short(id)} of {Members(batch).Count} calls on the check editor {spot.Project}, which another of its calls runs now; call {what} on {spot.Worker} again to read its share");
                return 1;
            }
            // Another member may have ended the batch while this call waited for it.
            if (ReadObject(batchFile) is { } now && Text(now["id"]) == id)
            {
                Retake(output, spot, hooks, now);
                if (RunBatch(output, spot, hooks, now, what) is { } code) return code;
            }
        }
        return TurnOn(output, spot, action, args, hooks, run, again: true);
    }

    /// <summary>Takes over a batch a call was cut in, for the member's call that holds its lease now: one no live process runs, its
    /// runner ended or none kept, that no call left to wait for its members (no idle mark) and that was last written longer ago than
    /// Unread is run again from the start, the merge, with the members still in the queue, those that left dropped from it, since the
    /// throwaway commit a cut call left may hold their commits and the editor's compile of it has no one to read it. A batch a call
    /// left in order, or one written a moment ago, goes on where it stopped.</summary>
    static void Retake(TextWriter output, CheckSpot spot, CheckHooks hooks, JsonObject batch)
    {
        var id = Text(batch["id"]);
        var at = (hooks.Now ?? (() => DateTimeOffset.Now))();
        var runs = hooks.Runs ?? ((_, _) => true);
        var driven = Int(batch["runner"]) is > 0 and var pid && DateTimeOffset.TryParse(Text(batch["runnerStarted"]), out var born) && runs(pid, born);
        var fresh = DateTimeOffset.TryParse(Text(batch["touched"]), out var ran) && at - ran <= (hooks.Unread ?? Unread());
        if (driven || batch["idle"] is not null || fresh) return;
        using (Hold(spot.Main))
        {
            var all = (batch["members"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var here = all.Where(m => ReadObject(Text(m["ticket"])) is { } t && Text(t["phase"]) == "batched" && Text(t["batch"]) == id).ToList();
            var was = Text(batch["phase"]);
            batch["members"] = new JsonArray(here.Select(m => m.DeepClone()).ToArray());
            batch["phase"] = "merge";
            foreach (var key in new[] { "commit", "merged", "conflicts", "packagesStarted", "packagesFailed", "runner", "runnerStarted", "shares", "alone", "again", "tests" }) batch.Remove(key);
            batch["touched"] = at.ToString("o");
            File.WriteAllText(BatchFile(hooks.Queue), batch.ToJsonString());
            var line = $"the batch {Short(id)} on the check editor was cut in phase {was}: no process runs it and it was last written {(ran == default ? "at a time not kept" : $"at {ran:HH:mm:ss}")}, so the call of {spot.Worker} takes it over and runs it again from the merge with the {here.Count} of its {all.Count} calls still in the queue";
            output.WriteLine(line);
            Logged(hooks.Queue, at, line);
        }
    }

    /// <summary>One go at the batch: returns the code to end the call with while the batch keeps its turn, or null once it ended, when the
    /// call reads its own share.</summary>
    static int? RunBatch(TextWriter output, CheckSpot spot, CheckHooks hooks, JsonObject batch, string what = "unity-recompile")
    {
        var id = Text(batch["id"]);
        var batchFile = BatchFile(hooks.Queue);
        var members = Members(batch);
        var (tipRef, tip) = (Text(batch["tipRef"]), Text(batch["tip"]));
        var clock = hooks.Now ?? (() => DateTimeOffset.Now);
        void Save(Action<JsonObject>? more = null)
        {
            // A batch released meanwhile, its file gone or another batch's, as unity-close releases it, is never written back.
            using (Hold(spot.Main)) { more?.Invoke(batch); batch["touched"] = clock().ToString("o"); if (!Released()) File.WriteAllText(batchFile, batch.ToJsonString()); }
        }
        bool Released() => !File.Exists(batchFile) || ReadObject(batchFile) is { } kept && Text(kept["id"]) != id;
        int? Let()
        {
            output.WriteLine($"the batch {Short(id)} was released while this call ran it, as unity-close releases it when it ends the check editor, so its calls wait again");
            return null;
        }
        // The process that runs the batch now, kept in its file, so it holds the turn however long this go takes, and no longer once
        // this process is gone.
        var me = (hooks.Self ?? ThisProcess)();
        Save(b => { b["runner"] = me.Pid; b["runnerStarted"] = me.Started.ToString("o"); b.Remove("idle"); });
        int Kept()
        {
            // No call runs the batch from now, so it waits for its members' next call as a ticket whose turn came does.
            Save(b => { b.Remove("runner"); b.Remove("runnerStarted"); b["idle"] = true; });
            output.WriteLine($"the batch {Short(id)} keeps its turn on the check editor {spot.Project}; call {what} on {spot.Worker} again to go on with it or read this call's share");
            return 1;
        }
        output.WriteLine($"the turn on the check editor {spot.Project} is the batch {Short(id)}'s: {members.Count} calls{(members.Any(m => m.IsTest) ? $", {members.Count(m => m.IsTest)} of them unity-test" : "")} on {tipRef} {Seven(tip)}, run now by the call of {spot.Worker}");
        var shares = new Dictionary<string, BatchShare>(StringComparer.OrdinalIgnoreCase);
        var alone = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // The calls whose compile failed only through the errors of calls the errors named, sent to wait again for the next batch,
        // which leaves those calls out, instead of each running alone in a turn of its own.
        var again = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // A batch of calls on one commit, the one the call with the turn runs on its own: nothing is merged onto it, so what its
        // compile and tests give is each call's own.
        var ownHead = batch["own"]?.GetValue<bool>() == true;
        var phase = Text(batch["phase"]);
        if (phase == "merge" || !string.Equals(HeadOf(spot.Root), Text(batch["commit"]), StringComparison.OrdinalIgnoreCase))
        {
            var step = new StringWriter();
            var (commit, merged, conflicts) = ("", new List<string>(), new Dictionary<string, string>());
            var code = EditModeThenCheckout(step, hooks.Eval(), hooks.PlayClock, hooks.PlaySleep, () =>
            {
                var made = MergeBatch(step, spot.Root, tipRef, tip, members, out var c, out var m, out var f);
                (commit, merged, conflicts) = (c, m, f);
                return made;
            }, hooks.Restart);
            output.Write(step.ToString());
            if (code != 0)
            {
                foreach (var m in members) shares[m.Ticket] = new(1, $"the batch {Short(id)} on the check editor did not run: {step.ToString().Trim()}", "failed");
                return Finish(output, spot, hooks, batch, shares, alone);
            }
            Save(b =>
            {
                b["phase"] = "packages";
                b["commit"] = commit;
                b["merged"] = new JsonArray(merged.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
                var c = new JsonObject();
                foreach (var (ticket, why) in conflicts) c[ticket] = why;
                b["conflicts"] = c;
                b.Remove("packagesStarted");
                b.Remove("packagesFailed");
                // A merge made again drops what an earlier go kept of its compile and tests.
                foreach (var key in new[] { "shares", "alone", "again", "tests" }) b.Remove(key);
            });
            phase = "packages";
        }
        var mergedTickets = (batch["merged"] as JsonArray ?? []).Select(n => Text(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var throwaway = Text(batch["commit"]);
        var said = ownHead
            ? $"the batch {Short(id)} of {members.Count} calls on the commit {Seven(tip)} checked it out once, detached in the check worktree, and compiled it once"
            : $"the batch {Short(id)} merged {mergedTickets.Count} of {members.Count} commits onto {tipRef} {Seven(tip)} as the throwaway commit {Seven(throwaway)}, detached in the check worktree and pushed nowhere, and compiled it once";
        foreach (var m in members.Where(m => !mergedTickets.Contains(m.Ticket)))
        {
            var why = (batch["conflicts"] as JsonObject)?[m.Ticket] is { } w ? Text(w) : "its merge failed";
            shares[m.Ticket] = new(1, $"the batch {Short(id)} could not merge {Seven(m.Head)} of {m.Worker} onto {tipRef} {Seven(tip)} with the commits merged before it: {why}; so it was not compiled{(m.IsTest ? " and its tests were not run" : "")}. Merge {tipRef} into its branch, settle those files, commit and call {m.Action} again", "conflict");
        }
        var inBatch = members.Where(m => mergedTickets.Contains(m.Ticket)).ToList();
        if (inBatch.Count == 0) return Finish(output, spot, hooks, batch, shares, alone);
        if (phase == "packages")
        {
            var ask = !DateTimeOffset.TryParse(Text(batch["packagesStarted"]), out var since);
            var started = ask ? DateTime.UtcNow : since.UtcDateTime;
            if (ask) Save(b => b["packagesStarted"] = DateTimeOffset.Now.ToString("o"));
            var packages = hooks.Packages(output, spot.Project, ask, started, hooks.Deadline);
            if (Released()) return Let();
            if (packages == Going) return Kept();
            Save(b => { b["phase"] = "compile"; if (packages != 0) b["packagesFailed"] = true; });
        }
        var resolveFailed = batch["packagesFailed"]?.GetValue<bool>() == true;
        const string resolveLine = "\nthe package resolve of the batch's commit failed, so this call ends failed whatever its compile gave";
        // The unity-test calls whose tests are still to run on the merged commit, in the order they came.
        var pending = new List<BatchMember>();
        if (phase == "tests")
        {
            // The compile ended in an earlier go, which kept what it gave each call; the tests go on with no second compile.
            foreach (var (ticket, share) in KeptShares(batch)) shares[ticket] = share;
            foreach (var (ticket, why) in KeptAlone(batch)) alone[ticket] = why;
            foreach (var (ticket, why) in KeptAgain(batch)) again[ticket] = why;
            pending = inBatch.Where(m => m.IsTest && !shares.ContainsKey(m.Ticket) && !alone.ContainsKey(m.Ticket) && !again.ContainsKey(m.Ticket)).ToList();
        }
        else
        {
        var compileSaid = new StringWriter();
        var compiled = hooks.Compile(compileSaid, spot.Project, hooks.Deadline);
        output.Write(compileSaid.ToString());
        if (Released()) return Let();
        if (compiled.Code == Going) return Kept();
        if (compiled.Errors is not { } errors)
            foreach (var m in inBatch) shares[m.Ticket] = new(1, $"{said}, yet the check editor did not take the compile: {compileSaid.ToString().Trim()}", "failed");
        else if (ownHead)
        {
            // Every call of the batch is on this one commit, so each error of its compile is each call's own, as a turn alone gives it.
            var (shown, leftCount, leftFiles) = CommitErrors(errors, spot.Project, TrackedFiles(spot.Project));
            var leftLine = leftCount > 0 ? $"left out {leftCount} error line{(leftCount == 1 ? "" : "s")} of files under Assets/ that the commit does not hold: {string.Join(", ", leftFiles.Take(10))}{(leftFiles.Count > 10 ? $" and {leftFiles.Count - 10} more" : "")}" : "";
            var lines = string.Concat(shown.Take(ErrorLines).Select(l => $"\n  {l}"));
            foreach (var m in inBatch)
                if (shown.Count > 0)
                    shares[m.Ticket] = new(1, $"{said}: it failed, {shown.Count} error{(shown.Count == 1 ? "" : "s")}{(shown.Count > ErrorLines ? $", the first {ErrorLines} shown" : "")}:{lines}{(leftLine.Length > 0 ? "\n" + leftLine : "")}", "failed");
                else if (leftCount > 0)
                    shares[m.Ticket] = new(1, $"{said}: it failed, yet only in files the commit does not hold, left on disk in the check worktree\n{leftLine}", "failed");
                else if (m.IsTest) pending.Add(m);
                else shares[m.Ticket] = new(0, $"{said}: the scripts of {Seven(m.Head)} of {m.Worker} compiled (completed)", "passed");
        }
        else
        {
            var relative = Path.GetRelativePath(spot.Root, spot.Project).Replace('\\', '/');
            var prefix = relative is "." or "" ? "" : relative.TrimEnd('/') + "/";
            var changed = inBatch.ToDictionary(m => m.Ticket, m => ChangedFiles(spot.Root, tip, m.Head), StringComparer.OrdinalIgnoreCase);
            var judged = JudgeBatch(errors, spot.Project, TrackedFiles(spot.Project), prefix, changed);
            var leftLine = judged.Left > 0 ? $"left out {judged.Left} error line{(judged.Left == 1 ? "" : "s")} of files under Assets/ that the batch's commit does not hold: {string.Join(", ", judged.LeftFiles.Take(10))}{(judged.LeftFiles.Count > 10 ? $" and {judged.LeftFiles.Count - 10} more" : "")}" : "";
            string Lines(IEnumerable<string> lines) => string.Concat(lines.Take(ErrorLines).Select(l => $"\n  {l}"));
            var unowned = judged.Unowned.Count > 0 ? $"\nerrors the batch could not tell to one call, in a file several calls changed or in none of their files:{Lines(judged.Unowned)}" : "";
            // The calls the errors point at by a file their commit changed; the next batch leaves them out, each told its own errors or
            // sent to run alone, so a call no error points at waits again for that batch, once, instead of a turn alone of its own. One
            // spared once already, whose next batch failed too, runs alone, as does every call when no error points at any call.
            var named = string.Join(", ", inBatch.Where(n => judged.Named.Contains(n.Ticket)).Select(n => $"{Seven(n.Head)} of {Path.GetFileName(n.Worker)}"));
            bool Spare(BatchMember m) => judged.Named.Count > 0 && !judged.Named.Contains(m.Ticket) && ReadObject(m.Ticket)?["spared"] is null;
            string Again(BatchMember m) => $"{said}: it failed with errors that point at the commits {named}, none at {Seven(m.Head)} of {m.Worker}, so {m.What} was not {(m.IsTest ? "tested" : "told a compile")} on the merged commit and waits again for the next batch, which leaves those calls out; it runs alone only when that batch fails too";
            foreach (var m in inBatch)
            {
                if (judged.Failed.TryGetValue(m.Ticket, out var own))
                    shares[m.Ticket] = new(1, $"{said}: it failed in files {Seven(m.Head)} of {m.Worker} changed from {tipRef}, {own.Count} error{(own.Count == 1 ? "" : "s")}{(own.Count > ErrorLines ? $", the first {ErrorLines} shown" : "")}:{Lines(own)}{unowned}{(leftLine.Length > 0 ? "\n" + leftLine : "")}", "failed");
                else if (judged.Alone.Contains(m.Ticket) && Spare(m)) again[m.Ticket] = Again(m);
                else if (judged.Alone.Contains(m.Ticket))
                    alone[m.Ticket] = $"{said}: it failed with errors it could not tell to one call:{Lines(judged.Unowned)}\nso {Seven(m.Head)} of {m.Worker} runs again alone, on its own HEAD, in its turn";
                else if (judged.Shown == 0 && judged.Left > 0)
                    shares[m.Ticket] = new(1, $"{said}: it failed, yet only in files the batch's commit does not hold, left on disk in the check worktree; no error lies in its own files\n{leftLine}", "failed");
                else if (m.IsTest && judged.Shown > 0 && Spare(m)) again[m.Ticket] = Again(m);
                else if (m.IsTest && judged.Shown > 0)
                    // The merged commit did not compile, though not in this call's files, so no test can run on it: its own HEAD tells.
                    alone[m.Ticket] = $"{said}: it failed with errors in files other calls changed, none in its own, so the tests of {m.What} could not run on the batch's merged commit, and {Seven(m.Head)} of {m.Worker} runs again alone, on its own HEAD, in its turn";
                else if (m.IsTest) pending.Add(m);
                else
                    shares[m.Ticket] = new(0, $"{said}: the scripts of {Seven(m.Head)} of {m.Worker} compiled with the batch (completed){(judged.Shown > 0 ? ", the batch's errors lying in files other calls changed" : "")}", "passed");
            }
        }
        if (resolveFailed)
            foreach (var (ticket, share) in shares.Where(s => s.Value.Outcome is "passed" or "failed").ToList())
                shares[ticket] = share with { Code = 1, Said = share.Said + resolveLine };
        foreach (var m in inBatch.Where(m => m.IsTest && shares.TryGetValue(m.Ticket, out var s) && s.Outcome == "failed"))
            shares[m.Ticket] = shares[m.Ticket] with { Said = shares[m.Ticket].Said + $"\nthe tests of {m.What} were not run, since the batch's {(ownHead ? "" : "merged ")}commit did not compile" };
        if (pending.Count == 0) return Finish(output, spot, hooks, batch, shares, alone, again);
        // The compile passed and tests are still to run: what it gave is kept, so a later go compiles nothing again, and each call
        // that has its share already, a unity-recompile or one left out, reads it now instead of waiting for the tests.
        Save(b => { b["phase"] = "tests"; KeepShares(b, shares, alone, again); });
        using (Hold(spot.Main))
            foreach (var m in members)
                if (shares.TryGetValue(m.Ticket, out var s) && ReadObject(m.Ticket) is { } t && Text(t["batch"]) == id && Text(t["head"]) == m.Head && Text(t["phase"]) == "batched")
                {
                    t["phase"] = "done"; t["code"] = s.Code; t["said"] = s.Said; t["touched"] = clock().ToString("o");
                    File.WriteAllText(m.Ticket, t.ToJsonString());
                }
        }
        foreach (var m in pending)
        {
            // A call that left the queue meanwhile has no one to read its tests, so they are not run.
            if (!(ReadObject(m.Ticket) is { } t && Text(t["phase"]) == "batched" && Text(t["batch"]) == id))
            {
                shares[m.Ticket] = new(1, $"{said}, yet {m.What} of {m.Worker} left the check queue before its tests ran", "left");
                Save(b => KeepShares(b, shares, alone));
                continue;
            }
            output.WriteLine($"the batch {Short(id)} runs the tests of {m.What} of {m.Worker} on its merged commit {Seven(throwaway)}, with no second compile");
            var testSaid = new StringWriter();
            var code = hooks.Tests is { } tests ? tests(testSaid, spot.Project, m.Args, hooks.Deadline) : 1;
            if (hooks.Tests is null) testSaid.WriteLine("this nst runs no other call's tests in a batch");
            output.Write(testSaid.ToString());
            if (Released()) return Let();
            if (code == Going) return Kept();
            var ran = $"{said}, then ran the tests of {m.What} on that merged commit with no second compile";
            if (code == 0)
                shares[m.Ticket] = new(resolveFailed ? 1 : 0, $"{ran}: they passed on the batch's {(ownHead ? "" : "merged ")}commit {Seven(throwaway)}\n{testSaid.ToString().Trim()}{(resolveFailed ? resolveLine : "")}", "passed");
            else if (ownHead)
                // The commit is the call's own, so the failure is its own: nothing runs it again.
                shares[m.Ticket] = new(1, $"{ran}: they failed on {Seven(m.Head)}, its own HEAD\n{testSaid.ToString().Trim()}{(resolveFailed ? resolveLine : "")}", "failed");
            else
                alone[m.Ticket] = $"{ran}: it failed on the batch's merged commit {Seven(throwaway)}, which holds the other calls' commits too, so {Seven(m.Head)} of {m.Worker} runs again alone, on its own HEAD, in its turn, to tell whether the failure is its own\n{testSaid.ToString().Trim()}";
            Save(b =>
            {
                KeepShares(b, shares, alone);
                var kept = b["tests"] as JsonObject ?? new JsonObject();
                kept[m.Ticket] = code == 0 ? $"passed on the {(ownHead ? "" : "merged ")}commit" : ownHead ? "failed on its own HEAD" : "failed on the merged commit, runs again alone";
                if (kept.Parent is null) b["tests"] = kept;
            });
        }
        return Finish(output, spot, hooks, batch, shares, alone, again);
    }

    /// <summary>Ends a batch: each member's ticket gets its share, or waits again to run alone with why, or, in again, waits again for
    /// the next batch with why, marked as spared once so a second such failure runs it alone; the batch is written under the queue's
    /// batches folder, and the batch file goes, so the queue's next turn comes; returns null, as the call then reads its share.</summary>
    static int? Finish(TextWriter output, CheckSpot spot, CheckHooks hooks, JsonObject batch, Dictionary<string, BatchShare> shares, Dictionary<string, string> alone, Dictionary<string, string>? again = null)
    {
        var id = Text(batch["id"]);
        var now = DateTimeOffset.Now;
        var record = new JsonArray();
        int left;
        using (Hold(spot.Main))
        {
            foreach (var m in Members(batch))
            {
                var share = alone.TryGetValue(m.Ticket, out var why) ? new BatchShare(1, why, "alone")
                    : again?.TryGetValue(m.Ticket, out why) == true ? new BatchShare(1, why!, "again")
                    : shares.TryGetValue(m.Ticket, out var s) ? s : new BatchShare(1, $"the batch {Short(id)} gave no share to {Seven(m.Head)} of {m.Worker}; call {m.Action} again", "failed");
                if (ReadObject(m.Ticket) is { } t && Text(t["batch"]) == id && Text(t["head"]) == m.Head && Text(t["phase"]) == "batched")
                {
                    if (share.Outcome == "alone") { Reset(t); t["alone"] = true; t["note"] = why; }
                    else if (share.Outcome == "again") { Reset(t); t["spared"] = true; t["note"] = why; }
                    else { t["phase"] = "done"; t["code"] = share.Code; t["said"] = share.Said; }
                    t["touched"] = now.ToString("o");
                    File.WriteAllText(m.Ticket, t.ToJsonString());
                }
                var call = new JsonObject { ["worker"] = m.Worker, ["head"] = m.Head, ["what"] = m.What, ["action"] = m.Action, ["outcome"] = share.Outcome, ["code"] = share.Code, ["said"] = share.Said };
                // A unity-test call's tests: how they ended on the merged commit, or that they were not run there.
                if (m.IsTest) call["tests"] = (batch["tests"] as JsonObject)?[m.Ticket] is { } ended ? Text(ended) : "not run on the merged commit";
                record.Add(call);
            }
            var folder = BatchRecords(hooks.Queue);
            Directory.CreateDirectory(folder);
            var made = DateTimeOffset.TryParse(Text(batch["made"]), out var at) ? at : now;
            File.WriteAllText(Path.Combine(folder, $"{made:yyyyMMdd-HHmmss}_{Short(id)}.json"), new JsonObject
            {
                ["id"] = id, ["made"] = Text(batch["made"]), ["ended"] = now.ToString("o"), ["checkWorktree"] = spot.Root,
                ["tipRef"] = Text(batch["tipRef"]), ["tip"] = Text(batch["tip"]), ["commit"] = Text(batch["commit"]), ["calls"] = record,
            }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            // The file of another batch, made after this one was released, stays.
            if (!(ReadObject(BatchFile(hooks.Queue)) is { } kept && Text(kept["id"]) != id)) File.Delete(BatchFile(hooks.Queue));
            left = Waiting(hooks.Queue);
        }
        var counts = record.OfType<JsonObject>().GroupBy(r => Text(r["outcome"])).Select(g => $"{g.Count()} {g.Key}");
        output.WriteLine($"the batch {Short(id)} ends: {string.Join(", ", counts)}; written in {BatchRecords(hooks.Queue)}{(left > 0 ? $"; {left} call{(left == 1 ? "" : "s")} wait{(left == 1 ? "s" : "")} in the queue" : "")}");
        return null;
    }

    /// <summary>The lease of the one call that runs a queue's batch now, taken without waiting, so two members never run it at once.</summary>
    sealed class DriveLease : IDisposable
    {
        readonly Mutex mutex;

        DriveLease(Mutex mutex) => this.mutex = mutex;

        public static DriveLease? Take(string main)
        {
            var mutex = new Mutex(false, @"Local\nst-unity-check-batch-" + Key(main));
            bool owned;
            try { owned = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { owned = true; }
            if (owned) return new(mutex);
            mutex.Dispose();
            return null;
        }

        /// <summary>Whether a process holds the lease of main's batch now, so runs it: the lease is tried and let go at once.</summary>
        public static bool Held(string main)
        {
            using var lease = Take(main);
            return lease is null;
        }

        public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
    }
}
