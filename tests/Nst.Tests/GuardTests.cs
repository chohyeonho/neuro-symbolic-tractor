using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        "machine.json", _ => hooked);

    string? Reason(string call, bool hooked = true, bool listed = true, string? cwd = null) =>
        Guard(hooked, listed).Reason(call.Replace("{repo}", Repo).Replace("{parent}", Path.GetDirectoryName(Repo)!.Replace('\\', '/')), cwd ?? root);

    [Theory]
    [InlineData("git status")]
    [InlineData("git add src/nst/Guard.cs && git commit -m 'Guard: deny by default'")]
    [InlineData("dotnet test --project tests/Nst.Tests -c Release")]
    [InlineData("dotnet run --project src/nst -c Release -- actions --json")]
    [InlineData("rm -rf bin obj")]
    [InlineData("rm -rf {repo}/bin")]
    public void Lets_through_a_call_that_fits_the_allowlist(string call) => Assert.Null(Reason(call));

    /// <summary>A consumer opens, updates, reads and comments on its pull request through gh, and gh runs nothing else.</summary>
    [Theory]
    [InlineData("gh pr create --draft --base main --title 'fix: the build' --body 'what changed'")]
    [InlineData("gh pr edit 176 --body 'what changed'")]
    [InlineData("gh pr view")]
    [InlineData("gh pr view 176 --json state")]
    [InlineData("gh pr comment 176 --body 'tests pass'")]
    public void Lets_gh_create_edit_view_and_comment_on_a_pull_request(string call) => Assert.Null(Reason(call));

    [Theory]
    [InlineData("gh pr merge 176")]
    [InlineData("gh pr close 176")]
    [InlineData("gh pr ready 176")]
    [InlineData("gh pr reopen 176")]
    [InlineData("gh pr checkout 176")]
    [InlineData("gh pr create")]
    [InlineData("gh pr edit")]
    [InlineData("gh pr comment")]
    [InlineData("gh pr")]
    [InlineData("gh repo delete owner/repo --yes")]
    [InlineData("gh api -X DELETE repos/owner/repo")]
    [InlineData("gh issue comment 1 --body x")]
    [InlineData("gh auth token")]
    [InlineData("gh --repo owner/repo pr merge 1")]
    public void Refuses_any_gh_call_but_those_four_pull_request_shapes(string call) => Assert.Contains("fits no shape in Allow.gh", Reason(call));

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

    /// <summary>dotnet hands MSBuild a word starting with / as a switch, named by what comes before its first :, and a word
    /// starting with @ as a response file; /flp:logfile= or /pp: would overwrite any file, a protected repository's .git included.</summary>
    [Theory]
    [InlineData("dotnet build /flp:logfile={repo}/.git/packed-refs -c Release")]
    [InlineData("dotnet build /pp:{repo}/.git/HEAD -c Release")]
    [InlineData("dotnet build /fileLogger -c Release")]
    [InlineData("dotnet build /bl -c Release")]
    [InlineData("dotnet build /p:OutputPath={repo}/.git/ -c Release")]
    [InlineData("dotnet build '@build.rsp' -c Release")]
    [InlineData("dotnet test --project /flp:logfile=out.log")]
    public void Refuses_a_path_slot_word_the_program_reads_as_a_switch(string call) => Assert.Contains("fits no shape in Allow.dotnet", Reason(call));

    /// <summary>A Git Bash path has a second / before any :, so the switch name MSBuild would read holds a /, which none does.</summary>
    [Theory]
    [InlineData("dotnet build /c/Users/x/proj -c Release")]
    [InlineData("dotnet test --project /c/Users/x/proj/tests")]
    [InlineData("git add /c/Users/x/proj/a.cs")]
    public void Lets_a_git_bash_path_through_a_path_slot(string call) => Assert.Null(Reason(call));

    /// <summary>An 8.3 short name such as PARENT~1 can name a folder holding a protected repository under another spelling.</summary>
    [Theory]
    [InlineData("rm -rf 'PARENT~1'")]
    [InlineData("rm -rf \"PARENT~1/repo\"")]
    public void Refuses_a_quoted_tilde_other_than_the_home_folder(string call) => Assert.NotNull(Reason(call));

    /// <summary>Windows PowerShell 5.1 wraps a word holding a space in " without escaping, so a " inside it, or a \ ending it,
    /// splits it into several arguments, here --no-verify.</summary>
    [Theory]
    [InlineData("git commit -m 'm\" --no-verify --allow-empty -m \"Co-Authored-By: Bot'")]
    [InlineData("git commit -m 'fix the path C:\\'")]
    public void Refuses_a_double_quote_inside_single_quotes_or_a_backslash_ending_them(string call) => Assert.NotNull(Reason(call));

    /// <summary>Only a space or a tab parts words. PowerShell ends a statement at a lone carriage return, where Git Bash reads
    /// one word, so the guard would judge one command while PowerShell runs a second one unjudged. The refusal comes from
    /// reading, not from the first command happening to fit no shape.</summary>
    [Theory]
    [InlineData("dotnet run --project src/nst -c Release -- x\rRemove-Item -Recurse -Force {repo}")]
    [InlineData("git add x\rgit commit -m m")]
    public void Refuses_a_carriage_return_that_PowerShell_reads_as_a_new_statement(string call) => Assert.Contains("U+000D", Reason(call));

    /// <summary>Windows PowerShell 5.1 reads --% as stop-parsing even quoted, so the words after it reach the program split
    /// otherwise than the guard read them; dotnet run's {any} slot would take it. Unquoted, its % is not plain.</summary>
    [Theory]
    [InlineData("dotnet run --project src/nst -c Release -- '--%' 'hello world'")]
    [InlineData("dotnet run --project src/nst -c Release -- \"--%\" 'hello world'")]
    public void Refuses_the_stop_parsing_token_quoted(string call) => Assert.Contains("--%, after which PowerShell", Reason(call));

    /// <summary>PowerShell parts words at a vertical tab, form feed, NUL, NEL or a Unicode line or paragraph separator, where
    /// bash reads one word. Inside quotes both read them as text, but a NUL ends a program argument, so the guard refuses
    /// every control character but a tab or a new line, quoted or not.</summary>
    [Theory]
    [InlineData("git add x\vy")]
    [InlineData("git add x\fy")]
    [InlineData("git add x\0y")]
    [InlineData("git add x\u0085y")]
    [InlineData("git add x\u2028y")]
    [InlineData("git add x\u2029y")]
    [InlineData("git add x\u001fy")]
    [InlineData("git commit -m 'a\rb'")]
    [InlineData("git commit -m \"a\vb\"")]
    [InlineData("git commit -m 'a\0b'")]
    [InlineData("git commit -m 'a\u2028b'")]
    public void Refuses_a_control_character_but_a_tab_or_new_line_quoted_or_not(string call) => Assert.NotNull(Reason(call));

    /// <summary>A tab parts words, and a tab or a new line inside quotes is text, to bash and PowerShell alike.</summary>
    [Theory]
    [InlineData("git\tstatus")]
    [InlineData("git commit -m 'subject\n\nbody'")]
    [InlineData("git commit -m \"a\tb\"")]
    public void Lets_a_tab_or_a_quoted_new_line_through(string call) => Assert.Null(Reason(call));

    [Theory]
    [InlineData(".git")]
    [InlineData(".git/objects")]
    [InlineData(".git/hooks/commit-msg")]
    [InlineData("./.GIT/")]
    public void Refuses_deleting_a_protected_repository_s_git_folder_or_anything_in_it(string path)
    {
        Assert.NotNull(Reason($"rm -rf {path}", cwd: Repo));
        Assert.NotNull(Reason($"rm -rf {{repo}}/{path}"));
    }

    /// <summary>PowerShell's Remove-Item reads a provider or device path, such as GLOBALROOT's with no :, as the folder it names,
    /// which the guard would resolve under cwd, so it refuses a delete of any path it cannot resolve the way every shell does.</summary>
    [Theory]
    [InlineData("rm -r FileSystem::{repo}")]
    [InlineData("rm -rf //./{repo}")]
    [InlineData("rm -rf //./GLOBALROOT/Device/HarddiskVolume3/Users")]
    [InlineData("rm -r C:repo")]
    [InlineData("rm -r Temp:/repo")]
    public void Refuses_deleting_a_provider_device_or_drive_relative_path(string call) =>
        Assert.Contains("nst cannot tell which folder", Reason(call, cwd: Path.GetDirectoryName(Repo)));

    [Fact]
    public void Lets_a_delete_inside_a_protected_repository_outside_its_git_folder_run() =>
        Assert.Null(Reason("rm -rf .github bin", cwd: Repo));

    [Theory]
    [InlineData("curl https://example.com", "Allow.curl")]
    [InlineData("git push -f", "Allow.git")]
    public void Names_the_setting_that_would_let_a_refused_call_run(string call, string setting) =>
        Assert.Contains(setting, Reason(call));

    [Fact]
    public void Refuses_a_commit_in_a_repository_without_the_commit_hook() => Assert.NotNull(Reason("git commit -m fix", hooked: false));

    /// <summary>The guard checks the hook before anything runs, so a delete earlier in the call, or beside it in a pipe, could remove it first.</summary>
    [Theory]
    [InlineData("rm .git/hooks/commit-msg; git commit -m fix")]
    [InlineData("rm -rf .git/hooks && git commit -m fix")]
    [InlineData("git commit -m fix | rm .git/hooks/commit-msg")]
    public void Refuses_a_commit_in_the_same_call_as_a_delete(string call) => Assert.NotNull(Reason(call));

    /// <summary>dotnet runs the workspace's own build, test or program code, which can replace the hook as a delete can remove it.</summary>
    [Theory]
    [InlineData("dotnet build /flp:logfile=.git/hooks/commit-msg -c Release && git commit -m m")]
    [InlineData("dotnet build src/nst -c Release && git commit -m m")]
    [InlineData("git commit -m m; dotnet test --project tests/Nst.Tests")]
    [InlineData("git commit -m m | dotnet run --project src/nst -c Release -- actions")]
    public void Refuses_a_commit_in_the_same_call_as_a_command_that_can_write_the_hook(string call) => Assert.NotNull(Reason(call));

    [Fact]
    public void Names_why_a_commit_beside_a_build_is_refused() =>
        Assert.Contains("dotnet runs the workspace's own code", Reason("dotnet build src/nst -c Release && git commit -m m"));

    [Fact]
    public void Refuses_every_delete_when_the_machine_file_lists_no_protected_repositories() =>
        Assert.NotNull(Reason("rm -rf bin", listed: false));

    /// <summary>Runs nst's guard-hook as a separate process, as an agent would, with payload on standard input; returns what it printed.</summary>
    /// <remarks>The hook reads a machine file of this test's own, protecting repo (Repo when null), never this machine's real one. The payload
    /// goes in as UTF-8, or as raw bytes when given; codePage, when not 0, runs the hook in a console set to that code page.</remarks>
    (int Code, string Out) Hook(string payload, string? repo = null, int codePage = 0, byte[]? raw = null)
    {
        var nst = typeof(Nst.Guard).Assembly.Location;
        var machine = Path.Combine(root, "machine.json");
        File.WriteAllText(machine, new JsonObject { ["ProtectedRepos"] = new JsonArray(repo ?? Repo) }.ToJsonString());
        var start = codePage == 0
            ? new ProcessStartInfo(DotnetHost.Path, [nst, "guard-hook", machine])
            // cmd /s drops only the outer quotes, so each quoted path may hold spaces.
            : new ProcessStartInfo("cmd.exe", $"/d /s /c \"chcp {codePage}>nul & \"{DotnetHost.Path}\" \"{nst}\" guard-hook \"{machine}\"\"") { CreateNoWindow = true };
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardInputEncoding = start.StandardOutputEncoding = new UTF8Encoding(false);
        using var hook = Process.Start(start)!;
        if (raw is null) hook.StandardInput.Write(payload);
        else hook.StandardInput.BaseStream.Write(raw);
        hook.StandardInput.Close();
        var output = hook.StandardOutput.ReadToEndAsync();
        hook.StandardError.ReadToEnd();
        hook.WaitForExit();
        return (hook.ExitCode, output.Result);
    }

    [Fact]
    public void Runs_nst_on_the_dotnet_host_running_now_not_the_first_on_path()
    {
        var install = Directory.CreateDirectory(Path.Combine(root, "install")).FullName;
        var runtime = Directory.CreateDirectory(Path.Combine(install, "shared", "Microsoft.NETCore.App", "10.0.0")).FullName + Path.DirectorySeparatorChar;
        Assert.Equal("dotnet", DotnetHost.Pick(null, runtime));
        var host = Path.Combine(install, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        File.WriteAllText(host, "");
        Assert.Equal(host, DotnetHost.Pick(null, runtime));
        Assert.Equal(host, DotnetHost.Pick("", runtime));
        Assert.Equal("C:/sdk/dotnet.exe", DotnetHost.Pick("C:/sdk/dotnet.exe", runtime));
        Assert.NotEqual("dotnet", DotnetHost.Path);
    }

    string Payload(string command) => new JsonObject { ["tool_name"] = "Bash", ["cwd"] = root, ["tool_input"] = new JsonObject { ["command"] = command } }.ToJsonString();

    [Fact]
    public void The_hook_judges_deletes_by_the_machine_file_it_is_given()
    {
        var decision = JsonNode.Parse(Hook(Payload($"rm -rf {Repo}")).Out)!["hookSpecificOutput"]!;
        Assert.Equal("deny", (string)decision["permissionDecision"]!);
        Assert.Contains(Path.GetFullPath(Repo), (string)decision["permissionDecisionReason"]!);
    }

    /// <summary>The hook reads its payload as UTF-8 whatever the console's code page, so a cwd outside ASCII stays the folder it names.</summary>
    /// <remarks>Read with code page 437, the cwd's letter turned into two others, a relative delete then resolved outside the protected
    /// repository, and the hook let it run. Its reply is ASCII, so the code page cannot rewrite the path the reason names.</remarks>
    [Fact]
    public void The_hook_reads_a_cwd_outside_ascii_as_utf8_whatever_the_console_code_page()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only a Windows console reads standard input by its code page");
        var repo = Path.Combine(root, "caf\u00e9", "repo").Replace('\\', '/');
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        // An agent writes the letter as UTF-8 bytes, not as a \u escape, which would hide the code page from the hook.
        var payload = new JsonObject { ["tool_name"] = "Bash", ["cwd"] = repo, ["tool_input"] = new JsonObject { ["command"] = "rm -rf .git" } }
            .ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var (code, output) = Hook(payload, repo, codePage: 437);
        Assert.Equal(0, code);
        var decision = JsonNode.Parse(output.Length > 0 ? output : "{}")!["hookSpecificOutput"];
        Assert.Equal("deny", (string?)decision?["permissionDecision"]);
        Assert.Contains(Path.GetFullPath(repo), (string?)decision?["permissionDecisionReason"]);
        Assert.All(output, c => Assert.True(c < 128));
    }

    /// <summary>A byte-order mark must not swap the strict UTF-8 reader for another decoder; a payload that is not UTF-8 is refused.</summary>
    [Fact]
    public void The_hook_refuses_a_utf16_payload_with_a_byte_order_mark()
    {
        var (code, output) = Hook("", raw: [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Payload("git status"))]);
        Assert.Equal(0, code);
        var decision = JsonNode.Parse(output.Length > 0 ? output : "{}")!["hookSpecificOutput"];
        Assert.Equal("deny", (string?)decision?["permissionDecision"]);
        Assert.Contains("nst guard failed", (string?)decision?["permissionDecisionReason"]);
    }

    [Theory]
    [InlineData("git reset --hard", "Allow.git")]
    [InlineData("not json", "nst guard failed")]
    public void The_hook_denies_a_refused_or_unreadable_call_with_its_reason(string call, string reason)
    {
        var (code, output) = Hook(call == "not json" ? call : Payload(call));
        Assert.Equal(0, code);
        var decision = JsonNode.Parse(output)!["hookSpecificOutput"]!;
        Assert.Equal("deny", (string)decision["permissionDecision"]!);
        Assert.Contains(reason, (string)decision["permissionDecisionReason"]!);
    }

    [Fact]
    public void The_hooks_reason_starts_with_the_lead_a_transcript_reader_knows_the_guard_by() =>
        Assert.StartsWith(Nst.Guard.DenyLead, (string)JsonNode.Parse(Hook(Payload("git reset --hard")).Out)!["hookSpecificOutput"]!["permissionDecisionReason"]!);

    [Fact]
    public void The_hook_lets_an_allowed_call_run() => Assert.Equal((0, ""), Hook(Payload("git status")));

    [Fact]
    public void The_hook_passes_a_tool_call_with_no_command() =>
        Assert.Null(Guard().HookReason("""{ "tool_name": "Read", "tool_input": { "file_path": "README.md" } }"""));

    [Fact]
    public void The_hook_judges_a_call_in_the_folder_the_payload_names() =>
        Assert.NotNull(Guard().HookReason(new JsonObject { ["cwd"] = Path.GetDirectoryName(Repo), ["tool_input"] = new JsonObject { ["command"] = "rm -rf repo" } }.ToJsonString()));

    /// <summary>The agent starts the hook with no shell to parse it, and a hook that does not start or fails refuses the call.</summary>
    /// <remarks>A missing, moved or half-rebuilt nst gives no verdict; without onFailure block the agent would run the call unjudged.</remarks>
    [Fact]
    public void The_hooks_file_runs_nst_in_exec_form_before_every_tool_call_and_blocks_it_when_nst_fails()
    {
        var entry = JsonNode.Parse(Nst.Guard.Hooks("C:/nst bin/nst.exe"))!["hooks"]!["PreToolUse"]![0]!;
        Assert.Equal("*", (string)entry["matcher"]!);
        var hook = entry["hooks"]![0]!;
        Assert.Equal("C:/nst bin/nst.exe", (string)hook["command"]!);
        Assert.Equal(["guard-hook"], hook["args"]!.AsArray().Select(a => (string)a!));
        Assert.Equal("block", (string)hook["onFailure"]!);
        var dotnet = JsonNode.Parse(Nst.Guard.Hooks("C:/dotnet/dotnet.exe", "C:/nst/nst.dll"))!["hooks"]!["PreToolUse"]![0]!["hooks"]![0]!;
        Assert.Equal("C:/dotnet/dotnet.exe", (string)dotnet["command"]!);
        Assert.Equal(["C:/nst/nst.dll", "guard-hook"], dotnet["args"]!.AsArray().Select(a => (string)a!));
    }

    [Fact]
    public void A_consumer_runs_its_program_with_the_guard_arguments_naming_the_hooks_file()
    {
        var machine = new Dictionary<string, IReadOnlyList<string>> { ["GuardArguments"] = ["--settings", "{hooks}"] };
        Assert.Equal(["agent", "--fast", "--settings", "C:/h.json"], Nst.Guard.Consumer(["agent", "--fast"], machine, "C:/h.json"));
    }

    [Fact]
    public void Refuses_a_consumer_without_guard_arguments() =>
        Assert.Contains("GuardArguments", Assert.Throws<InvalidOperationException>(() => Nst.Guard.Consumer(["agent"], new Dictionary<string, IReadOnlyList<string>>(), "h.json")).Message);
}
