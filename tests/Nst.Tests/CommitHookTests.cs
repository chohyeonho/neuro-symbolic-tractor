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

    /// <summary>Runs git in root with no global or system config, so this machine's hooks folder, templates or signing never reach the test;
    /// returns its exit code and what it and its hooks printed.</summary>
    (int Code, string Output) Git(params string[] args)
    {
        var global = Path.Combine(root, "global.gitconfig");
        if (!File.Exists(global)) File.WriteAllText(global, "");
        var start = new ProcessStartInfo("git", ["-C", root, "-c", "user.name=nst", "-c", "user.email=nst@example.com", .. args])
            { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["GIT_CONFIG_GLOBAL"] = global;
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        using var git = Process.Start(start)!;
        var output = git.StandardOutput.ReadToEndAsync();
        var error = git.StandardError.ReadToEnd();
        git.WaitForExit();
        return (git.ExitCode, output.Result + error);
    }

    [Fact]
    public void Stops_a_commit_whose_stored_message_carries_a_credit_line_and_keeps_a_clean_one()
    {
        Assert.Equal(0, Git("init", "-q").Code);
        // CommitHook.Installed runs git with this machine's config; the repository's own hooksPath outranks a global one.
        var hooks = Path.Combine(root, ".git", "hooks");
        Assert.Equal(0, Git("config", "core.hooksPath", hooks.Replace('\\', '/')).Code);
        var machine = Path.Combine(root, "machine.json").Replace('\\', '/');
        File.WriteAllText(machine, """{ "AiCredit": ["^Co-Authored-By:.*ExampleBot"] }""");
        var nst = typeof(CommitHook).Assembly.Location.Replace('\\', '/');
        var host = DotnetHost.Path.Replace('\\', '/');
        Assert.Null(CommitHook.Write(hooks, $"exec \"{host}\" \"{nst}\" commit-msg \"$1\" \"{machine}\""));
        Assert.True(CommitHook.Installed(root));
        // git adds the trailer itself, so only the message git stores shows it; the refusal shows it was the hook that stopped it.
        var (code, output) = Git("commit", "--allow-empty", "-m", "fix", "--trailer", "Co-Authored-By: ExampleBot <bot@example.com>");
        Assert.NotEqual(0, code);
        Assert.Contains("A commit does not carry an AI co-author trailer or credit line.", output);
        Assert.Equal(0, Git("commit", "--allow-empty", "-m", "fix").Code);
    }

    /// <summary>A foreign hook that quotes nst's marker below its second line is neither replaced nor counted as nst's.</summary>
    [Fact]
    public void Treats_a_hook_as_nst_s_only_when_its_second_line_is_the_marker()
    {
        Assert.Equal(0, Git("init", "-q").Code);
        var hooks = Path.Combine(root, ".git", "hooks");
        Assert.Equal(0, Git("config", "core.hooksPath", hooks.Replace('\\', '/')).Code);
        Directory.CreateDirectory(hooks);
        const string foreign = "#!/bin/sh\n./check-message \"$1\"\n# nst commit-msg hook\n";
        File.WriteAllText(Path.Combine(hooks, "commit-msg"), foreign);
        Assert.False(CommitHook.Installed(root));
        Assert.NotNull(CommitHook.Write(hooks, "exec true"));
        Assert.Equal(foreign, File.ReadAllText(Path.Combine(hooks, "commit-msg")));
    }

    /// <summary>A commit already reading the hook keeps reading the old whole script: a reinstall replaces the file whole, or,
    /// where Windows keeps an open file from being replaced, refuses and leaves it as it was.</summary>
    [Fact]
    public void Reinstalling_never_rewrites_the_hook_under_a_running_commit()
    {
        Assert.Null(CommitHook.Write(root, "exec old-nst commit-msg \"$1\""));
        var file = Path.Combine(root, "commit-msg");
        var old = File.ReadAllText(file);
        const string line = "exec new-nst commit-msg \"$1\"";
        using (var running = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            var refusal = CommitHook.Write(root, line);
            Assert.Equal(old, new StreamReader(running).ReadToEnd());
            Assert.Equal(refusal is null ? old.Replace("old-nst", "new-nst") : old, File.ReadAllText(file));
        }
        Assert.Equal([file], Directory.GetFiles(root));
        Assert.Null(CommitHook.Write(root, line));
        Assert.Contains("new-nst", File.ReadAllText(file));
    }

    [Fact]
    public void Leaves_another_commit_msg_hook_in_place()
    {
        File.WriteAllText(Path.Combine(root, "commit-msg"), "#!/bin/sh\nexit 0\n");
        Assert.NotNull(CommitHook.Write(root, "exec true"));
        Assert.Equal("#!/bin/sh\nexit 0\n", File.ReadAllText(Path.Combine(root, "commit-msg")));
    }
}
