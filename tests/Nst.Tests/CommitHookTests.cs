using System.Diagnostics;
using Xunit;

namespace Nst.Tests;

/// <summary>nst's commit-msg hook reads the message git is about to store and stops a commit that carries a credit line.</summary>
public sealed class CommitHookTests : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends; it holds a git repository.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose()
    {
        // git marks its object files read-only.
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(root, recursive: true);
    }

    int Git(params string[] args)
    {
        using var git = Process.Start(new ProcessStartInfo("git", ["-C", root, "-c", "user.name=nst", "-c", "user.email=nst@example.com", .. args])
            { RedirectStandardOutput = true, RedirectStandardError = true })!;
        git.StandardOutput.ReadToEnd();
        git.StandardError.ReadToEnd();
        git.WaitForExit();
        return git.ExitCode;
    }

    [Fact]
    public void Stops_a_commit_whose_stored_message_carries_a_credit_line_and_keeps_a_clean_one()
    {
        Assert.Equal(0, Git("init", "-q"));
        var machine = Path.Combine(root, "machine.json").Replace('\\', '/');
        File.WriteAllText(machine, """{ "AiCredit": ["^Co-Authored-By:.*ExampleBot"] }""");
        var nst = typeof(CommitHook).Assembly.Location.Replace('\\', '/');
        var host = DotnetHost.Path.Replace('\\', '/');
        Assert.Null(CommitHook.Write(Path.Combine(root, ".git", "hooks"), $"exec \"{host}\" \"{nst}\" commit-msg \"$1\" \"{machine}\""));
        Assert.True(CommitHook.Installed(root));
        // git adds the trailer itself, so only the message git stores shows it.
        Assert.NotEqual(0, Git("commit", "--allow-empty", "-m", "fix", "--trailer", "Co-Authored-By: ExampleBot <bot@example.com>"));
        Assert.Equal(0, Git("commit", "--allow-empty", "-m", "fix"));
    }

    [Fact]
    public void Leaves_another_commit_msg_hook_in_place()
    {
        File.WriteAllText(Path.Combine(root, "commit-msg"), "#!/bin/sh\nexit 0\n");
        Assert.NotNull(CommitHook.Write(root, "exec true"));
        Assert.Equal("#!/bin/sh\nexit 0\n", File.ReadAllText(Path.Combine(root, "commit-msg")));
    }
}
