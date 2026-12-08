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

    /// <summary>Runs git in root with no global or system config, so this machine's hooks folder, templates or signing never reach the test.</summary>
    int Git(params string[] args)
    {
        var global = Path.Combine(root, "global.gitconfig");
        if (!File.Exists(global)) File.WriteAllText(global, "");
        var start = new ProcessStartInfo("git", ["-C", root, "-c", "user.name=nst", "-c", "user.email=nst@example.com", .. args])
            { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["GIT_CONFIG_GLOBAL"] = global;
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        using var git = Process.Start(start)!;
        git.StandardOutput.ReadToEnd();
        git.StandardError.ReadToEnd();
        git.WaitForExit();
        return git.ExitCode;
    }

    [Fact]
    public void Stops_a_commit_whose_stored_message_carries_a_credit_line_and_keeps_a_clean_one()
    {
        Assert.Equal(0, Git("init", "-q"));
        // CommitHook.Installed runs git with this machine's config; the repository's own hooksPath outranks a global one.
        var hooks = Path.Combine(root, ".git", "hooks");
        Assert.Equal(0, Git("config", "core.hooksPath", hooks.Replace('\\', '/')));
        var machine = Path.Combine(root, "machine.json").Replace('\\', '/');
        File.WriteAllText(machine, """{ "AiCredit": ["^Co-Authored-By:.*ExampleBot"] }""");
        var nst = typeof(CommitHook).Assembly.Location.Replace('\\', '/');
        var host = DotnetHost.Path.Replace('\\', '/');
        Assert.Null(CommitHook.Write(hooks, $"exec \"{host}\" \"{nst}\" commit-msg \"$1\" \"{machine}\""));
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
