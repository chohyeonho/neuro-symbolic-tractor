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

    [NstAction("install-build", "install the nst built from the current folder, a checkout of nst: dotnet run --project src/nst -c Release -- install, so a session can install the branch it built", 3)]
    public static int InstallBuild(TextWriter output)
    {
        if (!File.Exists(Path.Combine(Environment.CurrentDirectory, "src", "nst", "nst.csproj"))) { output.WriteLine($"{Environment.CurrentDirectory} is not a checkout of nst: it has no src/nst/nst.csproj"); return 1; }
        return Program(output, "dotnet", ["run", "--project", "src/nst", "-c", "Release", "--", "install"]);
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
