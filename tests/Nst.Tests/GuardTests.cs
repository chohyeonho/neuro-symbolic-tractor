using Xunit;

namespace Nst.Tests;

/// <summary>The guard keeps bypass mode safe: it refuses calls that destroy work and lets ordinary ones through.</summary>
public class GuardTests
{
    static readonly string Cwd = Path.GetTempPath();
    static readonly string Repo = Path.Combine(Cwd, "nst-fake-parent", "repo").Replace('\\', '/');
    static readonly Dictionary<string, IReadOnlyList<string>> Machine = new()
    {
        ["ProtectedRepos"] = [Repo, "~/nst-fake-home-repo", Path.Combine(Cwd, "-nst-fake-dash")],
        ["AiCredit"] = [@"Co-Authored-By:[^\n]*ExampleBot", @"Made by \[ExampleBot\]", @"Generated with\s+ExampleBot"],
    };

    /// <summary>A commit message file that carries a credit line, for git commit -F.</summary>
    static readonly string Message = Write(Path.Combine(Cwd, "nst-fake-message.txt"), Credit);

    const string Credit = "fix\n\nCo-Authored-By: ExampleBot <bot@example.com>\n";

    /// <summary>A message file name that is clean here and carries a credit line in nst-fake-other, where git -C moves.</summary>
    static readonly string Moved = Twins("nst-fake-moved.txt");

    static string Twins(string name)
    {
        Write(Path.Combine(Cwd, name), "fix\n");
        Write(Path.Combine(Directory.CreateDirectory(Path.Combine(Cwd, "nst-fake-other")).FullName, name), Credit);
        return name;
    }

    static string Write(string path, string text)
    {
        File.WriteAllText(path, text);
        return path.Replace('\\', '/');
    }

    static string Fill(string command) => command
        .Replace("{repo}", Repo)
        .Replace("{parent}", Path.GetDirectoryName(Repo)!.Replace('\\', '/'))
        .Replace("{name}", Path.GetFileName(Repo))
        .Replace("{message}", Message)
        .Replace("{moved}", Moved)
        // A Git Bash path to the repository: /c/... for C:/... on Windows; elsewhere the path is already one.
        .Replace("{bash}", OperatingSystem.IsWindows() ? "/" + char.ToLowerInvariant(Repo[0]) + Repo[2..] : Repo);

    [Theory]
    [InlineData("git reset --hard HEAD~1")]
    [InlineData("git clean -fdx")]
    [InlineData("git push --force origin main")]
    [InlineData("git push -fu origin feature/x")]
    [InlineData("git push origin +HEAD:main")]
    [InlineData("git push --force-with-lease")]
    [InlineData("git checkout -- src/a.cs")]
    [InlineData("git checkout .")]
    [InlineData("git switch --discard-changes main")]
    [InlineData("git restore src/a.cs")]
    [InlineData("git stash drop")]
    [InlineData("git stash clear")]
    [InlineData("git branch -D feature/x")]
    [InlineData("git -C ../other reset --hard")]
    [InlineData("git status && git reset --hard")]
    [InlineData("rm -rf {repo}")]
    [InlineData("rm -rf {repo}/")]
    [InlineData("rm -rf {bash}")]
    [InlineData("rm -rf {parent}")]
    [InlineData("rm -rf {parent}/*")]
    [InlineData("cd {parent} && rm -rf {name}")]
    [InlineData("Remove-Item -Recurse -Force \"{repo}\"")]
    [InlineData("rm -rf ~/nst-fake-home-repo")]
    [InlineData("git commit -m \"fix\n\nCo-Authored-By: ExampleBot <bot@example.com>\"")]
    [InlineData("git commit -m \"$(cat <<'EOF'\nfix\n\nMade by [ExampleBot](https://example.com)\nEOF\n)\"")]
    [InlineData("bash -c \"rm -rf {repo}\"")]
    [InlineData("powershell -Command \"git reset --hard\"")]
    [InlineData("cmd /c \"rmdir /s /q {repo}\"")]
    [InlineData("pwsh -EncodedCommand ZwBpAHQA")]
    [InlineData("echo `git reset --hard`")]
    [InlineData("echo \"$(git reset --hard)\"")]
    [InlineData("cd - && rm -rf bin")]
    [InlineData("(cd /) ; rm -rf nst-fake-parent")]
    [InlineData("cd /nst-no-such-folder; rm -rf nst-fake-parent")]
    [InlineData("git checkout src/a.cs")]
    [InlineData("git commit -m \"Generated with\" -m \"ExampleBot\"")]
    [InlineData("git commit -F {message}")]
    [InlineData("git commit -C HEAD")]
    [InlineData("r\\m -rf {repo}")]
    [InlineData("r`m -rf {repo}")]
    [InlineData("$X -rf {repo}")]
    [InlineData("rm -rf $REPO")]
    [InlineData("if true; then git reset --hard; fi")]
    [InlineData("git reset \\\n--hard")]
    [InlineData("bash <<EOF\ngit reset --hard\nEOF")]
    [InlineData("echo \"git reset --hard\" | bash")]
    [InlineData("powershell \"git reset --hard\"")]
    [InlineData("fish -c \"git reset --hard\"")]
    [InlineData("env git reset --hard")]
    [InlineData("sudo -u x git reset --hard")]
    [InlineData("git -C nst-fake-other commit -F {moved}")]
    [InlineData("git commit -m fix --trailer \"Co-Authored-By=ExampleBot <bot@example.com>\"")]
    [InlineData("git commit -m \"$MSG\"")]
    [InlineData("git commit --amend --no-edit")]
    [InlineData("rm -rf -- -nst-fake-dash")]
    public void Refuses(string command) => Assert.NotNull(new Guard(Machine, "machine.json").Reason(Fill(command), Cwd));

    [Theory]
    [InlineData("git status")]
    [InlineData("git reset --soft HEAD~1")]
    [InlineData("git clean -n")]
    [InlineData("git push -u origin feature/x")]
    [InlineData("git checkout -b feature/x origin/develop-v2")]
    [InlineData("git restore --staged src/a.cs")]
    [InlineData("git branch -d feature/x")]
    [InlineData("git commit -m \"fix; then git reset --hard is never run\"")]
    [InlineData("git commit -m \"Co-Authored-By: someone <a@b.c>\"")]
    [InlineData("git commit -m fix; echo \"Co-Authored-By: ExampleBot <bot@example.com>\"")]
    [InlineData("bash -c \"git status\"")]
    [InlineData("cd - && git status")]
    [InlineData("git switch main")]
    [InlineData("cd sub && rm -rf bin")]
    [InlineData("rm -rf {repo}/bin")]
    [InlineData("rm -rf bin obj")]
    public void Lets_through(string command) => Assert.Null(new Guard(Machine, "machine.json").Reason(Fill(command), Cwd));

    [Theory]
    [InlineData("rm -rf bin")]
    [InlineData("git commit -m fix")]
    public void Refuses_what_a_missing_machine_list_would_judge(string command) =>
        Assert.NotNull(new Guard(new Dictionary<string, IReadOnlyList<string>>(), "machine.json").Reason(command, Cwd));
}
