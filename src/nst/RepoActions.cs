using System.Text;

namespace Nst;

/// <summary>The repository and build actions: each runs git or dotnet in the current folder, the program and its flags fixed here
/// and filled only from the action's own inputs, so the engine never writes a shell line and nothing it writes is refused by shape.</summary>
/// <remarks>An input goes only where git or dotnet reads a value: the message after -m, the branch after HEAD:, a project path made
/// full. No input becomes a flag or a second command, and no shell runs. These actions own running git and dotnet for the engine;
/// the harness reaches them as nst actions like any other.</remarks>
public static class RepoActions
{
    [NstAction("status", "print git status of the current folder's repository: its branch and changed files", 3)]
    public static int Status(TextWriter output) => Program(output, "git", ["status"]);

    [NstAction("diff", "print the uncommitted changes of the current folder's repository, as git diff shows them", 3)]
    public static int Diff(TextWriter output) => Program(output, "git", ["diff"]);

    [NstAction("build", "run dotnet build in the current folder, or on project, a project or solution file or its folder, and print how it ended", 3)]
    public static int Build(TextWriter output, string project = "")
    {
        if (project.Length == 0) return Program(output, "dotnet", ["build"]);
        var full = Path.GetFullPath(project);
        if (!File.Exists(full) && !Directory.Exists(full)) { output.WriteLine($"there is no project at {full}"); return 1; }
        return Program(output, "dotnet", ["build", full]);
    }

    [NstAction("install-build", "install the nst built from the current folder, a checkout of nst: first it fetches origin and merges the origin branch this one follows (its upstream, else the origin branch of its name, else origin's InstallBranch, as for a detached HEAD), so an install never drops work another session pushed; a merge that conflicts is undone, its files are named and nothing is installed; then dotnet run --project src/nst -c Release -- install", 3)]
    public static int InstallBuild(TextWriter output)
    {
        if (!File.Exists(Path.Combine(Environment.CurrentDirectory, "src", "nst", "nst.csproj"))) { output.WriteLine($"{Environment.CurrentDirectory} is not a checkout of nst: it has no src/nst/nst.csproj"); return 1; }
        if (MergeOrigin(output) is not 0) return 1;
        return Program(output, "dotnet", ["run", "--project", "src/nst", "-c", "Release", "--", "install"]);
    }

    /// <summary>Fetches origin and merges the origin branch the current branch follows into it, before an install, so two sessions
    /// that install from their own branches never drop each other's pushed work (03:19, order 2123). 0 when merged or already in;
    /// else it prints why, leaves the checkout as it was and returns 1.</summary>
    static int MergeOrigin(TextWriter output)
    {
        var (fetched, fetchText) = Run("git", ["fetch", "origin"]);
        if (fetched != 0) { output.WriteLine("install-build: git fetch origin failed, so nothing was installed:"); Print(output, fetchText); return 1; }
        var (changed, dirty) = Run("git", ["status", "--porcelain", "--untracked-files=no"]);
        if (changed != 0 || dirty.Length > 0) { output.WriteLine("install-build: the checkout has uncommitted changes; commit them first, so the merge of origin cannot mix with them; nothing was installed"); Print(output, dirty); return 1; }
        var target = Follows();
        if (target is null) { output.WriteLine($"install-build: no origin branch to merge: not the upstream, not origin/<this branch>, not origin/{Settings.Value("InstallBranch")}; nothing was installed"); return 1; }
        var (merged, mergeText) = Run("git", ["merge", "--no-edit", target]);
        if (merged == 0) { output.WriteLine($"install-build: merged {target}: {mergeText.ReplaceLineEndings("\n").Split('\n')[0]}"); return 0; }
        var (_, conflicted) = Run("git", ["diff", "--name-only", "--diff-filter=U"]);
        Run("git", ["merge", "--abort"]);
        output.WriteLine($"install-build: merging {target} conflicts, so the merge was undone and nothing was installed; merge it by hand, settle these files, commit, and install again:");
        Print(output, conflicted.Length > 0 ? conflicted : mergeText);
        return 1;
    }

