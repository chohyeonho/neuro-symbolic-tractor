namespace Nst;

/// <summary>Deploys a skim fix pushed on a branch, so it reaches the owner without a shell session doing the last steps by hand:
/// skim deploys when the HEAD of its main checkout moves, so this tests the branch apart from that checkout, and only when its tests
/// pass merges it there and pushes, then deploys that HEAD through skim's own deploy and reads skim's stamp to say it landed.</summary>
/// <remarks>The skim folder, the test project and the stamp are settings, and the branch is the one input, read by git only as a
/// name, so no input becomes a flag or a command.</remarks>
public static class SkimDeploy
{
    [NstAction("skim-deploy", "deploy the skim fix pushed on origin's branch: in the ~/.claude main checkout fetch origin, refused when a file with an uncommitted change there changes on the branch too or a change is staged, leaving any other uncommitted file as it is; run the skim tests (tools/skim/tests/Skim.Tests) on origin/<branch> in a worktree of their own, skim built into its bin/out first, and only when they all pass, or every test failing there fails on the checkout's HEAD too or passes when run again, merge origin/<branch> into the main checkout's branch and push it; then, unless skim's stamp already holds that HEAD, build HEAD and install it with the deployed skim's own deploy, the swap skim's watch makes when HEAD moves; prints the test counts, the merge, the push and the deploy's outcome read from skim's stamp; a merge that conflicts is undone and its files named; a run that outlasts one call keeps going in the background, and the same call again reads it, its output so far or its end, until a new commit on origin/<branch> starts a new run; every test folder an earlier run left in the temp folder that no run holds now, as one cut off before its own removal, is cleared before the next one is made, each named, or named with why it cannot be", 3)]
    public static int Deploy(TextWriter output, string branch)
    {
        if (RepoActions.Refused(output, ("branch", branch))) return 1;
        var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(Settings.Positive("EngineToolTimeoutMs")) - Margin;
        var repo = ClaudeFolder();
        if (!Directory.Exists(Path.Combine(repo, ".git"))) return Refuse(output, $"{repo} is not skim's main checkout: it has no .git folder");
        (int Code, string Text) Git(params string[] args) => RepoActions.Run("git", args, repo);
        var (fetched, fetchText) = Git("fetch", "origin");
        if (fetched != 0) { Refuse(output, "git fetch origin failed, so nothing was merged:"); RepoActions.Print(output, fetchText); return 1; }
        var source = "origin/" + branch;
        if (Git("rev-parse", "--verify", "--quiet", source + "^{commit}") is not (0, { Length: > 0 } sha)) return Refuse(output, $"there is no {source} after the fetch, so nothing was merged");
        return SkimDeployRun.Call(output, SkimDeployRun.Folder(), branch, sha, deadline, SkimDeployRun.Detached, Poll);
    }

    /// <summary>Time kept below the cap of one tool call, so the call ends by itself, its run going on, and the harness never ends it.</summary>
    static readonly TimeSpan Margin = TimeSpan.FromSeconds(45);

    /// <summary>How often a call reads the record of the run it waits on.</summary>
    static readonly TimeSpan Poll = TimeSpan.FromSeconds(5);

    /// <summary>The run of record, in the detached nst process skim-deploy starts: every program it runs may take SkimDeployStepMs in
    /// place of one call's cap, and none keeps an MSBuild node or a compiler server alive after it, which would hold the test folder.</summary>
    public static int Background(string record)
    {
        Environment.SetEnvironmentVariable(SkimDeployRun.Variable, null);
        Environment.SetEnvironmentVariable("MSBUILDDISABLENODEREUSE", "1");
        Environment.SetEnvironmentVariable("UseSharedCompilation", "false");
        RepoActions.TimeoutMs = Settings.Positive("SkimDeployStepMs");
        return SkimDeployRun.Run(record, (log, step) => SkimDeployRun.Read(record) is { } run ? Work(log, step, run.Branch, run.Commit) : 1);
    }

