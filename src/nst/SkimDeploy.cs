namespace Nst;

/// <summary>Deploys a skim fix pushed on a branch, so it reaches the owner without a shell session doing the last steps by hand:
/// skim deploys when the HEAD of its main checkout moves, so this tests the branch apart from that checkout, and only when its tests
/// pass merges it there and pushes, then reads skim's own stamp to say whether the deploy landed.</summary>
/// <remarks>The checkout, its skim folder, the test project, the stamp and the wait are settings, and the branch is the one input,
/// read by git only as a name, so no input becomes a flag or a command. Nothing here builds or deploys skim itself: skim's watch
/// does, as it does for any move of that HEAD.</remarks>
public static class SkimDeploy
{
    [NstAction("skim-deploy", "deploy the skim fix pushed on origin's branch: in the ~/.claude main checkout fetch origin, refused when a file with an uncommitted change there changes on the branch too or a change is staged, leaving any other uncommitted file as it is, run the skim tests (tools/skim/tests/Skim.Tests) on origin/<branch> in a worktree of their own, skim built into its bin/out first, and only when they all pass, or every test failing there fails on the checkout's HEAD too, merge origin/<branch> into the main checkout's branch and push it, so skim deploys as it does when that HEAD moves; prints the test counts, the merge, the push and the deploy's outcome, read from skim's stamp, which it waits for a few minutes; a merge that conflicts is undone and its files named", 3)]
    public static int Deploy(TextWriter output, string branch)
    {
        if (RepoActions.Refused(output, ("branch", branch))) return 1;
        var repo = ClaudeFolder();
        if (!Directory.Exists(Path.Combine(repo, ".git"))) return Refuse(output, $"{repo} is not skim's main checkout: it has no .git folder");
        (int Code, string Text) Git(params string[] args) => RepoActions.Run("git", args, repo);

        if (Git("symbolic-ref", "--quiet", "--short", "HEAD") is not (0, { Length: > 0 } current)) return Refuse(output, $"{repo} is on no branch (a detached HEAD), so there is no branch to merge into");
        var (fetched, fetchText) = Git("fetch", "origin");
        if (fetched != 0) { Refuse(output, "git fetch origin failed, so nothing was merged:"); RepoActions.Print(output, fetchText); return 1; }
        var source = "origin/" + branch;
        if (Git("rev-parse", "--verify", "--quiet", source + "^{commit}") is not (0, { Length: > 0 } sha)) return Refuse(output, $"there is no {source} after the fetch, so nothing was merged");
        output.WriteLine($"skim-deploy: {source} is {sha[..Math.Min(12, sha.Length)]}; {repo} is on {current}");
        if (Mixed(output, repo, source)) return 1;

        var pushed = true;
        if (Git("merge-base", "--is-ancestor", source, "HEAD").Code == 0) output.WriteLine($"skim-deploy: {current} already holds {source}, so nothing was tested or merged");
        else
        {
            if (!Passes(output, repo, current, source, sha)) return 1;
            var (merged, mergeText) = Git("merge", "--no-edit", source);
            if (merged != 0)
            {
                var (_, conflicted) = Git("diff", "--name-only", "--diff-filter=U");
                Git("merge", "--abort");
                output.WriteLine($"skim-deploy: merging {source} into {current} conflicts, so the merge was undone and nothing was deployed; these files conflict, so the branch is brought up to {current} and pushed again:");
                RepoActions.Print(output, conflicted.Length > 0 ? conflicted : mergeText);
                return 1;
            }
            output.WriteLine($"skim-deploy: merged {source} into {current}: {mergeText.ReplaceLineEndings("\n").Split('\n')[0]}");
            var (push, pushText) = Git("push", "origin", "HEAD:refs/heads/" + current);
            pushed = push == 0;
            output.WriteLine(pushed ? $"skim-deploy: pushed {current} to origin" : $"skim-deploy: the push of {current} to origin failed, so the merge is only in {repo}, where skim still deploys from:");
            if (!pushed) RepoActions.Print(output, pushText);
        }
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

    /// <summary>Whether the branch's skim tests let it merge, saying why: every test passes on it, or, as the checkout's own HEAD may
    /// already fail some, every test that fails on it fails on HEAD too, so the merge breaks no test that held and still carries the
    /// fix; a test it fails that HEAD passes, or a run that could not count its tests, keeps it out.</summary>
    static bool Passes(TextWriter output, string repo, string current, string source, string sha)
    {
        var after = Tested(output, repo, sha, source);
        if (after is null || !after.Ran) { output.WriteLine($"skim-deploy: no skim test ran on {source}, so it was not merged and nothing was deployed"); return false; }
        if (after.AllPassed) return true;
        var head = RepoActions.Run("git", ["rev-parse", "HEAD"], repo).Text;
        var before = Tested(output, repo, head, $"HEAD of {current}");
        if (before is null || !before.Ran)
        {
            output.WriteLine($"skim-deploy: {after.Failed} skim tests fail on {source} and none could be counted on {current} to tell which it broke, so it was not merged and nothing was deployed");
            return false;
        }
        var held = before.Failures.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var broken = after.Failures.Where(f => !held.Contains(f.Name)).ToList();
        if (broken.Count == 0)
        {
            output.WriteLine($"skim-deploy: every one of the {after.Failed} tests that fail on {source} fails on {current} too, so it breaks no test that held");
            return true;
        }
        output.WriteLine($"skim-deploy: {broken.Count} skim tests fail on {source} that pass on {current}, so it was not merged and nothing was deployed:");
        foreach (var (_, line) in broken.Take(20)) output.WriteLine(line);
        if (broken.Count > 20) output.WriteLine($"... and {broken.Count - 20} more");
        return false;
    }

    /// <summary>Runs the skim tests on commit in a worktree of their own in the temp folder, apart from the main checkout, so the checkout
    /// that deploys skim moves only to a commit whose tests passed; the worktree goes after the run. skim is first built in Release into
    /// the worktree's own bin/out, the folder of SkimStamp, since the tests start that skim.exe, which a fresh worktree lacks. It is the temp folder, not nst's
    /// home, since skim's build links its CUDA library with tools that cannot open a path of non-ASCII letters, as a test home under a
    /// Korean folder name is.</summary>
    static RepoActions.TestRun? Tested(TextWriter output, string repo, string commit, string label)
    {
        output.WriteLine($"skim-deploy: the skim tests on {label} ({commit[..Math.Min(12, commit.Length)]}):");
        var tree = Path.Combine(Path.GetTempPath(), "nst-skim-deploy", commit[..Math.Min(12, commit.Length)]);
        RepoActions.Run("git", ["worktree", "remove", "--force", tree], repo);
        if (Directory.Exists(tree)) Directory.Delete(tree, true);
        RepoActions.Run("git", ["worktree", "prune"], repo);
        Directory.CreateDirectory(Path.GetDirectoryName(tree)!);
        var (added, addText) = RepoActions.Run("git", ["worktree", "add", "--detach", tree, commit], repo);
        if (added != 0) { output.WriteLine($"skim-deploy: no worktree for the tests at {tree}:"); RepoActions.Print(output, addText); return null; }
        try
        {
            var skim = RepoActions.BuildTarget(Path.Combine(tree, Settings.Value("SkimFolder")), tree, out var unbuilt);
            if (skim is null) { output.WriteLine($"skim-deploy: build {unbuilt}"); return null; }
            var exe = Path.Combine(tree, Path.GetDirectoryName(Settings.Value("SkimStamp"))!);
            var (built, buildText) = RepoActions.Run("dotnet", ["build", skim, "-c", "Release", "-o", exe, "-nodeReuse:false"], tree);
            if (built != 0) { output.WriteLine($"skim-deploy: skim did not build on {commit[..Math.Min(12, commit.Length)]}, so no test ran:"); RepoActions.Print(output, buildText); return null; }
            var project = RepoActions.BuildTarget(Path.Combine(tree, Settings.Value("SkimTests")), tree, out var refusal);
            if (project is null) { output.WriteLine($"skim-deploy: test {refusal}"); return null; }
            return RepoActions.Tests(output, tree, project, 0);
        }
        finally
        {
            RepoActions.Run("git", ["worktree", "remove", "--force", tree], repo);
            try { if (Directory.Exists(tree)) Directory.Delete(tree, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            RepoActions.Run("git", ["worktree", "prune"], repo);
        }
    }

    /// <summary>Waits for skim's stamp to name a commit whose skim folder is the one HEAD holds, as skim's watch writes once it has
    /// built and deployed that HEAD, and says which it found; a stamp still elsewhere when the wait ends is said with when it was
    /// written, since the watch may yet deploy it.</summary>
    static bool Deployed(TextWriter output, string repo)
    {
        var folder = Settings.Value("SkimFolder");
        var stamp = Path.Combine(repo, Settings.Value("SkimStamp"));
        string? Tree(string commit) => RepoActions.Run("git", ["rev-parse", "--verify", "--quiet", $"{commit}:{folder}"], repo) is (0, { Length: > 0 } t) ? t : null;
        var head = RepoActions.Run("git", ["rev-parse", "HEAD"], repo).Text;
        var want = Tree("HEAD");
        var wait = Settings.Positive("SkimDeployWaitMs");
        var until = DateTime.UtcNow.AddMilliseconds(wait);
        var read = "";
        while (true)
        {
            read = File.Exists(stamp) ? File.ReadAllText(stamp).Trim() : "";
            if (read.Length > 0 && want is not null && Tree(read) == want)
            {
                output.WriteLine($"skim-deploy: deployed: {stamp} reads {read}, which holds the {folder} of HEAD {head[..Math.Min(12, head.Length)]}");
                return true;
            }
            if (DateTime.UtcNow >= until) break;
            Thread.Sleep(5000);
        }
        var written = File.Exists(stamp) ? $", written {File.GetLastWriteTime(stamp):yyyy-MM-dd HH:mm:ss}" : "";
        output.WriteLine($"skim-deploy: not deployed within {wait / 1000} s: {stamp} reads {(read.Length > 0 ? read : "nothing")}{written}, not the {folder} of HEAD {head[..Math.Min(12, head.Length)]}; skim's watch deploys HEAD once it has been ahead for two minutes and builds, so call skim-deploy again to read the stamp, or look at the watch for a failed build");
        return false;
    }

    /// <summary>skim's main checkout: Claude Code's own folder, CLAUDE_CONFIG_DIR when set, else .claude in the user's profile. It is
    /// read from the profile, never from nst's home, since a test home gives nst a copy of the owner's decision list while git, gh and
    /// this checkout stay his, so nst test-home skim-deploy deploys skim for real, as a push from a test home is real.</summary>
    static string ClaudeFolder() => Path.GetFullPath(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"));

    static int Refuse(TextWriter output, string why) { output.WriteLine($"skim-deploy: {why}"); return 1; }
}