    /// <summary>The origin branch the current branch follows: its upstream, else origin/ and its name, else origin's InstallBranch;
    /// null when none of them is on origin.</summary>
    static string? Follows()
    {
        bool Exists(string reference) => Run("git", ["rev-parse", "--verify", "--quiet", reference + "^{commit}"]).Code == 0;
        if (Run("git", ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}"]) is (0, { Length: > 0 } upstream) && Exists(upstream)) return upstream;
        if (Run("git", ["symbolic-ref", "--quiet", "--short", "HEAD"]) is (0, { Length: > 0 } branch) && Exists("origin/" + branch)) return "origin/" + branch;
        var install = "origin/" + Settings.Value("InstallBranch");
        return Exists(install) ? install : null;
    }

    [NstAction("commit","commit every change of the current folder's repository, new files too, with message as the whole commit message, stored as written", 3)]
    public static int Commit(TextWriter output, string message)
    {
        var (code, text) = Run("git", ["add", "-A"]);
        if (code != 0) { Print(output, text); return code; }
        return Program(output, "git", ["commit", "-m", message]);
    }

    [NstAction("push", "push the current commit of the current folder's repository to origin as branch, a branch name", 3)]
    /// <remarks>The branch is named in full, refs/heads/, so a push from a detached HEAD, as in a worktree, still makes the branch.</remarks>
    public static int Push(TextWriter output, string branch) => Program(output, "git", ["push", "origin", "HEAD:refs/heads/" + branch]);

    [NstAction("log", "list the commits of the current folder's repository that are in to and not in from, oldest first, one line each: short id, parent ids (two for a merge), date, subject; first, a number from 1, starts the list at that commit when it is longer than one call prints", 3)]
    public static int Log(TextWriter output, string from, string to, string first = "1")
    {
        if (Refused(output, ("from", from), ("to", to))) return 1;
        if (!int.TryParse(first, out var start) || start < 1) { output.WriteLine($"first is {first}: give a number from 1"); return 1; }
        var (code, text) = Run("git", ["log", "--reverse", "--date=format:%Y-%m-%d %H:%M", "--format=%h %p %ad %s", $"{from}..{to}", "--"]);
        if (code != 0) { Print(output, text); return code; }
        string[] lines = text.Length == 0 ? [] : text.ReplaceLineEndings("\n").Split('\n');
        output.WriteLine($"{lines.Length} commits in {to} and not in {from}, oldest first; from commit {start}:");
        return Head(output, [.. lines.Skip(start - 1).Select((l, i) => $"{start + i}. {l}")]);
    }

    [NstAction("show", "show one commit of the current folder's repository: without path, its full id, author, date, whole message and the files it changed with their counts; with path, its change to that file as a patch", 3)]
    public static int Show(TextWriter output, string commit, string path = "")
    {
        if (Refused(output, ("commit", commit))) return 1;
        var (code, text) = path.Length == 0
            ? Run("git", ["show", "--stat=200", "--format=%H%nparents %P%n%an %ad%n%n%B", commit, "--"])
            : Run("git", ["show", "--format=%H %s", commit, "--", path]);
        return code != 0 ? Fail(output, code, text) : Head(output, text.ReplaceLineEndings("\n").Split('\n'));
    }

    [NstAction("fetch", "fetch every branch of origin into the current folder's repository, so its origin/ branches are as origin holds them now", 3)]
    public static int Fetch(TextWriter output) => Program(output, "git", ["fetch", "origin"]);

    [NstAction("branch", "make branch name in the current folder's repository from the commit or branch from, such as origin/develop, and switch the current folder to it; refused when the folder holds an uncommitted change", 3)]
    public static int Branch(TextWriter output, string name, string from) =>
        Refused(output, ("name", name), ("from", from)) ? 1 : Program(output, "git", ["switch", "-c", name, from]);

    [NstAction("switch", "switch the current folder to branch, a branch of its repository that exists, such as one branch made earlier", 3)]
    public static int Switch(TextWriter output, string branch) =>
        Refused(output, ("branch", branch)) ? 1 : Program(output, "git", ["switch", branch]);

    [NstAction("cherry-pick", "apply commit onto the current branch of the current folder as a new commit with its message; for a merge commit, parent names which parent's side it is applied against, 1 for the branch it was merged into; on a conflict the files show it: fix them and commit, which ends the pick, or cherry-pick-abort", 3)]
    public static int CherryPick(TextWriter output, string commit, string parent = "")
    {
        if (Refused(output, ("commit", commit))) return 1;
        if (parent.Length == 0) return Program(output, "git", ["cherry-pick", commit]);
        return parent.All(char.IsAsciiDigit) && parent != "0" ? Program(output, "git", ["cherry-pick", "-m", parent, commit])
            : Fail(output, 1, $"parent is {parent}: give the parent's number, such as 1");
    }

    [NstAction("cherry-pick-abort", "give up the cherry-pick under way in the current folder, putting the branch back as it was before it", 3)]
    public static int CherryPickAbort(TextWriter output) => Program(output, "git", ["cherry-pick", "--abort"]);

    [NstAction("pr-view", "print pull request pr of the current folder's repository: its title, state, branches, body and comments", 3)]
    public static int PrView(TextWriter output, string pr)
    {
        if (!IsNumber(pr)) return Fail(output, 1, $"pr is {pr}: give the pull request's number");
        var (code, text) = Run("gh", ["pr", "view", pr, "--comments"]);
        return code != 0 ? Fail(output, code, text) : Head(output, text.ReplaceLineEndings("\n").Split('\n'));
    }

    [NstAction("pr-diff", "print the change pull request pr of the current folder's repository makes, as a patch; names, as --name-only, prints only the files it changes", 3)]
    public static int PrDiff(TextWriter output, string pr, string names = "")
    {
        if (!IsNumber(pr)) return Fail(output, 1, $"pr is {pr}: give the pull request's number");
        if (names.Length > 0 && names != "--name-only") return Fail(output, 1, $"names is {names}: give --name-only or leave it out");
        var (code, text) = Run("gh", names.Length > 0 ? ["pr", "diff", pr, "--name-only"] : ["pr", "diff", pr]);
        return code != 0 ? Fail(output, code, text) : Head(output, text.ReplaceLineEndings("\n").Split('\n'));
    }

    static bool IsNumber(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);

    /// <summary>Whether an input that git reads as a name is refused, saying why: an empty one, or one starting with a dash, which git
    /// would read as a flag.</summary>
    static bool Refused(TextWriter output, params (string Name, string Value)[] inputs)
    {
        foreach (var (name, value) in inputs)
        {
            if (value.Trim().Length == 0) { output.WriteLine($"{name} is empty: give a branch, commit or ref"); return true; }
            if (value.StartsWith('-')) { output.WriteLine($"{name} is {value}: a name starting with a dash is read by git as a flag"); return true; }
        }
        return false;
    }

    static int Fail(TextWriter output, int code, string text) { Print(output, text); return code; }

    /// <summary>Prints the first lines that fit the output caps, since a list or a patch is read from its start, and says how many
    /// were left out.</summary>
    static int Head(TextWriter output, IReadOnlyList<string> lines)
    {
        var (room, chars) = (Actions.MaxOutputLines - Actions.ReasonLines - 2, Actions.MaxOutputChars - Actions.ReasonChars - 200);
        var (kept, used) = (0, 0);
        while (kept < lines.Count && kept < room && used + lines[kept].Length + 1 <= chars) used += lines[kept++].Length + 1;
        foreach (var line in lines.Take(kept)) output.WriteLine(line);
        if (kept < lines.Count) output.WriteLine($"... {lines.Count - kept} more lines left out");
        return 0;
    }

    static int Program(TextWriter output, string program, IReadOnlyList<string> args)
    {
        var (code, text) = Run(program, args);
        Print(output, text);
        return code;
    }

    /// <summary>Runs program with args in the current folder, with no shell, and returns its exit code and all it printed.</summary>
    static (int Code, string Text) Run(string program, IReadOnlyList<string> args)
    {
        var (code, said, error) = Proc.Run(program, args, Environment.CurrentDirectory, Settings.Positive("EngineToolTimeoutMs"), new UTF8Encoding(false));
        return (code, (said + error).TrimEnd());
    }

    /// <summary>Prints the last lines of text that fit the output caps, since a build or a push says how it ended last.</summary>
    static void Print(TextWriter output, string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var (room, chars) = (Actions.MaxOutputLines - Actions.ReasonLines - 1, Actions.MaxOutputChars - Actions.ReasonChars - 100);
        var kept = new List<string>();
        var used = 0;
        for (var i = lines.Length - 1; i >= 0 && kept.Count < room && used + lines[i].Length + 1 <= chars; i--)
        {
            kept.Add(lines[i]);
            used += lines[i].Length + 1;
        }
        kept.Reverse();
        if (kept.Count < lines.Length) output.WriteLine($"... {lines.Length - kept.Count} earlier lines left out");
        foreach (var line in kept) output.WriteLine(line);
    }
}
