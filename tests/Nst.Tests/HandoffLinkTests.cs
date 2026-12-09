using Xunit;

namespace Nst.Tests;

/// <summary>The parts of the handoff the contract tests fake: its settings, nst order, the real consumer tabs and the loop nst chat runs.</summary>
public sealed class HandoffLinkTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void The_longest_task_fits_a_windows_command_line_even_with_every_character_quoted()
    {
        var limits = HandoffLimits.Configured();
        Assert.True(limits.ConsumerMax > 0 && limits.HandTries > 0 && limits.ResultMs > 0 && limits.DeliveryMs > 0);
        // A task travels in a herdr call as a chat message does: the exe's path, the session and pane, and the text.
        Assert.True(2 * limits.TaskMax + 1000 < 32767);
    }

    /// <summary>A Korean word, built from its code points, since this repository holds no Hangul.</summary>
    static readonly string Korean = new([(char)0xC548, (char)0xB155]);

    /// <summary>The folder nst order runs in; with no machine file it is the agents' work folder.</summary>
    string Cwd => Directory.CreateDirectory(Path.Combine(root, "work")).FullName;

    /// <summary>The order journal nst order writes for Cwd, under the home folder the test gives it.</summary>
    string Journal => Path.Combine(root, ".nst", AgentPanes.SessionName(Cwd) + ".orders.json");

    /// <summary>Runs nst order as a separate process with root as its home, so it never reads this machine's own file.</summary>
    (int Code, string Out) Order(params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "nst"), ["order", .. args])
            { WorkingDirectory = Cwd, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = root;
        using var nst = System.Diagnostics.Process.Start(start)!;
        nst.StandardInput.Close();
        var said = nst.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        nst.StandardError.ReadToEnd();
        Assert.True(nst.WaitForExit(60000));
        return (nst.ExitCode, said.Result.Replace("\r\n", "\n"));
    }

    [Fact]
    public void Nst_order_journals_the_order_beside_the_chat_journal_and_prints_its_id()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, Korean)).FullName;
        Assert.Equal((0, "{\"id\":1}\n"), Order(folder + Path.DirectorySeparatorChar, "fix the build " + Korean + "\r\nthen test"));
        Assert.Equal((0, "{\"id\":2}\n"), Order(root, "second"));
        var records = new OrderJournal(Journal).Records();
        Assert.Equal([(1L, folder, "fix the build " + Korean + "\nthen test"), (2, root, "second")], records.Select(r => (r.Id, r.Folder, r.Task)));
        Assert.All(records, r => Assert.Equal(OrderState.Queued, r.State));
    }

    [Theory]
    [InlineData("relative", "task", "is not a full path")]
    [InlineData("{root}/missing", "task", "does not exist")]
    [InlineData("{root}", " \n\t", "the task is blank")]
    [InlineData("{root}", "a\u001bb", "U+001B")]
    [InlineData("{root}", "{long}", "over the limit")]
    public void Nst_order_refuses_an_order_it_cannot_take_and_journals_nothing(string folder, string task, string why)
    {
        var (code, said) = Order(folder.Replace("{root}", root), task == "{long}" ? new string('x', HandoffLimits.Configured().TaskMax + 1) : task);
        Assert.Equal(1, code);
        Assert.StartsWith("nst: ", said);
        Assert.Contains(why, said);
        Assert.Contains("nothing was journaled", said);
        Assert.False(File.Exists(Journal));
    }

    const string Running = "{\"sessions\":[{\"name\":\"s\",\"running\":true}]}";

    const string ProducerOnly = "{\"result\":{\"tabs\":[{\"tab_id\":\"w1:t1\",\"label\":\"producer\",\"workspace_id\":\"w1\"}]}}";

    const string WithConsumer = "{\"result\":{\"tabs\":[{\"tab_id\":\"w1:t1\",\"label\":\"producer\",\"workspace_id\":\"w1\"},{\"tab_id\":\"w1:t2\",\"label\":\"consumer-1\",\"workspace_id\":\"w1\"}]}}";

    /// <summary>A fresh folder under root.</summary>
    string Fresh(string name) => Directory.CreateDirectory(Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    /// <summary>A pane process-info answer: a shell, pid 7, standing in folder.</summary>
    static string ShellIn(string folder) =>
        $"{{\"result\":{{\"process_info\":{{\"shell_pid\":7,\"foreground_processes\":[{{\"pid\":7,\"argv0\":\"powershell\",\"cwd\":{System.Text.Json.JsonSerializer.Serialize(folder)}}}]}}}}}}";

    /// <summary>A herdr in dir whose session s has a producer tab, opens consumer-1 in work, and lists agents as agents says.</summary>
    static Herdr Session(string dir, string work, string agents) => HerdrTests.Fake(dir, new()
    {
        ["session list"] = [Running],
        ["tab list"] = [ProducerOnly, WithConsumer],
        ["tab create"] = ["{\"result\":{\"root_pane\":{\"tab_id\":\"w1:t2\",\"pane_id\":\"w1:p2\"}}}"],
        ["pane process-info"] = [ShellIn(work)],
        ["agent list"] = [agents],
    });

    const string ConsumerAgent = "{\"result\":{\"agents\":[{\"pane_id\":\"w1:p2\",\"tab_id\":\"w1:t2\"}]}}";

    /// <summary>A machine file's keys for a guarded consumer, and agent files whose process 7 runs the agent session s-1.</summary>
    (Dictionary<string, IReadOnlyList<string>> Machine, AgentFiles Files, string Transcripts) Agent(bool guarded = true)
    {
        var (sessions, transcripts) = (Fresh("sessions"), Fresh("transcripts"));
        File.WriteAllText(Path.Combine(sessions, "7.json"), """{"pid":7,"sessionId":"s-1"}""");
        var machine = new Dictionary<string, IReadOnlyList<string>> { ["AgentProgram"] = ["agent"], ["AgentSessionFolder"] = [sessions], ["AgentTranscriptFolder"] = [transcripts] };
        if (guarded) machine["GuardArguments"] = ["--settings", "{hooks}"];
        return (machine, AgentFiles.Of(machine), transcripts);
    }

    static string[] Calls(string dir) => File.Exists(Path.Combine(dir, "calls.txt")) ? File.ReadAllLines(Path.Combine(dir, "calls.txt")).Select(l => l.Trim()).ToArray() : [];

    [Fact]
    public void A_consumer_tab_opens_behind_the_guard_and_its_link_sends_and_reads_the_agents_transcript()
    {
        var (dir, work, hooks) = (Fresh("herdr"), Fresh("work"), Path.Combine(root, "hooks.json"));
        var (machine, files, transcripts) = Agent();
        var tabs = new HerdrConsumerTabs(Session(dir, work, ConsumerAgent), "s", machine, hooks, files, 5000);
        var link = tabs.Open(work, "consumer-1");
        Assert.Contains("guard-hook", File.ReadAllText(hooks));
        Assert.Contains("pane run", Calls(dir));
        Assert.DoesNotContain("tab close", Calls(dir));
        Assert.Same(link, tabs.Find("consumer-1"));
        Assert.True(link.Running());
        link.Send("the task");
        Assert.Contains("agent prompt", Calls(dir));
        File.WriteAllText(Path.Combine(transcripts, "s-1.jsonl"), """{"type":"user","message":{"role":"user","content":"the task"}}""" + "\n");
        Assert.Equal([(0L, "user", "the task")], link.After(0).Select(e => (e.Position, e.Role, e.Text)));
    }

    [Fact]
    public void A_consumer_tab_without_the_guard_is_refused_before_any_herdr_call()
    {
        var dir = Fresh("herdr");
        var (machine, files, _) = Agent(guarded: false);
        var tabs = new HerdrConsumerTabs(Session(dir, root, ConsumerAgent), "s", machine, Path.Combine(root, "hooks.json"), files, 5000);
        Assert.Contains("GuardArguments", Assert.Throws<InvalidOperationException>(() => tabs.Open(root, "consumer-1")).Message);
        Assert.Empty(Calls(dir));
    }

    [Fact]
    public void A_consumer_tab_whose_agent_never_starts_is_closed()
    {
        var (dir, work) = (Fresh("herdr"), Fresh("work"));
        var (machine, files, _) = Agent();
        var tabs = new HerdrConsumerTabs(Session(dir, work, "{\"result\":{\"agents\":[]}}"), "s", machine, Path.Combine(root, "hooks.json"), files, 300);
        var e = Assert.Throws<InvalidOperationException>(() => tabs.Open(work, "consumer-1"));
        Assert.IsNotType<SessionGone>(e);
        Assert.Contains("did not start", e.Message);
        Assert.Contains("tab close", Calls(dir));
    }

    [Fact]
    public void A_consumer_tab_not_open_is_not_found_and_closing_it_is_no_failure()
    {
        var dir = Fresh("herdr");
        var (_, files, _) = Agent();
        var tabs = new HerdrConsumerTabs(HerdrTests.Fake(dir, new() { ["session list"] = [Running], ["tab list"] = [ProducerOnly] }), "s", new Dictionary<string, IReadOnlyList<string>>(), "hooks.json", files, 300);
        Assert.Null(tabs.Find("consumer-1"));
        tabs.Close("consumer-1");
        Assert.DoesNotContain("tab close", Calls(dir));
    }

    [Fact]
    public void Closing_an_open_consumer_tab_closes_it()
    {
        var dir = Fresh("herdr");
        var (_, files, _) = Agent();
        var tabs = new HerdrConsumerTabs(HerdrTests.Fake(dir, new() { ["session list"] = [Running], ["tab list"] = [WithConsumer] }), "s", new Dictionary<string, IReadOnlyList<string>>(), "hooks.json", files, 300);
        Assert.NotNull(tabs.Find("consumer-1"));
        tabs.Close("consumer-1");
        Assert.Contains("tab close", Calls(dir));
    }

    [Fact]
    public void Every_consumer_tab_call_in_a_session_that_is_gone_throws_session_gone()
    {
        var (dir, work) = (Fresh("herdr"), Fresh("work"));
        var (machine, files, _) = Agent();
        var herdr = HerdrTests.Fake(dir, new() { ["session list"] = ["{\"sessions\":[{\"name\":\"s\",\"running\":false}]}"], ["tab list"] = ["{\"error\":\"no server\"}"] });
        var tabs = new HerdrConsumerTabs(herdr, "s", machine, Path.Combine(root, "hooks.json"), files, 300);
        Assert.Throws<SessionGone>(() => tabs.Open(work, "consumer-1"));
        Assert.Throws<SessionGone>(() => tabs.Find("consumer-1"));
        Assert.Throws<SessionGone>(() => tabs.Close("consumer-1"));
        Assert.Throws<SessionGone>(() => new HerdrAgent(herdr, "s", "consumer-1", files).Running());
    }

    /// <summary>A consumer's transcript, hand-written in the shape the agent program is expected to write: the task, a call the
    /// guard denied with a wrapper before the reason, a second denial as text blocks, an error and a result that only mention
    /// the guard, and the result.</summary>
    const string Denials = """
        {"type":"user","message":{"role":"user","content":"the task"}}
        {"type":"assistant","message":{"id":"m1","role":"assistant","stop_reason":"tool_use","content":[{"type":"tool_use","id":"t1","name":"Shell","input":{"command":"git push -f"}}]}}
        {"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","is_error":true,"content":"PreToolUse hook denied the call: nst guard: git push -f fits no shape in Allow.git, so nst refuses it.\n"}]}}
        {"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t2","is_error":true,"content":[{"type":"text","text":"nst guard: This deletes C:\\\uC548\uB155, a repository nst never deletes."}]}]}}
        {"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t3","is_error":true,"content":"exit 1: the nst guard tests failed"}]}}
        {"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t4","content":"nst guard: printed by a file the agent read"}]}}
        {"type":"assistant","message":{"id":"m2","role":"assistant","stop_reason":"end_turn","content":[{"type":"text","text":"done"}]}}
        {"type":"system","subtype":"stop_hook_summary"}

        """;

    [Fact]
    public void A_transcript_gives_each_guard_denial_as_a_denied_entry_holding_the_reason_from_the_guards_lead_on()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "transcript-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"))).FullName;
        var file = Path.Combine(folder, "s-1.jsonl");
        File.WriteAllText(file, Denials.Replace("\r\n", "\n"), new System.Text.UTF8Encoding(false));
        Assert.Equal(
            [(0L, "user", "the task", false), (1, "assistant", "", false),
                (2, "denied", Nst.Guard.DenyLead + "git push -f fits no shape in Allow.git, so nst refuses it.", false),
                (3, "denied", Nst.Guard.DenyLead + "This deletes C:\\" + Korean + ", a repository nst never deletes.", false),
                (6, "assistant", "done", true)],
            new Transcript(file).After(0).Select(e => (e.Position, e.Role, e.Text, e.EndsTurn)));
    }

    /// <summary>A pane that keeps what is written, one character at a time so unlocked writers would interleave, or throws IOException once closed.</summary>
    sealed class SlowPane : IChatPane
    {
        readonly System.Text.StringBuilder shown = new();

        public volatile bool Closed;

        public string? ReadLine() => null;

        public void Write(string text)
        {
            if (Closed) throw new IOException("the pane closed");
            foreach (var c in text)
            {
                lock (shown) shown.Append(c);
                Thread.Yield();
            }
        }

        public string Shown { get { lock (shown) return shown.ToString(); } }
    }

    /// <summary>Consumer tabs whose every Open throws failure.</summary>
    sealed class FailingTabs(Exception failure) : IConsumerTabs
    {
        public IConsumerLink Open(string folder, string label) => throw failure;

        public IConsumerLink? Find(string label) => null;

        public void Close(string label) { }
    }

    static readonly HandoffLimits Small = new(100, 1, 2, 60_000, 1_000);

    /// <summary>Replaces file whole, as the journal does, so the loop never reads it half written.</summary>
    static void Replace(string file, string text)
    {
        File.WriteAllText(file + ".next", text);
        File.Move(file + ".next", file, overwrite: true);
    }

    HandoffLoop Loop(SlowPane pane, IConsumerTabs tabs, string journal) =>
        new(() => new Handoff(pane, tabs, new OrderJournal(journal), Small, TimeProvider.System), pane, 20);

    [Fact]
    public async Task Writes_through_a_locked_pane_never_interleave()
    {
        var (slow, text) = (new SlowPane(), new[] { new string('a', 200) + "\n", new string('b', 200) + "\n" });
        var pane = new LockedPane(slow);
        await Task.WhenAll(text.Select(t => Task.Run(() => { for (var i = 0; i < 20; i++) pane.Write(t); }, TestContext.Current.CancellationToken)));
        Assert.Equal(40, slow.Shown.Count(c => c == '\n'));
        Assert.All(slow.Shown.Split('\n', StringSplitOptions.RemoveEmptyEntries), line => Assert.Contains(line, text.Select(t => t.TrimEnd('\n'))));
    }

    [Fact]
    public void The_loop_prints_a_failing_steps_reason_once_in_a_row_and_steps_a_fresh_handoff_after_it()
    {
        var journal = Path.Combine(Fresh("orders"), "s.orders.json");
        File.WriteAllText(journal, "{ not json");
        var pane = new SlowPane();
        var loop = Loop(pane, new FailingTabs(new InvalidOperationException("no tab")), journal);
        int Said() => pane.Shown.Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(l => l.StartsWith("nst: order journal ", StringComparison.Ordinal));
        loop.Start();
        try
        {
            Assert.True(Wait.Until(() => Said() == 1, 5000));
            Thread.Sleep(300);
            Assert.Equal(1, Said());
            Replace(journal, "{\"orders\":[]}");
            Thread.Sleep(300);
            Replace(journal, "{ not json");
            Assert.True(Wait.Until(() => Said() == 2, 5000));
        }
        finally { loop.Stop(); }
        Assert.True(loop.Ended(0));
    }

    /// <summary>What a consumer agent writes in its transcript for a task it finishes: the task, a step and its result, and its
    /// finishing line, which ends its turn.</summary>
    const string Finished = """
        {"type":"user","message":{"role":"user","content":"the task"}}
        {"type":"assistant","message":{"id":"m1","role":"assistant","stop_reason":"tool_use","content":[{"type":"tool_use","id":"t1","name":"Shell","input":{"command":"dotnet test"}}]}}
        {"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":"passed 12"}]}}
        {"type":"assistant","message":{"id":"m2","role":"assistant","stop_reason":"end_turn","content":[{"type":"text","text":"Done: commit abc1234 pushed; the result file is C:/work/result.md"}]}}
        {"type":"system","subtype":"stop_hook_summary"}

        """;

    [Fact]
    public void The_chat_pane_shows_the_finishing_line_a_fake_consumer_writes_after_the_handoff_prompts_it()
    {
        var (dir, work) = (Fresh("herdr"), Fresh("work"));
        var (machine, files, transcripts) = Agent();
        var tabs = new HerdrConsumerTabs(Session(dir, work, ConsumerAgent), "s", machine, Path.Combine(root, "hooks.json"), files, 5000);
        var journal = Path.Combine(Fresh("orders"), "s.orders.json");
        new OrderJournal(journal).Add(WorkOrder.Parse(work, "the task", Small.TaskMax));
        bool Prompted()
        {
            try { return Calls(dir).Contains("agent prompt"); }
            catch (IOException) { return false; }
        }
        // The fake consumer: once herdr was asked to prompt its pane, it works the task and finishes, as the agent program writes it.
        var consumer = Task.Run(() =>
        {
            if (Wait.Until(Prompted, 30000)) File.WriteAllText(Path.Combine(transcripts, "s-1.jsonl"), Finished.Replace("\r\n", "\n"), new System.Text.UTF8Encoding(false));
        }, TestContext.Current.CancellationToken);
        var pane = new SlowPane();
        var loop = Loop(pane, tabs, journal);
        loop.Start();
        try { Assert.True(Wait.Until(() => pane.Shown.Contains("consumer [1]:"), 30000), pane.Shown); }
        finally { loop.Stop(); }
        consumer.Wait(TestContext.Current.CancellationToken);
        Assert.Equal($"order [1]: handed to consumer-1 in {work}\nconsumer [1]:\nDone: commit abc1234 pushed; the result file is C:/work/result.md\n\n", pane.Shown);
        Assert.Equal((OrderState.Done, true), new OrderJournal(journal).Records().Select(r => (r.State, r.Reported)).Single());
    }

    [Fact]
    public void The_loop_ends_by_itself_once_its_handoff_stops_for_a_session_that_is_gone()
    {
        var journal = Path.Combine(Fresh("orders"), "s.orders.json");
        new OrderJournal(journal).Add(WorkOrder.Parse(root, "the task", Small.TaskMax));
        var pane = new SlowPane();
        var loop = Loop(pane, new FailingTabs(new SessionGone("the session is not running")), journal);
        loop.Start();
        Assert.True(loop.Ended(10000));
        Assert.Contains("nst up", pane.Shown);
        Assert.Equal((OrderState.Queued, 0), new OrderJournal(journal).Records().Select(r => (r.State, r.Tries)).Single());
    }

    [Fact]
    public void The_loop_ends_by_itself_when_the_pane_closed_before_a_reason_could_print()
    {
        var journal = Path.Combine(Fresh("orders"), "s.orders.json");
        File.WriteAllText(journal, "{ not json");
        var loop = Loop(new SlowPane { Closed = true }, new FailingTabs(new InvalidOperationException("no tab")), journal);
        loop.Start();
        Assert.True(loop.Ended(10000));
    }

    [Fact]
    public void Nst_order_names_a_machine_file_it_cannot_read_and_journals_nothing()
    {
        Directory.CreateDirectory(Path.Combine(root, ".nst"));
        File.WriteAllText(Path.Combine(root, ".nst", "machine.json"), "{ not json");
        var (code, said) = Order(root, "task");
        Assert.Equal(1, code);
        Assert.StartsWith("nst: machine file ", said);
        Assert.False(File.Exists(Journal));
    }
}
