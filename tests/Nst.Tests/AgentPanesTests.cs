using Xunit;

namespace Nst.Tests;

/// <summary>The test classes that run the pinned Herdr share one install and run one after another.</summary>
[CollectionDefinition(nameof(PinnedHerdr))]
public sealed class PinnedHerdr : ICollectionFixture<InstalledHerdr>;

/// <summary>nst up opens or finds the folder's agents' session, its producer tab running the agent program whole.</summary>
[Collection(nameof(PinnedHerdr))]
public sealed class AgentPanesTests(InstalledHerdr installed) : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => HerdrTests.Delete(root);

    string Temp() => Path.Combine(root, Guid.NewGuid().ToString("N"));

    [Fact]
    public void Opens_only_a_producer_tab_running_the_program_with_every_argument_whole()
    {
        Assert.SkipUnless(PaneLineTests.OnPath("git"), "this host has no git on PATH");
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
    public void The_producer_link_runs_once_the_agent_the_producers_shell_started_wrote_its_session_record()
    {
        var herdr = installed.Herdr;
        var (sessions, transcripts) = (Directory.CreateDirectory(Temp()).FullName, Directory.CreateDirectory(Temp()).FullName);
        // A stand-in for the agent program: like the agent, it writes <its own pid>.json naming its session, and it tells
        // Herdr it is an agent, as the agent's Herdr integration does, so agent list shows its pane. Then it waits for a
        // stop file, at most a minute, so it holds no folder once the test ends.
        var script = Path.Combine(root, "agent.ps1");
        File.WriteAllText(script, """
            param($sessions)
            Set-Content -LiteralPath (Join-Path $sessions "$PID.json") -Value '{"sessionId":"s-1"}' -Encoding ascii
            & $env:HERDR_BIN_PATH pane report-agent --source nst-test --agent claude --state idle $env:HERDR_PANE_ID | Out-Null
            for ($n = 0; $n -lt 600 -and -not (Test-Path -LiteralPath (Join-Path $sessions 'stop'))) { Start-Sleep -Milliseconds 100; $n++ }
            """);
        var up = new AgentPanes(herdr).Up(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, sessions], root);
        try
        {
            // On Windows Herdr lists only the shell in the pane's foreground, and the agent is the shell's child.
            var producer = new HerdrAgent(herdr, up.Session.Name, AgentPanes.ProducerTab, new AgentFiles(sessions, transcripts));
            Assert.True(Wait.Until(producer.Running, Settings.Positive("HerdrTimeoutMs"), 200), "the producer link never saw the stand-in agent running");
        }
        finally
        {
            File.WriteAllText(Path.Combine(sessions, "stop"), "");
            herdr.Close(up.Session);
        }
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
    internal static string ShellIn(string argv0, string folder) =>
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
        var name = AgentPanes.SessionName(work);
        var exe = PinIn(pinned, home);
        var machine = InHome(home, "MachineFile");
        Directory.CreateDirectory(Path.GetDirectoryName(machine)!);
        File.WriteAllText(machine, new System.Text.Json.Nodes.JsonObject { ["AgentProgram"] = new System.Text.Json.Nodes.JsonArray("git", "--version"), ["WorkFolder"] = new System.Text.Json.Nodes.JsonArray(work), ["GuardArguments"] = new System.Text.Json.Nodes.JsonArray("--settings", "{hooks}") }.ToJsonString());

        System.Text.Json.Nodes.JsonNode Nst(params string[] args) => RunNst(home, root, args);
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
    public void Up_starts_the_producer_on_its_sessions_settings_which_register_the_recall_hook_once_however_often_it_runs() => UpRegistersTheRecallHookOnce(guardArguments: true);

    [Fact]
    public void Up_without_GuardArguments_in_the_machine_file_still_starts_the_producer_with_settings_holding_one_recall_hook() => UpRegistersTheRecallHookOnce(guardArguments: false);

    /// <summary>Real nst up with a stand-in producer, its machine file with GuardArguments ["--settings","{hooks}"] or, as on his machine, none.</summary>
    void UpRegistersTheRecallHookOnce(bool guardArguments)
    {
        var pinned = installed.Herdr;
        var (home, work) = (Directory.CreateDirectory(Temp()).FullName, Directory.CreateDirectory(Temp()).FullName);
        var name = AgentPanes.SessionName(work);
        PinIn(pinned, home);
        var machine = InHome(home, "MachineFile");
        Directory.CreateDirectory(Path.GetDirectoryName(machine)!);
        // A stand-in for the producer agent: it writes the arguments nst added to AgentProgram, one per line, whole, and exits.
        var (script, got) = (Path.Combine(root, "producer.ps1"), Path.Combine(root, "got.txt"));
        File.WriteAllText(script, "param($got)\nSet-Content -LiteralPath \"$got.part\" -Value ($args -join \"`n\") -Encoding ascii\nMove-Item -LiteralPath \"$got.part\" -Destination $got -Force\n");
        var machineJson = new System.Text.Json.Nodes.JsonObject
        {
            ["AgentProgram"] = new System.Text.Json.Nodes.JsonArray("powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, got),
            ["WorkFolder"] = new System.Text.Json.Nodes.JsonArray(work),
        };
        if (guardArguments) machineJson["GuardArguments"] = new System.Text.Json.Nodes.JsonArray("--settings", "{hooks}");
        File.WriteAllText(machine, machineJson.ToJsonString());
        // His own settings, outside the session, which nst up never writes.
        var own = Path.Combine(home, ".claude", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(own)!);
        const string ownText = """{"hooks":{"UserPromptSubmit":[{"hooks":[{"type":"command","command":"his"}]}]}}""";
        File.WriteAllText(own, ownText);
        var settings = Path.Combine(Path.GetDirectoryName(machine)!, name + ".producer-settings.json");

        int Recalls() => System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(settings))!["hooks"]!["UserPromptSubmit"]!.AsArray()
            .SelectMany(g => g!["hooks"]!.AsArray()).Count(h => (string?)h!["args"]!.AsArray()[^1] == "recall-hook");
        try
        {
            var opened = RunNst(home, root, "up");
            Assert.True((bool)opened["opened"]!);
            Assert.True(Wait.Until(() => File.Exists(got), Settings.Positive("HerdrTimeoutMs"), 200), "the stand-in producer never started");
            Assert.Equal(["--settings", settings], File.ReadAllLines(got));
            Assert.Equal(settings, (string?)opened["producerSettings"]);
            Assert.Equal(1, Recalls());
            var first = File.ReadAllText(settings);
            // Run again, and again after the owner closed the producer tab: still one recall hook, and his own settings unchanged.
            Assert.False((bool)RunNst(home, root, "up")["opened"]!);
            var producer = pinned.Tabs(name).Single(t => t.Label == AgentPanes.ProducerTab);
            pinned.CloseTab(new(name, "", "", producer.Workspace), producer.Tab);
            RunNst(home, root, "up");
            Assert.Equal(first, File.ReadAllText(settings));
            Assert.Equal(1, Recalls());
            Assert.Equal(ownText, File.ReadAllText(own));
        }
        finally { if (pinned.Running(name)) pinned.Close(new(name, "")); }
    }

    /// <summary>Where a setting's path under the user's home lands under home instead.</summary>
    internal static string InHome(string home, string setting) => Path.Combine(home, Settings.Value(setting).TrimStart('~', '/', '\\'));

    /// <summary>Copies the pinned install, its stamp beside it, under home, so nst run with that home runs it; returns its exe.</summary>
    internal static string PinIn(Herdr pinned, string home)
    {
        var herdrHome = Directory.CreateDirectory(Path.Combine(InHome(home, "HerdrHome"), Settings.Value("HerdrVersion"))).FullName;
        var source = Path.GetDirectoryName(pinned.Exe)!;
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(herdrHome, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        return Path.Combine(herdrHome, Path.GetFileName(pinned.Exe));
    }

    /// <summary>Runs the built nst with args, in cwd, under home, without a terminal, and returns the JSON it printed.</summary>
    internal static System.Text.Json.Nodes.JsonNode RunNst(string home, string cwd, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "nst"), args)
            { WorkingDirectory = cwd, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = home;
        using var nst = System.Diagnostics.Process.Start(start)!;
        var (o, e) = (nst.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken), nst.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken));
        Assert.True(nst.WaitForExit(60000), $"nst {string.Join(' ', args)} did not exit");
        Assert.True(nst.ExitCode == 0, o.Result + e.Result);
        return System.Text.Json.Nodes.JsonNode.Parse(o.Result)!;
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
}
