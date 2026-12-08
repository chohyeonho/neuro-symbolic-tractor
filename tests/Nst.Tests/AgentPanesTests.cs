using Xunit;

namespace Nst.Tests;

/// <summary>nst up opens the agents' session: a producer tab and a consumer tab, each running the agent program whole.</summary>
public sealed class AgentPanesTests(InstalledHerdr installed) : IDisposable, IClassFixture<InstalledHerdr>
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
    static bool OnPath(string name) =>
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
    public void Opens_only_a_producer_tab_running_the_program_with_every_argument_whole()
    {
        Assert.SkipUnless(OnPath("git"), "this host has no git on PATH");
        var herdr = installed.Herdr;
        // git prints "nst.probe a b" only when "nst.probe=a b" arrived as one argument; the typed line never holds those words.
        string[] said = ["nst.probe a b", "nst.quote it’s ‘a‚ ‛b'", @"nst.shell $HOME `x` a\b"];
        var up = new AgentPanes(herdr).Up(["git", "-c", "nst.probe=a b", "-c", "nst.quote=it’s ‘a‚ ‛b'",
            "-c", @"nst.shell=$HOME `x` a\b", "config", "--get-regexp", "nst"], root);
        try
        {
            Wait.Until(() => said.All(herdr.Read(up.Session, up.Producer).Contains), Settings.Positive("HerdrTimeoutMs"), 200);
            var shown = herdr.Read(up.Session, up.Producer);
            Assert.All(said, s => Assert.Contains(s, shown));
            Assert.Equal([AgentPanes.ProducerTab], herdr.Tabs(up.Session.Name).Select(t => t.Label));
        }
        finally { herdr.Close(up.Session); }
    }

    [Fact]
    public void A_consumer_tab_opens_in_the_folder_the_producer_names()
    {
        var herdr = installed.Herdr;
        var work = Directory.CreateDirectory(Temp()).FullName;
        var up = new AgentPanes(herdr).Up(["git", "--version"], root);
        try
        {
            var (_, folder) = new AgentPanes(herdr).Consumer(["git", "--version"], up.Session.Name, work, "consumer-a");
            Assert.Equal(Path.TrimEndingDirectorySeparator(work), folder, ignoreCase: OperatingSystem.IsWindows());
            Assert.Equal([AgentPanes.ProducerTab, "consumer-a"], herdr.Tabs(up.Session.Name).Select(t => t.Label));
        }
        finally { herdr.Close(up.Session); }
    }

    [Fact]
    public void Refuses_a_consumer_tab_in_a_missing_folder_or_under_a_taken_label()
    {
        var herdr = installed.Herdr;
        var up = new AgentPanes(herdr).Up(["git", "--version"], root);
        try
        {
            var panes = new AgentPanes(herdr);
            Assert.Contains("is not a folder", Assert.Throws<InvalidOperationException>(() => panes.Consumer(["git"], up.Session.Name, Temp(), "consumer")).Message);
            Assert.Contains("the producer tab's label", Assert.Throws<InvalidOperationException>(() => panes.Consumer(["git"], up.Session.Name, root, AgentPanes.ProducerTab)).Message);
            Assert.Equal([AgentPanes.ProducerTab], herdr.Tabs(up.Session.Name).Select(t => t.Label));
        }
        finally { herdr.Close(up.Session); }
    }

    [Fact]
    public void A_consumer_tab_whose_shell_stands_elsewhere_is_closed_and_a_control_character_opens_none()
    {
        var (dir, work) = (Temp(), Directory.CreateDirectory(Temp()).FullName);
        // The pane's shell reports root as its folder, as a profile that changes folder would leave it.
        var herdr = HerdrTests.Fake(dir, new()
        {
            ["session list"] = ["{\"sessions\":[{\"name\":\"s\",\"running\":true}]}"],
            ["tab list"] = ["{\"result\":{\"tabs\":[{\"tab_id\":\"w1:t1\",\"label\":\"producer\",\"workspace_id\":\"w1\"}]}}"],
            ["tab create"] = ["{\"result\":{\"root_pane\":{\"tab_id\":\"w1:t2\",\"pane_id\":\"w1:p2\"}}}"],
            ["pane process-info"] = [$"{{\"result\":{{\"process_info\":{{\"shell_pid\":7,\"foreground_processes\":[{{\"pid\":7,\"argv0\":\"bash\",\"cwd\":{System.Text.Json.JsonSerializer.Serialize(root)}}}]}}}}}}"],
        });
        string[] Calls() => File.Exists(Path.Combine(dir, "calls.txt")) ? File.ReadAllLines(Path.Combine(dir, "calls.txt")).Select(l => l.Trim()).ToArray() : [];
        var panes = new AgentPanes(herdr);

        Assert.Contains("control character", Assert.Throws<InvalidOperationException>(() => panes.Consumer(["git", "a\nb"], "s", work, "consumer")).Message);
        Assert.DoesNotContain("tab create", Calls());
        Assert.Contains($"not {work}", Assert.Throws<InvalidOperationException>(() => panes.Consumer(["git"], "s", work, "consumer")).Message);
        Assert.Contains("tab close", Calls());
        Assert.DoesNotContain("pane run", Calls());
    }

    [Theory]
    [InlineData("a\u0007b")]
    [InlineData("-x")]
    [InlineData("")]
    public void Refuses_a_consumer_label_with_a_control_character_a_leading_dash_or_nothing_before_any_tab_opens(string label)
    {
        var dir = Temp();
        var herdr = HerdrTests.Fake(dir, new() { ["session list"] = ["{\"sessions\":[{\"name\":\"s\",\"running\":true}]}"] });
        Assert.Contains("tab label", Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Consumer(["git"], "s", root, label)).Message);
        Assert.False(File.Exists(Path.Combine(dir, "calls.txt")));
    }

    [Fact]
    public void Refuses_a_consumer_label_whose_json_reply_could_outgrow_the_output_cap()
    {
        var dir = Temp();
        var herdr = HerdrTests.Fake(dir, new() { ["session list"] = ["{\"sessions\":[{\"name\":\"s\",\"running\":true}]}"] });
        Assert.Contains("tab label", Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Consumer(["git"], "s", root, new string('é', AgentPanes.LabelMax + 1))).Message);
        Assert.False(File.Exists(Path.Combine(dir, "calls.txt")));
    }

    [Fact]
    public void Herdr_refuses_a_tab_label_it_would_read_as_an_option() =>
        Assert.Contains("dash", Assert.Throws<InvalidOperationException>(() => HerdrTests.Fake(Temp(), new()).NewTab(new("s", "", "", "w1"), "--help", root)).Message);

    [Fact]
    public void Names_why_no_consumer_tab_opens_in_a_session_that_lists_no_tab()
    {
        var herdr = HerdrTests.Fake(Temp(), new()
        {
            ["session list"] = ["{\"sessions\":[{\"name\":\"s\",\"running\":true}]}"],
            ["tab list"] = ["{\"result\":{\"tabs\":[]}}"],
        });
        Assert.Contains("no tab to open one beside", Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Consumer(["git"], "s", root, "consumer")).Message);
    }

    [Fact]
    public void A_tab_create_that_fails_after_herdr_made_the_tab_closes_it_by_its_label()
    {
        var dir = Temp();
        var herdr = HerdrTests.Fake(dir, new()
        {
            ["session list"] = ["{\"sessions\":[{\"name\":\"s\",\"running\":true}]}"],
            ["tab list"] = ["{\"result\":{\"tabs\":[{\"tab_id\":\"w1:t1\",\"label\":\"producer\",\"workspace_id\":\"w1\"}]}}",
                "{\"result\":{\"tabs\":[{\"tab_id\":\"w1:t1\",\"label\":\"producer\",\"workspace_id\":\"w1\"},{\"tab_id\":\"w1:t2\",\"label\":\"consumer\",\"workspace_id\":\"w1\"}]}}"],
            ["tab create"] = ["{\"error\":\"timed out\"}"],
        });
        Assert.Contains("timed out", Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Consumer(["git"], "s", root, "consumer")).Message);
        Assert.Contains("tab close", File.ReadAllLines(Path.Combine(dir, "calls.txt")).Select(l => l.Trim()));
    }

    [Fact]
    public void Up_closes_the_session_when_the_producers_shell_stands_elsewhere()
    {
        var (dir, work) = (Temp(), Directory.CreateDirectory(Temp()).FullName);
        var herdr = HerdrTests.Fake(dir, new()
        {
            ["session list"] = ["{\"sessions\":[]}", $"{{\"sessions\":[{{\"name\":\"{AgentPanes.SessionName(work)}\",\"running\":true}}]}}"],
            ["workspace create"] = ["{\"result\":{\"root_pane\":{\"pane_id\":\"w1:p1\",\"tab_id\":\"w1:t1\",\"workspace_id\":\"w1\"}}}"],
            ["tab rename"] = ["{\"result\":{\"tab\":{}}}"],
            ["pane process-info"] = [$"{{\"result\":{{\"process_info\":{{\"shell_pid\":7,\"foreground_processes\":[{{\"pid\":7,\"argv0\":\"bash\",\"cwd\":{System.Text.Json.JsonSerializer.Serialize(root)}}}]}}}}}}"],
        });
        Assert.Contains($"not {work}", Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Up(["git"], work)).Message);
        var calls = File.ReadAllLines(Path.Combine(dir, "calls.txt")).Select(l => l.Trim()).ToArray();
        Assert.Contains("session stop", calls);
        Assert.DoesNotContain("pane run", calls);
    }

    [Fact]
    public void Two_consumer_calls_under_one_label_open_one_tab()
    {
        var herdr = installed.Herdr;
        var up = new AgentPanes(herdr).Up(["git", "--version"], root);
        try
        {
            var calls = Enumerable.Range(0, 2).Select(_ => Task.Run(() => new AgentPanes(herdr).Consumer(["git", "--version"], up.Session.Name, root, "twin"))).ToArray();
            Assert.Single(calls, c => { try { c.Wait(TestContext.Current.CancellationToken); return true; } catch (AggregateException) { return false; } });
            Assert.Equal([AgentPanes.ProducerTab, "twin"], herdr.Tabs(up.Session.Name).Select(t => t.Label));
        }
        finally { herdr.Close(up.Session); }
    }

    [Fact]
    public void A_consumer_call_waits_on_the_machine_wide_lock_of_its_session()
    {
        var (dir, name) = (Temp(), "nst-test-" + Guid.NewGuid().ToString("N")[..12]);
        var herdr = HerdrTests.Fake(dir, new() { ["session list"] = [$"{{\"sessions\":[{{\"name\":\"{name}\",\"running\":false}}]}}"] });
        Task call;
        using (var other = new Mutex(true, @"Global\" + name))
        {
            call = Task.Run(() => new AgentPanes(herdr).Consumer(["git"], name, root, "consumer"), TestContext.Current.CancellationToken);
            Assert.False(call.Wait(1000, TestContext.Current.CancellationToken), "the call ran while another login held the session's lock");
            Assert.False(File.Exists(Path.Combine(dir, "calls.txt")));
            other.ReleaseMutex();
        }
        Assert.Contains("not running", Assert.Throws<AggregateException>(() => call.Wait(TestContext.Current.CancellationToken)).InnerException!.Message);
    }

    [Fact]
    public void Up_names_the_session_it_could_not_stop_after_the_producer_could_not_start()
    {
        var (dir, work) = (Temp(), Directory.CreateDirectory(Temp()).FullName);
        var name = AgentPanes.SessionName(work);
        var herdr = HerdrTests.Fake(dir, new()
        {
            ["session list"] = ["{\"sessions\":[]}", $"{{\"sessions\":[{{\"name\":\"{name}\",\"running\":true}}]}}"],
            ["workspace create"] = ["{\"result\":{\"root_pane\":{\"pane_id\":\"w1:p1\",\"tab_id\":\"w1:t1\",\"workspace_id\":\"w1\"}}}"],
            ["tab rename"] = ["{\"result\":{\"tab\":{}}}"],
            ["pane process-info"] = [$"{{\"result\":{{\"process_info\":{{\"shell_pid\":7,\"foreground_processes\":[{{\"pid\":7,\"argv0\":\"bash\",\"cwd\":{System.Text.Json.JsonSerializer.Serialize(root)}}}]}}}}}}"],
            ["session stop"] = ["{\"error\":\"timed out\"}"],
        });
        var thrown = Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Up(["git"], work)).Message;
        Assert.Contains($"not {work}", thrown);
        Assert.Contains($"{name} may still be running", thrown);
    }

    /// <summary>A pane process-info answer for a shell argv0 standing in folder.</summary>
    static string ShellIn(string argv0, string folder) =>
        $"{{\"result\":{{\"process_info\":{{\"shell_pid\":7,\"foreground_processes\":[{{\"pid\":7,\"argv0\":\"{argv0}\",\"cwd\":{System.Text.Json.JsonSerializer.Serialize(folder)}}}]}}}}}}";

    [Fact]
    public void Up_names_the_session_it_could_not_stop_within_the_reason_cap_when_a_long_argument_was_refused()
    {
        var (dir, work) = (Temp(), Directory.CreateDirectory(Temp()).FullName);
        var name = AgentPanes.SessionName(work);
        var herdr = HerdrTests.Fake(dir, new()
        {
            ["session list"] = ["{\"sessions\":[]}", $"{{\"sessions\":[{{\"name\":\"{name}\",\"running\":true}}]}}"],
            ["workspace create"] = ["{\"result\":{\"root_pane\":{\"pane_id\":\"w1:p1\",\"tab_id\":\"w1:t1\",\"workspace_id\":\"w1\"}}}"],
            ["tab rename"] = ["{\"result\":{\"tab\":{}}}"],
            ["pane process-info"] = [ShellIn("powershell", work)],
            ["session stop"] = ["{\"error\":\"timed out\"}"],
        });
        var shown = HerdrTests.Shown(Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Up(["agent", new string('x', 600) + "\""], work)).Message);
        Assert.Contains($"{name} may still be running", shown);
        Assert.Contains($"{herdr.Exe} --session {name} session stop {name}", shown);
        Assert.Contains("would not pass AgentProgram element 1 unchanged", shown);
    }

    [Fact]
    public void A_consumer_tab_left_open_is_named_within_the_reason_cap_when_a_long_argument_was_refused()
    {
        var (dir, work) = (Temp(), Directory.CreateDirectory(Temp()).FullName);
        var herdr = HerdrTests.Fake(dir, new()
        {
            ["session list"] = ["{\"sessions\":[{\"name\":\"s\",\"running\":true}]}"],
            ["tab list"] = ["{\"result\":{\"tabs\":[{\"tab_id\":\"w1:t1\",\"label\":\"producer\",\"workspace_id\":\"w1\"}]}}"],
            ["tab create"] = ["{\"result\":{\"root_pane\":{\"tab_id\":\"w1:t2\",\"pane_id\":\"w1:p2\"}}}"],
            ["pane process-info"] = [ShellIn("powershell", work)],
            ["tab close"] = ["{\"error\":\"timed out\"}"],
        });
        var shown = HerdrTests.Shown(Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Consumer(["agent", new string('x', 600) + "\""], "s", work, "consumer")).Message);
        Assert.Contains("tab labeled consumer may still be open", shown);
        Assert.Contains($"{herdr.Exe} --session s tab close", shown);
        Assert.Contains("would not pass AgentProgram element 1 unchanged", shown);
    }

    [Fact]
    public void Names_why_a_long_argument_or_folder_is_refused_within_the_reason_cap()
    {
        var x = new string('x', 600);
        Assert.Contains("a double quote", HerdrTests.Shown(Assert.Throws<InvalidOperationException>(() => AgentPanes.Line("powershell", ["agent", x + "\""])).Message));
        Assert.Contains("batch file", HerdrTests.Shown(Assert.Throws<InvalidOperationException>(() => AgentPanes.Line("powershell", ["agent.cmd", x + "%"])).Message));
        Assert.Contains("in cmd, a double quote", HerdrTests.Shown(Assert.Throws<InvalidOperationException>(() => AgentPanes.Line("cmd", ["agent"], @"C:\" + x + "\"")).Message));
    }

    [Fact]
    public void A_consumer_tab_keeps_a_folder_and_label_outside_ascii()
    {
        var herdr = installed.Herdr;
        var work = Directory.CreateDirectory(Path.Combine(root, "café-ü")).FullName;
        var up = new AgentPanes(herdr).Up(["git", "--version"], root);
        try
        {
            var (_, folder) = new AgentPanes(herdr).Consumer(["git", "--version"], up.Session.Name, work, "café-ü");
            Assert.Equal(Path.TrimEndingDirectorySeparator(work), folder, ignoreCase: OperatingSystem.IsWindows());
            Assert.Equal([AgentPanes.ProducerTab, "café-ü"], herdr.Tabs(up.Session.Name).Select(t => t.Label));
        }
        finally { herdr.Close(up.Session); }
    }

    [Fact]
    public void The_machine_files_work_folder_wins_over_the_folder_nst_runs_in()
    {
        var work = Directory.CreateDirectory(Temp()).FullName;
        Assert.Equal(work, AgentPanes.WorkFolder(new Dictionary<string, IReadOnlyList<string>> { ["WorkFolder"] = [work] }, root));
        Assert.Equal(root, AgentPanes.WorkFolder(new Dictionary<string, IReadOnlyList<string>>(), root));
        Assert.Contains("relative", Assert.Throws<InvalidOperationException>(() => AgentPanes.WorkFolder(new Dictionary<string, IReadOnlyList<string>> { ["WorkFolder"] = ["work"] }, root)).Message);
    }

    [Fact]
    public void Up_without_a_terminal_opens_or_finds_the_session_and_prints_it_and_the_line_that_attaches_to_it_as_json()
    {
        var pinned = installed.Herdr;
        // nst reads the machine file and Herdr under the user's home, which USERPROFILE names on Windows and HOME elsewhere,
        // so a home of the test's own keeps the real one untouched.
        var (home, work) = (Directory.CreateDirectory(Temp()).FullName, Directory.CreateDirectory(Temp()).FullName);
        string Home(string setting) => Path.Combine(home, Settings.Value(setting).TrimStart('~', '/', '\\'));
        var name = AgentPanes.SessionName(work);
        // The pinned install, its stamp beside it, copied under that home, so nst runs it.
        var herdrHome = Directory.CreateDirectory(Path.Combine(Home("HerdrHome"), Settings.Value("HerdrVersion"))).FullName;
        var source = Path.GetDirectoryName(pinned.Exe)!;
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(herdrHome, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        var exe = Path.Combine(herdrHome, Path.GetFileName(pinned.Exe));
        var machine = Home("MachineFile");
        Directory.CreateDirectory(Path.GetDirectoryName(machine)!);
        File.WriteAllText(machine, new System.Text.Json.Nodes.JsonObject { ["AgentProgram"] = new System.Text.Json.Nodes.JsonArray("git", "--version"), ["WorkFolder"] = new System.Text.Json.Nodes.JsonArray(work), ["GuardArguments"] = new System.Text.Json.Nodes.JsonArray("--settings", "{hooks}") }.ToJsonString());

        System.Text.Json.Nodes.JsonNode Nst(params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "nst"), args)
                { WorkingDirectory = root, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["HOME"] = start.Environment["USERPROFILE"] = home;
            using var nst = System.Diagnostics.Process.Start(start)!;
            var (o, e) = (nst.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken), nst.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken));
            Assert.True(nst.WaitForExit(60000), $"nst {string.Join(' ', args)} did not exit");
            Assert.True(nst.ExitCode == 0, o.Result + e.Result);
            return System.Text.Json.Nodes.JsonNode.Parse(o.Result)!;
        }
        IEnumerable<string?> Attach(System.Text.Json.Nodes.JsonNode reply) => Assert.IsType<System.Text.Json.Nodes.JsonArray>(reply["attach"]).Select(a => (string?)a);
        try
        {
            // The folder's session is not running, so nst up opens it.
            var opened = Nst("up");
            Assert.Equal(name, (string?)opened["session"]);
            Assert.True((bool)opened["opened"]!);
            Assert.Equal([exe, "session", "attach", name], Attach(opened));
            Assert.True(pinned.Running(name));
            // Now it runs, so a second nst up finds it.
            var found = Nst("up");
            Assert.Equal(name, (string?)found["session"]);
            Assert.False((bool)found["opened"]!);
            Assert.Equal([exe, "session", "attach", name], Attach(found));
            // nst consumer, which reads the same machine file, opens its tab in that session.
            var consumer = Nst("consumer", work, "worker");
            Assert.Equal(name, (string?)consumer["session"]);
            Assert.Equal("worker", (string?)consumer["tab"]);
            Assert.Equal(work, (string?)consumer["folder"], ignoreCase: OperatingSystem.IsWindows());
            Assert.Equal([AgentPanes.ProducerTab, AgentPanes.ChatTab, "worker"], pinned.Tabs(name).Select(t => t.Label));
        }
        finally { if (pinned.Running(name)) pinned.Close(new(name, "")); }
    }

    [Fact]
    public void Names_the_session_by_the_folder_path_so_each_folder_has_its_own()
    {
        var (a, b) = (Directory.CreateDirectory(Path.Combine(root, "a")).FullName, Directory.CreateDirectory(Path.Combine(root, "b")).FullName);
        Assert.NotEqual(AgentPanes.SessionName(a), AgentPanes.SessionName(b));
        Assert.NotEqual(AgentPanes.SessionName(a), AgentPanes.SessionName(root));
        // The same folder written another way is the same session.
        Assert.Equal(AgentPanes.SessionName(a), AgentPanes.SessionName(a + Path.DirectorySeparatorChar));
        Assert.Equal(AgentPanes.SessionName(a), AgentPanes.SessionName(Path.Combine(b, "..", "a")));
        if (OperatingSystem.IsWindows()) Assert.Equal(AgentPanes.SessionName(a), AgentPanes.SessionName(a.ToUpperInvariant()));
        Assert.Matches("^nst-[0-9a-f]{12}$", AgentPanes.SessionName(a));
    }

    [Fact]
    public void A_second_up_in_the_same_folder_finds_its_running_session_instead_of_opening_another()
    {
        var panes = new AgentPanes(installed.Herdr);
        var (name, opened) = panes.Reuse(["git", "--version"], root);
        try
        {
            Assert.NotNull(opened);
            Assert.Equal((name, null), panes.Reuse(["git", "--version"], Path.Combine(root, ".")));
        }
        finally { installed.Herdr.Close(opened!.Session); }
    }

    [Fact]
    public void Up_reopens_the_producer_tab_in_its_running_session_when_the_owner_closed_it()
    {
        var (herdr, panes) = (installed.Herdr, new AgentPanes(installed.Herdr));
        var (name, opened) = panes.Reuse(["git", "--version"], root);
        try
        {
            panes.Consumer(["git", "--version"], name, root, "consumer-a");
            herdr.CloseTab(opened!.Session, opened.Session.Tab);
            var (again, reopened) = panes.Reuse(["git", "--version"], root);
            Assert.Equal(name, again);
            Assert.NotNull(reopened);
            Assert.Equal(["consumer-a", AgentPanes.ProducerTab], herdr.Tabs(name).Select(t => t.Label));
            Assert.Contains(herdr.Tabs(name), t => t.Label == AgentPanes.ProducerTab && t.Tab == reopened.Session.Tab);
            Assert.Equal((name, null), panes.Reuse(["git", "--version"], root));
        }
        finally { herdr.Close(opened!.Session); }
    }

    [Fact]
    public void Up_reopens_the_producer_tab_in_its_running_session_when_the_owner_closed_every_tab()
    {
        var (herdr, panes) = (installed.Herdr, new AgentPanes(installed.Herdr));
        var (name, opened) = panes.Reuse(["git", "--version"], root);
        try
        {
            herdr.CloseTab(opened!.Session, opened.Session.Tab);
            Assert.Empty(herdr.Tabs(name));
            var (_, reopened) = panes.Reuse(["git", "--version"], root);
            Assert.NotNull(reopened);
            Assert.Equal([AgentPanes.ProducerTab], herdr.Tabs(name).Select(t => t.Label));
            Assert.Contains("git version", Wait.Until(() => herdr.Read(reopened.Session, reopened.Producer).Contains("git version"), Settings.Positive("HerdrTimeoutMs"), 200)
                ? herdr.Read(reopened.Session, reopened.Producer) : "");
        }
        finally { herdr.Close(opened!.Session); }
    }

    [Fact]
    public void Up_closes_the_producer_tab_it_reopened_when_its_shell_stands_elsewhere()
    {
        var (dir, work) = (Temp(), Directory.CreateDirectory(Temp()).FullName);
        var herdr = HerdrTests.Fake(dir, new()
        {
            ["session list"] = [$"{{\"sessions\":[{{\"name\":\"{AgentPanes.SessionName(work)}\",\"running\":true}}]}}"],
            ["tab list"] = ["{\"result\":{\"tabs\":[{\"tab_id\":\"w1:t2\",\"label\":\"consumer\",\"workspace_id\":\"w1\"}]}}"],
            ["tab create"] = ["{\"result\":{\"root_pane\":{\"tab_id\":\"w1:t3\",\"pane_id\":\"w1:p3\"}}}"],
            ["pane process-info"] = [$"{{\"result\":{{\"process_info\":{{\"shell_pid\":7,\"foreground_processes\":[{{\"pid\":7,\"argv0\":\"bash\",\"cwd\":{System.Text.Json.JsonSerializer.Serialize(root)}}}]}}}}}}"],
        });
        Assert.Contains($"not {work}", Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Reuse(["git"], work)).Message);
        var calls = File.ReadAllLines(Path.Combine(dir, "calls.txt")).Select(l => l.Trim()).ToArray();
        Assert.Contains("tab create", calls);
        Assert.Contains("tab close", calls);
        Assert.DoesNotContain("pane run", calls);
        Assert.DoesNotContain("session stop", calls);
    }

    [Fact]
    public void Refuses_a_consumer_tab_labeled_as_the_producer_even_after_the_producer_tab_closed()
    {
        // A consumer under the producer's label would pass, at the next nst up, for the producer tab.
        var dir = Temp();
        var herdr = HerdrTests.Fake(dir, new()
        {
            ["session list"] = ["{\"sessions\":[{\"name\":\"s\",\"running\":true}]}"],
            ["tab list"] = ["{\"result\":{\"tabs\":[{\"tab_id\":\"w1:t2\",\"label\":\"consumer\",\"workspace_id\":\"w1\"}]}}"],
        });
        Assert.Contains(AgentPanes.ProducerTab, Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Consumer(["git"], "s", root, AgentPanes.ProducerTab)).Message);
        Assert.DoesNotContain("tab create", File.Exists(Path.Combine(dir, "calls.txt")) ? File.ReadAllLines(Path.Combine(dir, "calls.txt")).Select(l => l.Trim()) : []);
    }
}
