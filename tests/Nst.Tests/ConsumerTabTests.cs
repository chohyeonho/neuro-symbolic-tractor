using Xunit;

namespace Nst.Tests;

/// <summary>nst consumer opens one consumer tab beside the producer, in the folder and under the label named, or opens none.</summary>
[Collection(nameof(PinnedHerdr))]
public sealed class ConsumerTabTests(InstalledHerdr installed) : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => HerdrTests.Delete(root);

    string Temp() => Path.Combine(root, Guid.NewGuid().ToString("N"));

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
    public void A_consumer_tab_left_open_is_named_within_the_reason_cap_when_a_long_argument_was_refused()
    {
        var (dir, work) = (Temp(), Directory.CreateDirectory(Temp()).FullName);
        var herdr = HerdrTests.Fake(dir, new()
        {
            ["session list"] = ["{\"sessions\":[{\"name\":\"s\",\"running\":true}]}"],
            ["tab list"] = ["{\"result\":{\"tabs\":[{\"tab_id\":\"w1:t1\",\"label\":\"producer\",\"workspace_id\":\"w1\"}]}}"],
            ["tab create"] = ["{\"result\":{\"root_pane\":{\"tab_id\":\"w1:t2\",\"pane_id\":\"w1:p2\"}}}"],
            ["pane process-info"] = [AgentPanesTests.ShellIn("powershell", work)],
            ["tab close"] = ["{\"error\":\"timed out\"}"],
        });
        var shown = HerdrTests.Shown(Assert.Throws<InvalidOperationException>(() => new AgentPanes(herdr).Consumer(["agent", new string('x', 600) + "\""], "s", work, "consumer")).Message);
        Assert.Contains("tab labeled consumer may still be open", shown);
        Assert.Contains($"{herdr.Exe} --session s tab close", shown);
        Assert.Contains("would not pass AgentProgram element 1 unchanged", shown);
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
