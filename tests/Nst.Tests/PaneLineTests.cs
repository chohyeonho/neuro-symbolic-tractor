using Xunit;

namespace Nst.Tests;

/// <summary>The line nst types into a pane runs the agent program with every argument whole, in the folder named, or nst refuses it.</summary>
public sealed class PaneLineTests : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => HerdrTests.Delete(root);

    string Temp() => Path.Combine(root, Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("powershell", "")]
    [InlineData("powershell", "say \"hi\"")]
    [InlineData("pwsh", "C:\\a b\\")]
    [InlineData("cmd", "%PATH%")]
    [InlineData("nu", "status")]
    [InlineData("bash", "a\nexit")]
    [InlineData("sh", "a\rb")]
    [InlineData("pwsh", "a\tb")]
    [InlineData("fish", "\u001b[2J")]
    [InlineData("zsh", "a\u0007")]
    [InlineData("cmd", "wow!")]
    [InlineData("powershell", "--%")]
    [InlineData("powershell", "left%PATH%right", "agent.cmd")]
    [InlineData("pwsh", "50%", @"C:\tools\agent.BAT")]
    public void Refuses_an_agent_argument_the_pane_shell_would_not_pass_unchanged(string shell, string argument, string launcher = "git") =>
        Assert.Throws<InvalidOperationException>(() => AgentPanes.Line(shell, [launcher, argument]));

    [Fact]
    public void Refuses_a_cmd_line_longer_than_cmd_runs()
    {
        Assert.Contains("8191", Assert.Throws<InvalidOperationException>(() => AgentPanes.Line("cmd", ["git", new string('a', 8500)])).Message);
        Assert.Equal(8191, AgentPanes.Line("cmd", ["git", new string('a', 8191 - "\"git\" \"\"".Length)]).Length);
    }

    [Fact]
    public void Refuses_a_percent_sign_for_a_batch_launcher_named_by_a_path_without_its_extension()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows finds a batch file by PATHEXT");
        var dir = Directory.CreateDirectory(Temp()).FullName;
        File.WriteAllText(Path.Combine(dir, "agent.cmd"), "@echo %1\r\n");
        Assert.Throws<InvalidOperationException>(() => AgentPanes.Line("powershell", [@".\agent", "50%"], dir));
        Assert.Throws<InvalidOperationException>(() => AgentPanes.Line("powershell", [Path.Combine(dir, "agent"), "50%"]));
    }

    [Fact]
    public void Refuses_every_character_cmd_reads_in_a_batch_launchers_arguments()
    {
        foreach (var a in new[] { "reg^istry", "a&b", "a|b", "a<b", "a>b", "wow!" })
            Assert.Contains("batch file", Assert.Throws<InvalidOperationException>(() => AgentPanes.Line("powershell", ["npm.cmd", "config", "get", a])).Message);
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("sh")]
    public void Refuses_every_character_cmd_reads_in_a_batch_launchers_arguments_in_git_bash_too(string shell)
    {
        // Git Bash starts a .cmd it is named through cmd as well, so the POSIX quotes do not keep cmd from reading these.
        foreach (var a in new[] { "50%", "x^y", "a&echo_INJECTED", "a|b", "a<b", "a>b", "wow!" })
            Assert.Contains("batch file", Assert.Throws<InvalidOperationException>(() => AgentPanes.Line(shell, [@"C:\Users\me\AppData\Roaming\npm\agent.cmd", a])).Message);
    }

    [Fact]
    public void Passes_a_percent_sign_to_a_launcher_that_is_no_batch_file() =>
        Assert.Equal("& 'agent.exe' '50%'", AgentPanes.Line("powershell", ["agent.exe", "50%"]));

    [Fact]
    public void Quotes_every_hard_argument_for_fish_with_its_own_escapes() =>
        Assert.Equal(@"'git' 'it\'s' 'a\\b' '$HOME' '`date`' 'it’s ‘a‚ ‛b' 'x!y' '/opt/x' 'a b'", AgentPanes.Line("fish", ["git", .. Hard]));

    [Fact]
    public void Doubles_every_single_quote_powershell_reads_including_the_typographic_ones() =>
        Assert.Equal("& 'git' 'it’’s ‘‘a‚‚ ‛‛b'''", AgentPanes.Line("powershell", ["git", "it’s ‘a‚ ‛b'"]));

    [Fact]
    public void Leaves_a_switch_unquoted_so_a_powershell_script_binds_it()
    {
        Assert.Equal("& 'agent.ps1' -Probe -Verbose -x:'1'",AgentPanes.Line("powershell", ["agent.ps1", "-Probe", "-Verbose", "-x:1"]));
        Assert.SkipUnless(OperatingSystem.IsWindows(), "this host has no Windows PowerShell");
        var dir = Directory.CreateDirectory(Temp()).FullName;
        var (agent, said) = (Path.Combine(dir, "agent.ps1"), Path.Combine(dir, "said.txt"));
        File.WriteAllText(agent, $"[CmdletBinding()] param([switch]$Probe)\r\nSet-Content -LiteralPath '{said}' -Value \"probe=$Probe verbose=$($VerbosePreference -eq 'Continue')\"\r\n");
        var script = Path.Combine(dir, "probe.ps1");
        File.WriteAllText(script, AgentPanes.Line("powershell", [agent, "-Probe", "-Verbose"]) + "\r\n", new System.Text.UTF8Encoding(true));
        var run = Runner("powershell", script)!;
        var (code, o, e) = Proc.Run(run[0], run[1..], dir, 60000);
        Assert.True(code == 0, o + e);
        Assert.Equal("probe=True verbose=True", File.ReadAllText(said).Trim());
    }

    [Fact]
    public void Leaves_a_parameter_name_unquoted_before_its_quoted_value_so_a_powershell_script_binds_it()
    {
        // PowerShell reads an en, em or horizontal-bar dash as a dash and a letter outside ASCII as part of a name;
        // -x.y and -1:2 are no parameter, so they stay one quoted string.
        Assert.Equal("& 'agent.ps1' -Mode:'fast' --long:'a b' -Empty:'' –Dash:'x' -Modé:'it''s' '-x.y' '-1:2'",
            AgentPanes.Line("powershell", ["agent.ps1", "-Mode:fast", "--long:a b", "-Empty:", "–Dash:x", "-Modé:it's", "-x.y", "-1:2"]));
        Assert.SkipUnless(OperatingSystem.IsWindows() && OnPath("git"), "this host has no Windows PowerShell or git");
        var dir = Directory.CreateDirectory(Temp()).FullName;
        var (agent, said, native) = (Path.Combine(dir, "agent.ps1"), Path.Combine(dir, "said.txt"), Path.Combine(dir, "native.txt"));
        File.WriteAllText(agent, "param([string]$Mode, [string]$Dash, [string]$Modé, [string]$Empty = 'unset', [switch]$Probe)\r\n"
            + $"Set-Content -Encoding UTF8 -LiteralPath '{said}' -Value \"mode=[$Mode] dash=[$Dash] modé=[$Modé] empty=[$Empty] probe=$Probe rest=[$($args -join '|')]\"\r\n",
            new System.Text.UTF8Encoding(true));
        string[] passed = ["-Mode:fast mode", "–Dash:x", "-Modé:it's ‘q’", "-Empty:", "–Probe", "-x.y"];
        var script = Path.Combine(dir, "probe.ps1");
        // A program that is no PowerShell command gets every element as written; git prints them back quoted.
        File.WriteAllText(script, AgentPanes.Line("powershell", [agent, .. passed]) + "\r\n"
            + "[Console]::OutputEncoding = [Text.Encoding]::UTF8\r\n"
            + AgentPanes.Line("powershell", ["git", "rev-parse", "--sq-quote", .. passed]) + $" | Set-Content -Encoding UTF8 -LiteralPath '{native}'\r\n",
            new System.Text.UTF8Encoding(true));
        var run = Runner("powershell", script)!;
        var (code, o, e) = Proc.Run(run[0], run[1..], dir, 60000);
        Assert.True(code == 0, o + e);
        Assert.Equal("mode=[fast mode] dash=[x] modé=[it's ‘q’] empty=[] probe=True rest=[-x.y]", File.ReadAllText(said).Trim());
        Assert.Equal(" '-Mode:fast mode' '–Dash:x' '-Modé:it'\\''s ‘q’' '-Empty:' '–Probe' '-x.y'", File.ReadAllText(native).TrimEnd('\r', '\n'));
    }

    [Fact]
    public void Tells_git_bash_and_msys2_to_leave_path_like_arguments_alone() =>
        Assert.Equal(AgentPanes.NoPathConversion + "git '--prefix=/opt'", AgentPanes.Line("bash", ["git", "--prefix=/opt"]));

    /// <summary>Elements each shell gets wrong when quoted wrong: quotes of every kind, backslash, $, backtick, ! and a POSIX path.</summary>
    static readonly string[] Hard = ["it's", "a\\b", "$HOME", "`date`", "it’s ‘a‚ ‛b", "x!y", "/opt/x", "a b"];

    /// <summary>How this host runs a script in shell, or null when it has no such shell.</summary>
    static string[]? Runner(string shell, string script)
    {
        var gitBash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe");
        return shell switch
        {
            "powershell" when OperatingSystem.IsWindows() => ["powershell", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script],
            "cmd" when OperatingSystem.IsWindows() => ["cmd", "/d", "/c", script],
            "bash" when OperatingSystem.IsWindows() => File.Exists(gitBash) ? [gitBash, script] : null,
            "bash" => File.Exists("/bin/bash") ? ["/bin/bash", script] : null,
            "sh" when !OperatingSystem.IsWindows() => File.Exists("/bin/sh") ? ["/bin/sh", script] : null,
            "fish" or "zsh" => OnPath(shell) ? [shell, script] : null,
            _ => null,
        };
    }

    /// <summary>Whether a program of this name is in a folder on PATH.</summary>
    internal static bool OnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(d => File.Exists(Path.Combine(d, name)) || File.Exists(Path.Combine(d, name + ".exe")));

    /// <summary>A git config value as raw UTF-8, whatever the console's code page.</summary>
    static string ConfigValue(string file, string key)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git", ["config", "--file", file, "--get", key])
            { RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        using var git = System.Diagnostics.Process.Start(start)!;
        var value = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        return value.TrimEnd('\n', '\r');
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("cmd")]
    [InlineData("bash")]
    [InlineData("sh")]
    [InlineData("fish")]
    [InlineData("zsh")]
    public void Passes_every_hard_argument_whole_through_each_shell_on_this_host(string shell)
    {
        Assert.SkipUnless(OnPath("git"), "this host has no git on PATH");
        var dir = Temp();
        Directory.CreateDirectory(dir);
        var cfg = Path.Combine(dir, "probe.cfg");
        // cmd refuses ! (delayed expansion may be on), so it gets every other element.
        var values = Hard.Where(v => shell != "cmd" || !v.Contains('!')).ToList();
        var lines = values.Select((v, i) => AgentPanes.Line(shell, ["git", "config", "--file", cfg, $"nst.v{i}", v])).ToList();
        // The line moves to the folder itself, so the program starts there whatever folder the shell stood in.
        var folder = Directory.CreateDirectory(Path.Combine(dir, "it's [a] b $HOME")).FullName;
        lines.Add(AgentPanes.Line(shell, ["git", "init", "-q", "moved"], folder));
        var script = Path.Combine(dir, shell switch { "powershell" => "probe.ps1", "cmd" => "probe.cmd", "fish" => "probe.fish", _ => "probe.sh" });
        if (shell == "cmd") lines.Insert(0, "@chcp 65001 >nul");
        File.WriteAllText(script, string.Join(shell is "powershell" or "cmd" ? "\r\n" : "\n", lines) + "\n", new System.Text.UTF8Encoding(shell == "powershell"));
        Assert.SkipWhen(Runner(shell, script) is null, $"this host has no {shell}");
        var run = Runner(shell, script)!;
        var (code, o, e) = Proc.Run(run[0], run[1..], dir, 60000);
        Assert.True(code == 0, o + e);
        for (var i = 0; i < values.Count; i++) Assert.Equal(values[i], ConfigValue(cfg, $"nst.v{i}"));
        Assert.True(Directory.Exists(Path.Combine(folder, "moved")), $"git init ran outside {folder}");
    }

    [Fact]
    public void Runs_an_agent_program_git_bash_knows_as_an_alias()
    {
        // An install that puts the agent behind an alias in .bashrc, such as alias agent=~/.agent/local/agent, runs it in a
        // Git Bash pane only when the name stands unquoted; PowerShell's & resolves an alias even quoted.
        const string shell = "bash";
        var dir = Directory.CreateDirectory(Temp()).FullName;
        var cfg = Path.Combine(dir, "probe.cfg");
        var script = Path.Combine(dir, "probe.sh");
        // A pane's shell is interactive and expands aliases; a script's bash expands them only when told to.
        File.WriteAllText(script, "shopt -s expand_aliases 2>/dev/null\nalias nst-agent.v2=git\n"
            + AgentPanes.Line(shell, ["nst-agent.v2", "config", "--file", cfg, "nst.alias", "ran"]) + "\n");
        var run = OnPath("git") ? Runner(shell, script) : null;
        if (run is not null)
        {
            var (code, o, e) = Proc.Run(run[0], run[1..], dir, 60000);
            Assert.True(code == 0, o + e);
            Assert.Equal("ran", ConfigValue(cfg, "nst.alias"));
        }
        Assert.Equal(AgentPanes.NoPathConversion + "nst-agent.v2 '--x'", AgentPanes.Line(shell, ["nst-agent.v2", "--x"]));
        Assert.SkipWhen(run is null, $"this host has no {shell} or no git to run the line with");
    }

    [Fact]
    public void Starts_nothing_when_powershell_cannot_move_to_the_folder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && OnPath("git"), "this host has no Windows PowerShell or git");
        var dir = Directory.CreateDirectory(Temp()).FullName;
        var script = Path.Combine(dir, "probe.ps1");
        File.WriteAllText(script, AgentPanes.Line("powershell", ["git", "init", "-q", "moved"], Path.Combine(dir, "missing")) + "\r\n", new System.Text.UTF8Encoding(true));
        var run = Runner("powershell", script)!;
        Proc.Run(run[0], run[1..], dir, 60000);
        Assert.False(Directory.Exists(Path.Combine(dir, "moved")));
    }

    [Theory]
    [InlineData("cmd")]
    [InlineData("bash")]
    [InlineData("sh")]
    [InlineData("fish")]
    [InlineData("zsh")]
    public void Starts_nothing_when_the_shell_cannot_move_to_the_folder(string shell)
    {
        Assert.SkipUnless(OnPath("git"), "this host has no git on PATH");
        var dir = Directory.CreateDirectory(Temp()).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(dir, "there")).FullName;
        // The second line moves to a folder that exists, so a script the shell could not run at all fails the check on it.
        string[] lines =
        [
            AgentPanes.Line(shell, ["git", "init", "-q", "moved"], Path.Combine(dir, "missing")),
            AgentPanes.Line(shell, ["git", "init", "-q", "moved"], folder),
        ];
        var script = Path.Combine(dir, shell switch { "cmd" => "probe.cmd", "fish" => "probe.fish", _ => "probe.sh" });
        File.WriteAllText(script, string.Join(shell == "cmd" ? "\r\n" : "\n", lines) + "\n", new System.Text.UTF8Encoding(false));
        Assert.SkipWhen(Runner(shell, script) is null, $"this host has no {shell}");
        var run = Runner(shell, script)!;
        var (code, o, e) = Proc.Run(run[0], run[1..], dir, 60000);
        Assert.True(code == 0, o + e);
        Assert.True(Directory.Exists(Path.Combine(folder, "moved")), $"git init did not run in {folder}: {o}{e}");
        Assert.False(Directory.Exists(Path.Combine(dir, "moved")), "git init ran although the shell could not move to the folder");
    }

    [Fact]
    public void Names_why_a_long_argument_or_folder_is_refused_within_the_reason_cap()
    {
        var x = new string('x', 600);
        Assert.Contains("a double quote", HerdrTests.Shown(Assert.Throws<InvalidOperationException>(() => AgentPanes.Line("powershell", ["agent", x + "\""])).Message));
        Assert.Contains("batch file", HerdrTests.Shown(Assert.Throws<InvalidOperationException>(() => AgentPanes.Line("powershell", ["agent.cmd", x + "%"])).Message));
        Assert.Contains("in cmd, a double quote", HerdrTests.Shown(Assert.Throws<InvalidOperationException>(() => AgentPanes.Line("cmd", ["agent"], @"C:\" + x + "\"")).Message));
    }
}
