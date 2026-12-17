namespace Nst;

/// <summary>A worktree of skim's checkout at one commit in the temp folder, with skim built into its own bin/out, so the skim tests
/// run on that commit apart from the main checkout that deploys skim; it goes when disposed.</summary>
/// <remarks>skim is built in Release into the worktree's bin/out, the folder of SkimStamp, since the tests start that skim.exe, which a
/// fresh worktree lacks. The temp folder holds it, not nst's home, since skim's build links its CUDA library with tools that cannot
/// open a path of non-ASCII letters, as a test home under a Korean folder name is.</remarks>
sealed class SkimTestTree : IDisposable
{
    readonly string repo, tree, project;

    /// <summary>The folder skim was built into here, whose skim.exe the tests start and skim's deploy installs from.</summary>
    public string Out { get; }

    SkimTestTree(string repo, string tree, string project, string built) => (this.repo, this.tree, this.project, Out) = (repo, tree, project, built);

    /// <summary>The worktree at commit with skim built in it, or null after saying why it could not be made or built.</summary>
    public static SkimTestTree? Open(TextWriter output, string repo, string commit)
    {
        var tree = Path.Combine(Path.GetTempPath(), "nst-skim-deploy", commit[..Math.Min(12, commit.Length)]);
        Remove(repo, tree);
        Directory.CreateDirectory(Path.GetDirectoryName(tree)!);
        var (added, addText) = RepoActions.Run("git", ["worktree", "add", "--detach", tree, commit], repo);
        if (added != 0) { output.WriteLine($"skim-deploy: no worktree for the tests at {tree}:"); RepoActions.Print(output, addText); return null; }
        var skim = RepoActions.BuildTarget(Path.Combine(tree, Settings.Value("SkimFolder")), tree, out var unbuilt);
        var project = skim is null ? null : RepoActions.BuildTarget(Path.Combine(tree, Settings.Value("SkimTests")), tree, out unbuilt);
        if (skim is null || project is null) { output.WriteLine($"skim-deploy: {unbuilt}"); Remove(repo, tree); return null; }
        var exe = Path.Combine(tree, Path.GetDirectoryName(Settings.Value("SkimStamp"))!);
        var (built, buildText) = RepoActions.Run("dotnet", ["build", skim, "-c", "Release", "-o", exe, "-nodeReuse:false"], tree);
        if (built != 0)
        {
            output.WriteLine($"skim-deploy: skim did not build on {commit[..Math.Min(12, commit.Length)]}, so no test ran:");
            RepoActions.Print(output, buildText);
            Remove(repo, tree);
            return null;
        }
        return new(repo, tree, project, exe);
    }

    /// <summary>Runs the skim tests here, all of them or only the named ones, printing their counts under label.</summary>
    public RepoActions.TestRun Run(TextWriter output, string label, IReadOnlyCollection<string>? only = null)
    {
        output.WriteLine($"skim-deploy: the skim tests on {label}:");
        return RepoActions.Tests(output, tree, project, 0, only);
    }

    public void Dispose() => Remove(repo, tree);

    static void Remove(string repo, string tree)
    {
        RepoActions.Run("git", ["worktree", "remove", "--force", tree], repo);
        try { if (Directory.Exists(tree)) Directory.Delete(tree, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        RepoActions.Run("git", ["worktree", "prune"], repo);
    }
}
