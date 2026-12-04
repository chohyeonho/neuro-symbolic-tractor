using Xunit;

namespace Nst.Tests;

/// <summary>The guard lets run only calls whose every command fits a shape the allowlist in the settings names.</summary>
public sealed class GuardTests : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends; the calls run here.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string Repo => Path.Combine(root, "parent", "repo").Replace('\\', '/');

    Guard Guard(bool hooked = true, bool listed = true) => new(
        listed ? new Dictionary<string, IReadOnlyList<string>> { ["ProtectedRepos"] = [Repo] } : [],
        "machine.json", Settings.Find, _ => hooked);

    string? Reason(string call, bool hooked = true, bool listed = true) =>
        Guard(hooked, listed).Reason(call.Replace("{repo}", Repo).Replace("{parent}", Path.GetDirectoryName(Repo)!.Replace('\\', '/')), root);

    [Theory]
    [InlineData("git status")]
    [InlineData("git add src/nst/Guard.cs && git commit -m 'Guard: deny by default'")]
    [InlineData("dotnet test --project tests/Nst.Tests -c Release")]
    [InlineData("dotnet run --project src/nst -c Release -- actions --json")]
    [InlineData("rm -rf bin obj")]
    [InlineData("rm -rf {repo}/bin")]
    public void Lets_through_a_call_that_fits_the_allowlist(string call) => Assert.Null(Reason(call));

    [Theory]
    [InlineData("git reset --hard")]
    [InlineData("git push -f")]
    [InlineData("git push -u origin +main")]
    [InlineData("git push -u origin :main")]
    [InlineData("git commit -n -m fix")]
    [InlineData("bash -c 'git status'")]
    [InlineData("if true; then git status; fi")]
    [InlineData("C:/Git/bin/git.exe status")]
    [InlineData("git status > out.txt")]
    [InlineData("git status 2>&1")]
    [InlineData("git status &")]
    [InlineData("git commit -m \"$MSG\"")]
    [InlineData("git reset \\\n--hard")]
    [InlineData("git commit -m fix''")]
    [InlineData("rm -rf {repo}")]
    [InlineData("rm -rf {parent}")]
    [InlineData("rm -r parent")]
    public void Refuses_a_call_that_fits_no_shape_or_is_not_plain(string call) => Assert.NotNull(Reason(call));

    [Theory]
    [InlineData("curl https://example.com", "Allow.curl")]
    [InlineData("git push -f", "Allow.git")]
    public void Names_the_setting_that_would_let_a_refused_call_run(string call, string setting) =>
        Assert.Contains(setting, Reason(call));

    [Fact]
    public void Refuses_a_commit_in_a_repository_without_the_commit_hook() => Assert.NotNull(Reason("git commit -m fix", hooked: false));

    [Fact]
    public void Refuses_every_delete_when_the_machine_file_lists_no_protected_repositories() =>
        Assert.NotNull(Reason("rm -rf bin", listed: false));
}