    /// <summary>The deploy of branch at sha, the commit the call read on origin, printed to output, naming each step as it starts.</summary>
    static int Work(TextWriter output, Action<string> step, string branch, string sha)
    {
        var repo = ClaudeFolder();
        (int Code, string Text) Git(params string[] args) => RepoActions.Run("git", args, repo);
        if (Git("symbolic-ref", "--quiet", "--short", "HEAD") is not (0, { Length: > 0 } current)) return Refuse(output, $"{repo} is on no branch (a detached HEAD), so there is no branch to merge into");
        var source = "origin/" + branch;
        output.WriteLine($"skim-deploy: {source} is {sha[..Math.Min(12, sha.Length)]}; {repo} is on {current}");
        step("check of the checkout's uncommitted changes");
        if (Mixed(output, repo, source)) return 1;

        if (Git("merge-base", "--is-ancestor", sha, "HEAD").Code == 0) output.WriteLine($"skim-deploy: {current} already holds {source}, so nothing was tested or merged");
        else
        {
            if (!Passes(output, step, repo, current, source, sha)) return 1;
            step("merge");
            // The commit the tests ran on is merged, under the message git gives origin/<branch>, though a fetch since moved it.
            var (merged, mergeText) = Git("merge", "--no-edit", "-m", $"Merge remote-tracking branch '{source}' into {current}", sha);
            if (merged != 0)
            {
                var (_, conflicted) = Git("diff", "--name-only", "--diff-filter=U");
                Git("merge", "--abort");
                output.WriteLine($"skim-deploy: merging {source} into {current} conflicts, so the merge was undone and nothing was deployed; these files conflict, so the branch is brought up to {current} and pushed again:");
                RepoActions.Print(output, conflicted.Length > 0 ? conflicted : mergeText);
                return 1;
            }
            output.WriteLine($"skim-deploy: merged {source} into {current}: {mergeText.ReplaceLineEndings("\n").Split('\n')[0]}");
        }
        var pushed = true;
        if (Git("rev-list", "--count", $"origin/{current}..HEAD") is not (0, "0"))
        {
            step("push");
            var (push, pushText) = Git("push", "origin", "HEAD:refs/heads/" + current);
            pushed = push == 0;
            output.WriteLine(pushed ? $"skim-deploy: pushed {current} to origin" : $"skim-deploy: the push of {current} to origin failed, so the merge is only in {repo}, which skim still deploys from:");
            if (!pushed) RepoActions.Print(output, pushText);
        }
        step("deploy");
        return Deployed(output, repo) && pushed ? 0 : 1;
    }

    /// <summary>Whether the checkout's uncommitted changes would mix with the merge, saying so: a file changed both in the checkout and
    /// on the branch since the two parted refuses the deploy, naming the files, so the merge never touches work not yet committed and
    /// an undone merge has nothing of it to lose. Other uncommitted files, such as the logs and stamps tools write in that checkout
    /// all day or another session's work in progress, stay as they are and are named, since skim's watch deploys HEAD, not them.</summary>
    static bool Mixed(TextWriter output, string repo, string source)
    {
        string[] Names(params string[] args) => RepoActions.Run("git", ["-c", "core.quotePath=false", .. args], repo) is (0, var text)
            ? text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        var staged = Names("diff", "--cached", "--name-only");
        if (staged.Length > 0)
        {
            output.WriteLine($"skim-deploy: refused: {repo} has changes staged for a commit, which git merge would record in the merge commit, so nothing was merged; whoever staged them commits or unstages them first: {string.Join(", ", staged.Take(5))}");
            return true;
        }
        var dirty = Names("diff", "--name-only", "HEAD");
        if (dirty.Length == 0) return false;
        var both = dirty.Intersect(Names("diff", "--name-only", "HEAD..." + source), StringComparer.Ordinal).ToArray();
        if (both.Length > 0)
        {
            output.WriteLine($"skim-deploy: refused: these files have uncommitted changes in {repo} and change on {source} too, so nothing was merged; whoever made the changes commits or drops them first:");
            foreach (var name in both) output.WriteLine("  " + name);
            return true;
        }
        output.WriteLine($"skim-deploy: {dirty.Length} files with uncommitted changes, none of them changed on {source}, stay as they are and are not deployed: {string.Join(", ", dirty.Take(5))}{(dirty.Length > 5 ? $" and {dirty.Length - 5} more" : "")}");
        return false;
    }

