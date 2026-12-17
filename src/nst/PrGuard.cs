using System.Text;
using System.Text.Json;

namespace Nst;

/// <summary>Reads a repository's local tool settings and runs git for pr-check's private-link check.</summary>
public static class PrGuard
{
    /// <summary>Runs git with args against the repository at cwd and returns its exit code and trimmed standard output, waiting at most 8 seconds.</summary>
    /// <remarks>core.quotePath=false keeps a path with a Korean folder name as written, since git show cannot find it in its quoted \355 form.
    /// A git that cannot start or outlasts the wait is an InvalidOperationException.</remarks>
    internal static (int, string) Git(string cwd, string[] args)
    {
        var (code, output, _) = Proc.Run("git", ["-c", "core.quotePath=false", "-C", cwd, .. args], null, timeoutMs: 8000, encoding: new UTF8Encoding(false));
        return (code, output.Trim());
    }

    /// <summary>The repository's .claude/local/tools.json files that exist: at its top level first, then in the main checkout, the parent of the git common dir, so a worktree finds the main checkout's settings.</summary>
    static IEnumerable<string> LocalTools(string cwd, Func<string, string[], (int, string)> git)
    {
        var (c1, top) = git(cwd, ["rev-parse", "--show-toplevel"]);
        var (c2, common) = git(cwd, ["rev-parse", "--path-format=absolute", "--git-common-dir"]);
        var roots = new List<string>();
        if (c1 == 0 && top.Length > 0) roots.Add(top);
        if (c2 == 0 && common.Length > 0 && Path.GetDirectoryName(common.TrimEnd('/', '\\')) is { } main) roots.Add(main);
        return roots.Select(r => Path.Combine(r, ".claude", "local", "tools.json")).Where(File.Exists);
    }

    /// <summary>docs.explanations of the repository at cwd, the folder its PR explanation documents live in, else null.</summary>
    internal static string? Explanations(string cwd, Func<string, string[], (int, string)> git)
    {
        if (LocalTools(cwd, git).FirstOrDefault() is not { } file) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        return doc.RootElement.TryGetProperty("docs", out var d) && d.TryGetProperty("explanations", out var e) ? e.GetString() : null;
    }
}
