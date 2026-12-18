using System.ComponentModel;
using System.Diagnostics;

namespace Nst;

/// <summary>A worktree of skim's checkout at one commit in the temp folder, with skim built into its own bin/out, so the skim tests
/// run on that commit apart from the main checkout that deploys skim; it goes when disposed.</summary>
/// <remarks>skim is built in Release into the worktree's bin/out, the folder of SkimStamp, since the tests start that skim.exe, which a
/// fresh worktree lacks. The temp folder holds it, not nst's home, since skim's build links its CUDA library with tools that cannot
/// open a path of non-ASCII letters, as a test home under a Korean folder name is.</remarks>
sealed class SkimTestTree : IDisposable
{
    readonly string repo, tree, project;

    /// <summary>The lock file beside the tree, held open for this process alone while the tree is used, so a sweep of another run,
    /// or of another tree of this run, never takes a tree away from under its tests or its build.</summary>
    readonly FileStream held;

    /// <summary>How many times Remove tries to delete a tree that will not go, ending what holds it between the tries.</summary>
    const int Tries = 4;

    /// <summary>How long Remove waits between two tries, so a process it ended lets go of its files.</summary>
    const int TryPauseMs = 2000;

    /// <summary>The folder skim was built into here, whose skim.exe the tests start and skim's deploy installs from.</summary>
    public string Out { get; }

    SkimTestTree(string repo, string tree, string project, string built, FileStream held) =>
        (this.repo, this.tree, this.project, Out, this.held) = (repo, tree, project, built, held);

    /// <summary>The folder every tree is made in, in the temp folder.</summary>
    internal static string Root() => Path.Combine(Path.GetTempPath(), "nst-skim-deploy");

    /// <summary>The folder of the worktree at commit, in the temp folder.</summary>
    internal static string Place(string commit) => Path.Combine(Root(), commit[..Math.Min(12, commit.Length)]);

    /// <summary>The lock file of the tree at tree, beside it.</summary>
    static string LockOf(string tree) => Path.TrimEndingDirectorySeparator(tree) + ".lock";

    /// <summary>The worktree at commit with skim built in it, or null after saying why it could not be made or built. Every tree an
    /// earlier run left in the temp folder that no run holds now is cleared first, each named, so a run cut off before its own
    /// removal leaves nothing for good; a folder at this tree's place that cannot be cleared is named with why, in place of git's
    /// 'already exists'.</summary>
    public static SkimTestTree? Open(TextWriter output, string repo, string commit)
    {
        var tree = Place(commit);
        Directory.CreateDirectory(Root());
        var held = Hold(tree);
        if (held is null)
        {
            output.WriteLine($"skim-deploy: another run holds the test folder {tree} ({LockOf(tree)}), so no worktree was made there");
            return null;
        }
        try
        {
            foreach (var line in Sweep(repo, tree)) output.WriteLine(line);
            if (Remove(repo, tree) is { } stuck)
            {
                output.WriteLine($"skim-deploy: the test folder {tree}, left by an earlier run, cannot be cleared, so no worktree was made there: {stuck}");
                return Let(held, tree);
            }
            var (added, addText) = RepoActions.Run("git", ["worktree", "add", "--detach", tree, commit], repo);
            if (added != 0) { output.WriteLine($"skim-deploy: no worktree for the tests at {tree}:"); RepoActions.Print(output, addText); return Let(held, tree); }
            var skim = RepoActions.BuildTarget(Path.Combine(tree, Settings.Value("SkimFolder")), tree, out var unbuilt);
            var project = skim is null ? null : RepoActions.BuildTarget(Path.Combine(tree, Settings.Value("SkimTests")), tree, out unbuilt);
            if (skim is null || project is null) { output.WriteLine($"skim-deploy: {unbuilt}"); Remove(repo, tree); return Let(held, tree); }
            var exe = Path.Combine(tree, Path.GetDirectoryName(Settings.Value("SkimStamp"))!);
            var (built, buildText) = RepoActions.Run("dotnet", ["build", skim, "-c", "Release", "-o", exe, "-nodeReuse:false"], tree);
            if (built != 0)
            {
                output.WriteLine($"skim-deploy: skim did not build on {commit[..Math.Min(12, commit.Length)]}, so no test ran:");
                RepoActions.Print(output, buildText);
                Remove(repo, tree);
                return Let(held, tree);
            }
            return new(repo, tree, project, exe, held);
        }
        catch { Let(held, tree); throw; }
    }