    /// <summary>Whether the branch's skim tests let it merge, saying why: every test passes on it; or, as the checkout's own HEAD may
    /// already fail some, every test that fails on it fails on HEAD too or passes when run again on it, as a test that waits on time
    /// may fail once under load, so the merge breaks no test that held and still carries the fix. A test it fails twice that HEAD
    /// passes, or a run that could not count its tests, keeps it out.</summary>
    static bool Passes(TextWriter output, Action<string> step, string repo, string current, string source, string sha)
    {
        step($"test on {source}");
        using var branch = SkimTestTree.Open(output, repo, sha);
        if (branch is null) return Out(output, $"skim could not be tested on {source}");
        var after = branch.Run(output, $"{source} ({sha[..Math.Min(12, sha.Length)]})");
        if (!after.Ran) return Out(output, $"no skim test ran on {source}");
        if (after.AllPassed) return true;
        var head = RepoActions.Run("git", ["rev-parse", "HEAD"], repo).Text;
        step($"test on the HEAD of {current}");
        RepoActions.TestRun? before;
        using (var main = SkimTestTree.Open(output, repo, head)) before = main?.Run(output, $"HEAD of {current} ({head[..Math.Min(12, head.Length)]})");
        if (before is not { Ran: true }) return Out(output, $"{after.Failed} skim tests fail on {source} and none could be counted on {current} to tell which it broke");
        var held = before.Failures.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var broken = after.Failures.Where(f => !held.Contains(f.Name)).ToList();
        output.WriteLine($"skim-deploy: {after.Failed - broken.Count} of the {after.Failed} tests that fail on {source} fail on {current} too");
        if (broken.Count == 0) return true;
        step($"test again on {source}, the {broken.Count} it fails that pass on {current}");
        var again = branch.Run(output, $"{source} again, only the {broken.Count} it fails that pass on {current}", [.. broken.Select(f => f.Name)]);
        var failedAgain = again.Failures.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var still = again.Ran ? broken.Where(f => failedAgain.Contains(f.Name)).ToList() : broken;
        if (still.Count == 0)
        {
            output.WriteLine($"skim-deploy: each of them passed when run again, so they failed once by chance, and {source} breaks no test that held");
            return true;
        }
        output.WriteLine($"skim-deploy: {still.Count} skim tests fail on {source}, run twice, that pass on {current}:");
        foreach (var (_, line) in still.Take(20)) output.WriteLine(line);
        if (still.Count > 20) output.WriteLine($"... and {still.Count - 20} more");
        return Out(output, $"{source} breaks tests that held");
    }

    static bool Out(TextWriter output, string why) { output.WriteLine($"skim-deploy: {why}, so it was not merged and nothing was deployed"); return false; }

    /// <summary>Deploys the checkout's HEAD unless skim's stamp already names a commit holding the same skim folder, and says which:
    /// HEAD is built in a worktree of its own, and the deployed skim.exe installs that build into its own folder with skim's deploy,
    /// the swap skim's watch makes when HEAD moves, so a deploy needs no watch running, and a watch that runs finds it done.</summary>
    static bool Deployed(TextWriter output, string repo)
    {
        var folder = Settings.Value("SkimFolder");
        var stamp = Path.Combine(repo, Settings.Value("SkimStamp"));
        string? Tree(string commit) => RepoActions.Run("git", ["rev-parse", "--verify", "--quiet", $"{commit}:{folder}"], repo) is (0, { Length: > 0 } t) ? t : null;
        string Stamp() => File.Exists(stamp) ? File.ReadAllText(stamp).Trim() : "";
        var head = RepoActions.Run("git", ["rev-parse", "HEAD"], repo).Text;
        var short12 = head[..Math.Min(12, head.Length)];
        var want = Tree("HEAD");
        if (want is null) { output.WriteLine($"skim-deploy: HEAD {short12} holds no {folder}, so nothing was deployed"); return false; }
        var before = Stamp();
        if (before.Length > 0 && Tree(before) == want) { output.WriteLine($"skim-deploy: already deployed: {stamp} reads {before}, which holds the {folder} of HEAD {short12}"); return true; }
        var deployer = Path.Combine(Path.GetDirectoryName(stamp)!, OperatingSystem.IsWindows() ? "skim.exe" : "skim");
        if (!File.Exists(deployer)) { output.WriteLine($"skim-deploy: there is no deployed skim at {deployer} to install the build with, so nothing was deployed"); return false; }
        using var built = SkimTestTree.Open(output, repo, head);
        if (built is null) { output.WriteLine($"skim-deploy: HEAD {short12} could not be built, so nothing was deployed"); return false; }
        var (code, text) = RepoActions.Run(deployer, ["deploy", "--from", built.Out, "--commit", head], repo);
        output.WriteLine($"skim-deploy: skim deploy --from the build of {short12} ended {code}:");
        RepoActions.Print(output, text);
        var after = Stamp();
        if (after.Length > 0 && Tree(after) == want) { output.WriteLine($"skim-deploy: deployed: {stamp} reads {after}, which holds the {folder} of HEAD {short12}"); return true; }
        output.WriteLine($"skim-deploy: not deployed: {stamp} reads {(after.Length > 0 ? after : "nothing")}, not the {folder} of HEAD {short12}");
        return false;
    }

    /// <summary>skim's main checkout: Claude Code's own folder, CLAUDE_CONFIG_DIR when set, else .claude in the user's profile. It is
    /// read from the profile, never from nst's home, since a test home gives nst a copy of the owner's decision list while git, gh and
    /// this checkout stay his, so nst test-home skim-deploy deploys skim for real, as a push from a test home is real.</summary>
    static string ClaudeFolder() => Path.GetFullPath(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"));

    static int Refuse(TextWriter output, string why) { output.WriteLine($"skim-deploy: {why}"); return 1; }
}
