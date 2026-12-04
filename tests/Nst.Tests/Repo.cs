namespace Nst.Tests;

/// <summary>The checkout the tests run in.</summary>
static class Repo
{
    public static readonly string Root = FindRoot();

    static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Build.props"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("no Directory.Build.props above the test output");
    }

    /// <summary>Paths of the files git tracks or would add, relative to the root.</summary>
    public static IReadOnlyList<string> Files() =>
        Proc.Run("git", ["ls-files", "--cached", "--others", "--exclude-standard", "-z"], Root).Out
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(f => File.Exists(Path.Combine(Root, f))).ToList();
}