    /// <summary>The lock of the tree at tree, opened for this process alone, or null while another holds it.</summary>
    static FileStream? Hold(string tree)
    {
        try { return new FileStream(LockOf(tree), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Lets go of the lock of the tree at tree and deletes its file; null, for Open to return.</summary>
    static SkimTestTree? Let(FileStream held, string tree)
    {
        held.Dispose();
        try { File.Delete(LockOf(tree)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Clears every tree in the temp folder but own that no run holds, and the lock files left without one, returning a line
    /// for each tree cleared or left: a tree counts as held while its lock file is held, while a skim-deploy run of nst's state other
    /// than this process goes, as an nst from before the lock files may run it, or while a program in it runs. A cleared tree goes as
    /// Remove takes it, with no process ended, since none runs from it.</summary>
    internal static IReadOnlyList<string> Sweep(string repo, string own)
    {
        var lines = new List<string>();
        var root = Root();
        if (!Directory.Exists(root)) return lines;
        var other = OtherRunGoes();
        foreach (var dir in Directory.GetDirectories(root))
        {
            if (OrcaPlaces.Same(dir, own)) continue;
            using var lockHeld = File.Exists(LockOf(dir)) ? Hold(dir) : null;
            if (File.Exists(LockOf(dir)) && lockHeld is null) continue;
            if (lockHeld is null && other is { } run) { lines.Add($"skim-deploy: left the test folder {dir}: {run}, which may be using it"); continue; }
            if (Holders(dir) is { Count: > 0 } running) { lines.Add($"skim-deploy: left the test folder {dir}: a program in it still runs ({string.Join(", ", running)})"); continue; }
            var why = Remove(repo, dir, endHolders: false);
            lines.Add(why is null ? $"skim-deploy: cleared the test folder {dir}, left by an earlier run" : $"skim-deploy: could not clear the test folder {dir}, left by an earlier run: {why}");
            lockHeld?.Dispose();
            if (why is null)
                try { File.Delete(LockOf(dir)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        foreach (var file in Directory.GetFiles(root, "*.lock"))
        {
            var dir = file[..^".lock".Length];
            if (Directory.Exists(dir) || OrcaPlaces.Same(dir, own)) continue;
            using (var lone = Hold(dir)) if (lone is null) continue;
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return lines;
    }

    /// <summary>What says a skim-deploy run of another nst process goes now, or null when none does: its record's lock is held and its
    /// pid is not this process's.</summary>
    static string? OtherRunGoes()
    {
        var folder = SkimDeployRun.Folder();
        if (!Directory.Exists(folder)) return null;
        foreach (var record in Directory.GetFiles(folder, "*.json"))
            if (SkimDeployRun.Read(record) is { Done: false } run && run.Pid != Environment.ProcessId && SkimDeployRun.Going(record))
                return $"the skim-deploy run of {run.Branch} (nst pid {run.Pid}) goes";
        return null;
    }

    /// <summary>Runs the skim tests here, all of them or only the named ones, printing their counts under label.</summary>
    public RepoActions.TestRun Run(TextWriter output, string label, IReadOnlyCollection<string>? only = null)
    {
        output.WriteLine($"skim-deploy: the skim tests on {label}:");
        return RepoActions.Tests(output, tree, project, 0, only);
    }

    public void Dispose()
    {
        Remove(repo, tree);
        Let(held, tree);
    }

    /// <summary>Takes the worktree at tree out of repo and its folder off the disk; returns null once the folder is gone, else why
    /// it is still there.</summary>
    /// <remarks>git worktree remove alone leaves the folder whenever git no longer counts it as a worktree, as after a run cut off
    /// before its own removal, or a file in it cannot go, and Directory.Delete refuses a read-only file, as the objects of a git
    /// repository a test makes are, and any file a process still holds. So each try clears read-only marks before it deletes, ends
    /// between tries any process whose program lies in the tree, such as a skim.exe or a test host a cut-off run left running, and
    /// git worktree prune then drops the record of a worktree whose folder is gone.</remarks>
    internal static string? Remove(string repo, string tree, bool endHolders = true)
    {
        RepoActions.Run("git", ["worktree", "remove", "--force", "--force", tree], repo);
        string? why = null;
        for (var attempt = 0; attempt < Tries && Directory.Exists(tree); attempt++)
        {
            if (attempt > 0) { if (endHolders) EndHolders(tree); Thread.Sleep(TryPauseMs); }
            why = Clear(tree);
        }
        RepoActions.Run("git", ["worktree", "prune"], repo);
        return Directory.Exists(tree) ? why ?? "it is still there after the delete" : null;
    }

    /// <summary>Clears every read-only mark under tree and deletes it; returns null when that went through, else why not.</summary>
    internal static string? Clear(string tree)
    {
        try
        {
            var every = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (var entry in new DirectoryInfo(tree).EnumerateFileSystemInfos("*", every))
                if (entry.Attributes.HasFlag(FileAttributes.ReadOnly)) entry.Attributes &= ~FileAttributes.ReadOnly;
            var root = new DirectoryInfo(tree);
            if (root.Attributes.HasFlag(FileAttributes.ReadOnly)) root.Attributes &= ~FileAttributes.ReadOnly;
            Directory.Delete(tree, true);
            return null;
        }
        catch (DirectoryNotFoundException) { return null; }
        catch (IOException e) { return e.Message; }
        catch (UnauthorizedAccessException e) { return e.Message; }
    }

    /// <summary>Ends every process whose program file lies under tree, with the processes it started, and returns what it ended, as
    /// "name pid": only a run in that tree starts a program from it, so none of them is another session's.</summary>
    internal static IReadOnlyList<string> EndHolders(string tree) => Under(tree, end: true);

    /// <summary>Every process whose program file lies under tree, as "name pid", ending none, so a sweep leaves a tree a program
    /// still runs from.</summary>
    internal static IReadOnlyList<string> Holders(string tree) => Under(tree, end: false);

    static IReadOnlyList<string> Under(string tree, bool end)
    {
        var under = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tree)) + Path.DirectorySeparatorChar;
        var found = new List<string>();
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || process.MainModule?.FileName is not { } file) continue;
                    if (!Path.GetFullPath(file).StartsWith(under, StringComparison.OrdinalIgnoreCase)) continue;
                    if (end)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(10_000);
                    }
                    found.Add($"{process.ProcessName} {process.Id}");
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException or ArgumentException) { }
            }
        return found;
    }
}
