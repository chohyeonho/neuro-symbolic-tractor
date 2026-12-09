using System.Globalization;
using Xunit;

namespace Nst.Tests;

/// <summary>The handoff keeps contracts/handoff.md: one test or more per clause, named by its id, with Herdr, the consumers and the clock faked.</summary>
public sealed class HandoffContractTests : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends; the journal and the work folders live here.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    readonly FakeClock clock = new();

    public HandoffContractTests() => Directory.CreateDirectory(Work);

    public void Dispose() => Directory.Delete(root, recursive: true);

    string JournalFile => Path.Combine(root, "orders.json");

    /// <summary>The folder orders name unless a test gives another.</summary>
    string Work => Path.Combine(root, "work");

    static readonly HandoffLimits Limits = new(TaskMax: 4000, ConsumerMax: 2, HandTries: 3, ResultMs: 60_000, DeliveryMs: 5_000);

    /// <summary>Text from Unicode code points, since this repository holds no Hangul.</summary>
    static string Text(params int[] points) => string.Concat(points.Select(char.ConvertFromUtf32));

    /// <summary>Korean words: fix the typo, work, and done.</summary>
    static readonly string Fix = Text(0xC624, 0xD0C0, 0xB97C, 0x20, 0xACE0, 0xCCD0, 0xB77C),
        WorkName = Text(0xC791, 0xC5C5),
        Done = Text(0xB05D, 0xB0AC, 0xB2E4);

    Handoff Make(FakePane pane, FakeTabs tabs, HandoffLimits? limits = null) =>
        new(pane, tabs, new OrderJournal(JournalFile), limits ?? Limits, clock);

    OrderRecord Queue(string task, string? folder = null) =>
        new OrderJournal(JournalFile).Add(WorkOrder.Parse(folder ?? Work, task, Limits.TaskMax));

    void Put(OrderRecord record) => new OrderJournal(JournalFile).Put(record);

    IReadOnlyList<OrderRecord> Journal() => new OrderJournal(JournalFile).Records();

    /// <summary>Steps until no order is open or the handoff stops, within a bound.</summary>
    static void Drain(Handoff handoff)
    {
        for (var i = 0; i < 50 && handoff.Step(); i++) { }
    }

    static string Handed(long id, string folder) => $"order [{id}]: handed to consumer-{id} in {folder}\n";

    static string Result(long id, string result) => $"consumer [{id}]:\n{result}\n\n";

    /// <summary>The reason lines the handoff printed.</summary>
    static List<string> Reasons(string shown) => shown.Split('\n').Where(l => l.StartsWith("nst:", StringComparison.Ordinal)).ToList();

    static int Count(string text, string part)
    {
        var n = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    [Fact]
    public void C1_runs_on_windows_only()
    {
        Assert.True(OperatingSystem.IsWindows());
        Assert.Null(Handoff.Unsupported());
    }

    [Fact]
    public void C2_an_order_is_journaled_as_queued_under_the_next_id()
    {
        var first = Queue("one");
        var second = Queue("two");
        Assert.Equal((1L, Work, "one", OrderState.Queued), (first.Id, first.Folder, first.Task, first.State));
        Assert.Equal(2, second.Id);
        Assert.Equal(3, Queue("three").Id);
        Assert.Equal([1L, 2, 3], Journal().Select(r => r.Id));
        Assert.All(Journal(), r => Assert.Equal(OrderState.Queued, r.State));
    }

    [Fact]
    public void C2_each_try_is_journaled_as_handing_before_the_tab_opens()
    {
        IReadOnlyList<OrderRecord>? seen = null;
        var tabs = new FakeTabs();
        tabs.OnOpen = _ => seen = Journal();
        Queue("fix");
        Drain(Make(new FakePane(), tabs));
        var record = Assert.Single(seen!);
        Assert.Equal((OrderState.Handing, 1), (record.State, record.Tries));
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("missing")]
    [InlineData("file")]
    [InlineData("control")]
    public void C3_a_folder_that_is_not_a_full_path_to_a_folder_is_refused(string kind)
    {
        File.WriteAllText(Path.Combine(root, "note.txt"), "x");
        var folder = kind switch
        {
            "relative" => "work",
            "missing" => Path.Combine(root, "missing"),
            "file" => Path.Combine(root, "note.txt"),
            _ => Path.Combine(root, "a\u0007b"),
        };
        var refused = Assert.Throws<InvalidOperationException>(() => WorkOrder.Parse(folder, "fix", Limits.TaskMax));
        if (kind != "control") Assert.Contains(folder, refused.Message);
    }

    [Fact]
    public void C3_the_folder_is_kept_as_its_full_path_without_a_trailing_separator()
    {
        Assert.Equal(Work, WorkOrder.Parse(Work + "\\", "fix", Limits.TaskMax).Folder);
        Assert.Equal(Work, WorkOrder.Parse(Work.Replace('\\', '/'), "fix", Limits.TaskMax).Folder);
        Assert.Equal(Work, WorkOrder.Parse(Path.Combine(Work, "..", "work"), "fix", Limits.TaskMax).Folder);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(" \t\n ", "")]
    [InlineData("a\u001bb", "U+001B")]
    [InlineData("x\u0000y", "U+0000")]
    [InlineData("del\u007f", "U+007F")]
    [InlineData("next\u0085line", "U+0085")]
    [InlineData("a\rb", "U+000D")]
    public void C4_a_blank_task_or_one_with_a_control_character_is_refused(string task, string named)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => WorkOrder.Parse(Work, task, Limits.TaskMax));
        Assert.Contains(named, refused.Message);
    }

    [Fact]
    public void C4_a_tab_and_line_breaks_are_kept_crlf_becomes_lf_and_a_lone_surrogate_is_refused()
    {
        Assert.Equal("a\tb\nc\nd", WorkOrder.Parse(Work, "a\tb\r\nc\nd", Limits.TaskMax).Task);
        Assert.Throws<InvalidOperationException>(() => WorkOrder.Parse(Work, "a\ud800b", Limits.TaskMax));
    }

    [Fact]
    public void C4_a_task_over_the_limit_is_refused_naming_its_length_and_the_limit()
    {
        Assert.Equal(new string('a', 10), WorkOrder.Parse(Work, new string('a', 10), 10).Task);
        var refused = Assert.Throws<InvalidOperationException>(() => WorkOrder.Parse(Work, new string('a', 11), 10));
        Assert.Contains("11", refused.Message);
        Assert.Contains("10", refused.Message);
    }

    [Fact]
    public void C5_a_handed_order_prints_its_handed_line_then_its_result()
    {
        var tabs = new FakeTabs();
        var pane = new FakePane();
        Queue("fix the typo");
        Drain(Make(pane, tabs));
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix the typo"), pane.Shown.ToString());
        Assert.Equal([(Work, "consumer-1")], tabs.Opens);
        var record = Assert.Single(Journal());
        Assert.Equal((OrderState.Done, "done: fix the typo", true, true), (record.State, record.Result, record.Announced, record.Reported));
    }

    [Fact]
    public void C6_with_no_consumer_free_an_order_waits_once_and_leaves_the_queue_in_id_order()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        var pane = new FakePane();
        Queue("one");
        Queue("two");
        var handoff = Make(pane, tabs, Limits with { ConsumerMax = 1 });
        Assert.True(handoff.Step());
        Assert.True(handoff.Step());
        var shown = pane.Shown.ToString();
        Assert.Equal(1, Count(shown, "order [2]: waits: "));
        Assert.Equal(0, Count(shown, "order [2]: handed"));
        Assert.Equal(["consumer-1"], tabs.Opens.Select(o => o.Label));
        Assert.Equal(OrderState.Queued, Journal()[1].State);
        tabs.Consumer("consumer-1").Reply("first");
        handoff.Step();
        tabs.Consumer("consumer-2").Reply("second");
        Drain(handoff);
        shown = pane.Shown.ToString();
        var at = new[] { Handed(1, Work), "order [2]: waits: ", Result(1, "first"), Handed(2, Work), Result(2, "second") }
            .Select(line => shown.IndexOf(line, StringComparison.Ordinal)).ToList();
        Assert.All(at, i => Assert.True(i >= 0));
        Assert.Equal(at.Order(), at);
        Assert.Equal(1, Count(shown, "order [2]: waits: "));
        Assert.Contains("consumer-1", tabs.OpenLabels);
    }

    [Fact]
    public void C7_a_gone_session_stops_the_handoff_with_a_reason_and_spends_no_try()
    {
        var tabs = new FakeTabs { Gone = true };
        var pane = new FakePane();
        Queue("fix");
        Assert.False(Make(pane, tabs).Step());
        Assert.Contains("nst up", Assert.Single(Reasons(pane.Shown.ToString())));
        var record = Assert.Single(Journal());
        Assert.Equal((OrderState.Queued, 0), (record.State, record.Tries));
        tabs.Gone = false;
        var next = new FakePane();
        Drain(Make(next, tabs));
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix"), next.Shown.ToString());
        Assert.Equal(1, tabs.Delivered("fix"));
    }

    [Fact]
    public void C7_a_gone_session_leaves_a_handed_order_handed()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        var pane = new FakePane();
        Queue("fix");
        Assert.True(Make(pane, tabs).Step());
        tabs.Gone = true;
        Assert.False(Make(pane, tabs).Step());
        Assert.Equal(OrderState.Handed, Assert.Single(Journal()).State);
        tabs.Gone = false;
        tabs.Consumer("consumer-1").Reply("fixed");
        Drain(Make(pane, tabs));
        var shown = pane.Shown.ToString();
        Assert.Equal(1, Count(shown, Handed(1, Work)));
        Assert.Equal(1, Count(shown, Result(1, "fixed")));
        Assert.Contains("nst up", Assert.Single(Reasons(shown)));
    }

    [Fact]
    public async Task C8_two_orders_added_at_once_get_distinct_ids()
    {
        await Task.WhenAll(Enumerable.Range(0, 2).Select(n => Task.Run(() =>
        {
            for (var i = 0; i < 20; i++) new OrderJournal(JournalFile).Add(WorkOrder.Parse(Work, $"task {n} {i}", Limits.TaskMax));
        }, TestContext.Current.CancellationToken)));
        var records = Journal();
        Assert.Equal(Enumerable.Range(1, 40).Select(i => (long)i), records.Select(r => r.Id));
        Assert.Equal(40, records.Select(r => r.Task).Distinct().Count());
    }

    [Fact]
    public void C8_two_queued_orders_go_to_two_tabs_and_results_print_as_they_arrive()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        var pane = new FakePane();
        Queue("one");
        Queue("two");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        Assert.Equal([(Work, "consumer-1"), (Work, "consumer-2")], tabs.Opens);
        Assert.Equal(Handed(1, Work) + Handed(2, Work), pane.Shown.ToString());
        tabs.Consumer("consumer-2").Reply("second");
        handoff.Step();
        tabs.Consumer("consumer-1").Reply("first");
        Drain(handoff);
        Assert.Equal(Handed(1, Work) + Handed(2, Work) + Result(2, "second") + Result(1, "first"), pane.Shown.ToString());
        Assert.Equal(["one"], tabs.Consumer("consumer-1").Sends);
        Assert.Equal(["two"], tabs.Consumer("consumer-2").Sends);
    }

    [Fact]
    public void C9_an_order_naming_a_protected_repository_is_handed_like_any_other()
    {
        var repo = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName;
        var guard = new Guard(new Dictionary<string, IReadOnlyList<string>> { ["ProtectedRepos"] = [repo.Replace('\\', '/')] }, "machine.json", _ => true);
        Assert.NotNull(guard.Reason("rm -rf " + repo.Replace('\\', '/'), Work));
        var tabs = new FakeTabs();
        var pane = new FakePane();
        Queue("tidy the build output", repo);
        Drain(Make(pane, tabs));
        Assert.Equal([(repo, "consumer-1")], tabs.Opens);
        Assert.Equal(Handed(1, repo) + Result(1, "done: tidy the build output"), pane.Shown.ToString());
    }

    [Fact]
    public void C10_a_consumer_that_keeps_writing_gets_no_more_time_than_the_limit()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null, Busy = true } };
        var pane = new FakePane();
        Queue("endless");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        for (var i = 0; i < 10; i++)
        {
            clock.Advance(Limits.ResultMs / 10 - 100);
            Assert.True(handoff.Step());
        }
        Assert.Empty(Reasons(pane.Shown.ToString()));
        clock.Advance(2_000);
        Assert.False(handoff.Step());
        Assert.Single(Reasons(pane.Shown.ToString()), r => r.StartsWith("nst: order 1:", StringComparison.Ordinal));
        Assert.Equal(OrderState.Failed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C10_a_restart_gives_no_more_time()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        Queue("slow");
        Assert.True(Make(new FakePane(), tabs).Step());
        clock.Advance(Limits.ResultMs + 1);
        var pane = new FakePane();
        Drain(Make(pane, tabs));
        Assert.Single(Reasons(pane.Shown.ToString()), r => r.StartsWith("nst: order 1:", StringComparison.Ordinal));
        Assert.Single(tabs.Opens);
        Assert.Equal(OrderState.Failed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C11_korean_passes_unchanged_in_the_task_the_folder_and_the_result()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, WorkName)).FullName;
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = _ => Done + " ✅ 👍🏽" } };
        var pane = new FakePane();
        Queue(Fix + " 👋", folder);
        Drain(Make(pane, tabs));
        Assert.Equal([Fix + " 👋"], tabs.Consumer("consumer-1").Sends);
        Assert.Equal([(folder, "consumer-1")], tabs.Opens);
        Assert.Equal(Handed(1, folder) + Result(1, Done + " ✅ 👍🏽"), pane.Shown.ToString());
    }

    [Fact]
    public void C11_a_result_or_a_refusal_cannot_drive_the_chat_pane_terminal()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Deny = ["no\u001b[2J " + Done], Answer = _ => "ok\u001b[31mred\u0007\nnext\tline" } };
        var pane = new FakePane();
        Queue("colour");
        Drain(Make(pane, tabs));
        var shown = pane.Shown.ToString();
        Assert.DoesNotContain('\u001b', shown);
        Assert.DoesNotContain('\u0007', shown);
        Assert.Contains("guard [1]: noU+001B[2J " + Done + "\n", shown);
        Assert.Contains(Result(1, "okU+001B[31mredU+0007\nnext\tline"), shown);
    }

    [Fact]
    public void C12_a_tab_that_fails_to_open_is_tried_again_in_a_fresh_tab()
    {
        var tabs = new FakeTabs();
        tabs.FailOpens["consumer-1"] = 1;
        var pane = new FakePane();
        Queue("fix");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        Assert.Equal("", pane.Shown.ToString());
        Assert.Empty(tabs.OpenLabels);
        Assert.Contains("consumer-1", tabs.Closes);
        var record = Assert.Single(Journal());
        Assert.Equal(1, record.Tries);
        Assert.True(record.State is OrderState.Queued or OrderState.Handing);
        Drain(handoff);
        Assert.Equal(2, tabs.Opens.Count);
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix"), pane.Shown.ToString());
    }

    [Fact]
    public void C12_after_every_try_is_spent_the_order_fails_with_one_line_and_no_tab_left_open()
    {
        var tabs = new FakeTabs();
        tabs.FailOpens["consumer-1"] = 99;
        var pane = new FakePane();
        Queue("fix");
        Drain(Make(pane, tabs));
        Assert.Equal(Limits.HandTries, tabs.Opens.Count);
        var shown = pane.Shown.ToString();
        Assert.Contains("herdr tab create", Assert.Single(Reasons(shown), r => r.StartsWith("nst: order 1:", StringComparison.Ordinal)));
        Assert.Equal(0, Count(shown, "handed to"));
        Assert.Empty(tabs.OpenLabels);
        Assert.Equal(0, tabs.Delivered("fix"));
        var record = Assert.Single(Journal());
        Assert.Equal((OrderState.Failed, Limits.HandTries), (record.State, record.Tries));
        Assert.False(string.IsNullOrEmpty(record.Reason));
    }

    [Fact]
    public void C12_a_failed_send_that_did_not_arrive_is_handed_again_in_a_fresh_tab()
    {
        var first = true;
        var tabs = new FakeTabs { Make = _ => { var c = new FakeConsumer { FailSends = first ? 1 : 0 }; first = false; return c; } };
        var pane = new FakePane();
        Queue("fix");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        clock.Advance(Limits.DeliveryMs - 1);
        Assert.True(handoff.Step());
        Assert.Empty(tabs.Closes);
        Assert.Single(tabs.Opens);
        Assert.Equal(["fix"], tabs.Consumer("consumer-1").Sends);
        clock.Advance(1);
        Drain(handoff);
        Assert.Equal(2, tabs.Opens.Count);
        Assert.Contains("consumer-1", tabs.Closes);
        Assert.Equal(1, tabs.Delivered("fix"));
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix"), pane.Shown.ToString());
    }

    [Fact]
    public void C12_a_failed_send_that_was_queued_anyway_is_handed_and_not_sent_again()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { FailSends = 1, QueueFailed = true } };
        var pane = new FakePane();
        Queue("fix");
        Drain(Make(pane, tabs));
        Assert.Single(tabs.Opens);
        Assert.Equal(["fix"], tabs.Consumer("consumer-1").Sends);
        Assert.Equal(1, tabs.Delivered("fix"));
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix"), pane.Shown.ToString());
    }

    [Fact]
    public void C12_a_failed_send_that_lands_a_moment_later_is_handed_and_not_sent_again()
    {
        var first = true;
        var tabs = new FakeTabs { Make = _ => { var c = new FakeConsumer { FailSends = first ? 1 : 0, QueueFailed = true, QueueAfterReads = 2 }; first = false; return c; } };
        var pane = new FakePane();
        Queue("fix");
        Drain(Make(pane, tabs));
        Assert.DoesNotContain("consumer-1", tabs.Closes);
        Assert.Single(tabs.Opens);
        Assert.Equal(["fix"], tabs.Consumer("consumer-1").Sends);
        Assert.Equal(1, tabs.Delivered("fix"));
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix"), pane.Shown.ToString());
    }

    [Fact]
    public void C12_a_failed_send_whose_tab_closes_during_the_wait_is_not_sent_again()
    {
        var first = true;
        var tabs = new FakeTabs { Make = _ => { var c = new FakeConsumer { FailSends = first ? 1 : 0, QueueFailed = true, QueueAfterReads = 2 }; first = false; return c; } };
        var pane = new FakePane();
        Queue("fix");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        tabs.Drop("consumer-1");
        Drain(handoff);
        Assert.Single(tabs.Opens);
        Assert.Equal(1, tabs.Delivered("fix"));
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix"), pane.Shown.ToString());
    }

    [Fact]
    public void C13_a_consumer_that_exits_mid_work_fails_its_order_once_and_the_next_order_goes_on()
    {
        var tabs = new FakeTabs { Make = label => new FakeConsumer { ExitOnSend = label == "consumer-1" } };
        var pane = new FakePane();
        Queue("one");
        Queue("two");
        Drain(Make(pane, tabs));
        var shown = pane.Shown.ToString();
        Assert.Equal(1, Count(shown, Handed(1, Work)));
        Assert.Single(Reasons(shown), r => r.StartsWith("nst: order 1:", StringComparison.Ordinal));
        Assert.Equal(0, Count(shown, "consumer [1]:"));
        Assert.Equal(1, Count(shown, Handed(2, Work)));
        Assert.Equal(1, Count(shown, Result(2, "done: two")));
        Assert.Single(tabs.Opens, o => o.Label == "consumer-1");
        Assert.Equal(["one"], tabs.Consumer("consumer-1").Sends);
        Assert.Contains("consumer-1", tabs.Closes);
        var records = Journal();
        Assert.Equal((OrderState.Failed, OrderState.Done), (records[0].State, records[1].State));
        Assert.False(string.IsNullOrEmpty(records[0].Reason));
    }

    [Fact]
    public void C13_a_tab_no_longer_found_counts_as_an_exit()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        var pane = new FakePane();
        Queue("fix");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        tabs.Drop("consumer-1");
        Drain(handoff);
        Assert.Single(Reasons(pane.Shown.ToString()), r => r.StartsWith("nst: order 1:", StringComparison.Ordinal));
        Assert.Equal(OrderState.Failed, Assert.Single(Journal()).State);
        Assert.Single(tabs.Opens);
    }

    [Fact]
    public void C13_a_result_written_just_before_the_exit_still_prints()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        var pane = new FakePane();
        Queue("fix");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        var consumer = tabs.Consumer("consumer-1");
        consumer.Reply("fixed");
        consumer.Exited = true;
        Drain(handoff);
        Assert.Equal(Handed(1, Work) + Result(1, "fixed"), pane.Shown.ToString());
        Assert.Equal(OrderState.Done, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C13_a_result_written_just_before_the_tab_closed_still_prints()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        var pane = new FakePane();
        Queue("fix");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        tabs.Consumer("consumer-1").Reply("fixed");
        tabs.Drop("consumer-1");
        Drain(handoff);
        Assert.Equal(Handed(1, Work) + Result(1, "fixed"), pane.Shown.ToString());
        Assert.Equal(OrderState.Done, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C14_no_result_in_time_fails_the_order_closes_its_tab_and_a_late_result_never_prints()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        var pane = new FakePane();
        Queue("slow");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        clock.Advance(Limits.ResultMs + 1);
        Assert.False(handoff.Step());
        var reason = Assert.Single(Reasons(pane.Shown.ToString()), r => r.StartsWith("nst: order 1:", StringComparison.Ordinal));
        Assert.Contains(Limits.ResultMs.ToString(CultureInfo.InvariantCulture), reason);
        Assert.Contains("consumer-1", tabs.Closes);
        Assert.Empty(tabs.OpenLabels);
        tabs.Consumer("consumer-1").Reply("late");
        Drain(handoff);
        Drain(Make(pane, tabs));
        Assert.DoesNotContain("late", pane.Shown.ToString());
        Assert.Equal(OrderState.Failed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C15_a_guard_refusal_prints_its_reason_and_the_order_goes_on()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        var pane = new FakePane();
        Queue("clean");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        tabs.Consumer("consumer-1").Refuse("rm is refused here");
        Assert.True(handoff.Step());
        Assert.Equal(Handed(1, Work) + "guard [1]: rm is refused here\n", pane.Shown.ToString());
        Assert.Equal(OrderState.Handed, Assert.Single(Journal()).State);
        tabs.Consumer("consumer-1").Reply("cleaned the rest");
        Drain(handoff);
        Assert.Equal(Handed(1, Work) + "guard [1]: rm is refused here\n" + Result(1, "cleaned the rest"), pane.Shown.ToString());
    }

    [Fact]
    public void C15_a_refusal_prints_once_even_across_restarts()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        var before = new FakePane();
        Queue("clean");
        var handoff = Make(before, tabs);
        Assert.True(handoff.Step());
        tabs.Consumer("consumer-1").Refuse("rm is refused here");
        Assert.True(handoff.Step());
        tabs.Consumer("consumer-1").Reply("cleaned the rest");
        var after = new FakePane();
        Drain(Make(after, tabs));
        Assert.Equal(1, Count(before.Shown.ToString(), "guard [1]: "));
        Assert.Equal(Result(1, "cleaned the rest"), after.Shown.ToString());
    }

    [Fact]
    public void C16_a_handing_order_whose_transcript_holds_the_task_is_handed_without_sending_again()
    {
        Put(Queue("fix") with { State = OrderState.Handing, Tries = 1 });
        var tabs = new FakeTabs();
        var consumer = tabs.Preopen("consumer-1", new FakeConsumer());
        consumer.Record("fix");
        var pane = new FakePane();
        Drain(Make(pane, tabs));
        Assert.Empty(consumer.Sends);
        Assert.Empty(tabs.Opens);
        Assert.Equal(1, consumer.Delivered("fix"));
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix"), pane.Shown.ToString());
    }

    [Fact]
    public void C16_a_handing_order_whose_tab_is_open_without_the_task_gets_it_sent_within_the_same_try()
    {
        Put(Queue("fix") with { State = OrderState.Handing, Tries = 1 });
        var tabs = new FakeTabs();
        var consumer = tabs.Preopen("consumer-1", new FakeConsumer());
        var pane = new FakePane();
        Drain(Make(pane, tabs));
        Assert.Equal(["fix"], consumer.Sends);
        Assert.Empty(tabs.Opens);
        Assert.Equal(1, Assert.Single(Journal()).Tries);
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix"), pane.Shown.ToString());
    }

    [Fact]
    public void C16_a_handing_order_with_no_tab_open_is_tried_again()
    {
        Put(Queue("fix") with { State = OrderState.Handing, Tries = 1 });
        var tabs = new FakeTabs();
        var pane = new FakePane();
        Drain(Make(pane, tabs));
        Assert.Single(tabs.Opens);
        Assert.Equal(2, Assert.Single(Journal()).Tries);
        Assert.Equal(1, tabs.Delivered("fix"));
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix"), pane.Shown.ToString());
    }

    [Fact]
    public void C16_a_handed_order_is_read_on_from_its_journaled_position_and_not_announced_again()
    {
        var tabs = new FakeTabs();
        var consumer = tabs.Preopen("consumer-1", new FakeConsumer { Answer = null });
        consumer.Record("fix");
        consumer.Refuse("an old refusal");
        Put(Queue("fix") with { State = OrderState.Handed, Tries = 1, Mark = 2, HandedAt = clock.GetUtcNow(), Announced = true });
        consumer.Reply("fixed");
        var pane = new FakePane();
        Drain(Make(pane, tabs));
        Assert.Equal(Result(1, "fixed"), pane.Shown.ToString());
        Assert.Empty(consumer.Sends);
        Assert.Empty(tabs.Opens);
    }

    [Fact]
    public void C16_an_ended_order_whose_end_line_was_not_printed_prints_it()
    {
        Put(Queue("fix") with { State = OrderState.Done, Tries = 1, Result = "kept", Announced = true });
        var tabs = new FakeTabs();
        var pane = new FakePane();
        Drain(Make(pane, tabs));
        Assert.Equal(Result(1, "kept"), pane.Shown.ToString());
        Assert.Empty(tabs.Opens);
        Assert.True(Assert.Single(Journal()).Reported);
    }

    [Fact]
    public void C16_a_pane_closed_mid_line_stops_the_handoff_and_the_line_prints_whole_at_the_next_start()
    {
        var tabs = new FakeTabs();
        Queue("fix");
        Assert.False(Make(new FakePane { CloseAfterChars = 10 }, tabs).Step());
        var pane = new FakePane();
        Drain(Make(pane, tabs));
        Assert.Equal(Handed(1, Work) + Result(1, "done: fix"), pane.Shown.ToString());
        Assert.Single(tabs.Opens);
        Assert.Equal(1, tabs.Delivered("fix"));
    }

    [Fact]
    public void C16_a_restarted_producer_adds_orders_beside_the_ones_out()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Answer = null } };
        var pane = new FakePane();
        Queue("one");
        var handoff = Make(pane, tabs);
        Assert.True(handoff.Step());
        Assert.Equal(2, new OrderJournal(JournalFile).Add(WorkOrder.Parse(Work, "two", Limits.TaskMax)).Id);
        Assert.True(handoff.Step());
        tabs.Consumer("consumer-1").Reply("first");
        tabs.Consumer("consumer-2").Reply("second");
        Drain(handoff);
        Assert.Equal(Handed(1, Work) + Handed(2, Work) + Result(1, "first") + Result(2, "second"), pane.Shown.ToString());
        Assert.Equal(["one"], tabs.Consumer("consumer-1").Sends);
    }

    /// <summary>The steps C17 and C19 break, each in turn.</summary>
    public static TheoryData<string> Steps => ["open", "allopens", "send", "queued", "exit", "timeout", "guard", "gone", "pane"];

    [Theory]
    [MemberData(nameof(Steps))]
    public void C17_each_step_fails_in_turn_and_every_order_gets_one_handed_line_and_one_end_line(string step)
    {
        var (shown, _, tabs) = FailAndRestart(step, "first");
        var reached = step != "allopens";
        var failed = step is "exit" or "timeout" or "allopens";
        Assert.Equal(reached ? 1 : 0, Count(shown, "order [1]: handed to "));
        Assert.Equal(failed ? 0 : 1, Count(shown, "consumer [1]:\n"));
        Assert.Equal(failed ? 1 : 0, Count(shown, "nst: order 1:"));
        Assert.Equal(step == "guard" ? 1 : 0, Count(shown, "guard [1]: "));
        Assert.Equal(1, Count(shown, Handed(2, Work)));
        Assert.Equal(1, Count(shown, Result(2, "done: second")));
        Assert.Equal(0, Count(shown, "nst: order 2:"));
        Assert.Equal(reached ? 1 : 0, tabs.Delivered("first"));
        Assert.Equal(1, tabs.Delivered("second"));
    }

    [Fact]
    public void C18_a_guard_refusal_reaches_the_chat_with_the_guard_s_own_reason()
    {
        var repo = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName;
        var guard = new Guard(new Dictionary<string, IReadOnlyList<string>> { ["ProtectedRepos"] = [repo.Replace('\\', '/')] }, "machine.json", _ => true);
        var reason = guard.Reason("rm -rf " + repo.Replace('\\', '/'), Work);
        Assert.NotNull(reason);
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Deny = [reason], Answer = _ => "left the repository alone" } };
        var pane = new FakePane();
        Queue("clean up", repo);
        Drain(Make(pane, tabs));
        Assert.Equal(Handed(1, repo) + $"guard [1]: {reason}\n" + Result(1, "left the repository alone"), pane.Shown.ToString());
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void C19_after_any_failure_and_a_restart_every_order_is_still_in_the_journal(string step)
    {
        var first = Fix + " 👋\nsecond line";
        var (_, records, _) = FailAndRestart(step, first);
        Assert.Equal([(1L, Work, first), (2L, Work, "second")], records.Select(r => (r.Id, r.Folder, r.Task)));
        Assert.All(records, r => Assert.True(
            r.State is OrderState.Queued or OrderState.Handing or OrderState.Handed
            || r.State == OrderState.Done && r.Result is not null
            || r.State == OrderState.Failed && !string.IsNullOrEmpty(r.Reason)));
        Assert.Equal(OrderState.Done, records[1].State);
    }

    /// <summary>Queues first and second, breaks one step of the first order's handing, runs the handoff, mends the step, and runs a new handoff over the same journal.</summary>
    (string Shown, IReadOnlyList<OrderRecord> Records, FakeTabs Tabs) FailAndRestart(string step, string first)
    {
        var tabs = new FakeTabs();
        var broken = true;
        FakeConsumer Broken() => step switch
        {
            "send" => new FakeConsumer { FailSends = 1 },
            "queued" => new FakeConsumer { FailSends = 1, QueueFailed = true },
            "exit" => new FakeConsumer { ExitOnSend = true },
            "timeout" => new FakeConsumer { Answer = null },
            "guard" => new FakeConsumer { Deny = ["rm is refused here"] },
            _ => new FakeConsumer(),
        };
        tabs.Make = label =>
        {
            if (label != "consumer-1" || !broken) return new FakeConsumer();
            broken = false;
            return Broken();
        };
        if (step == "open") tabs.FailOpens["consumer-1"] = 1;
        if (step == "allopens") tabs.FailOpens["consumer-1"] = 99;
        tabs.Gone = step == "gone";
        Queue(first);
        Queue("second");
        var before = new FakePane { CloseAfterChars = step == "pane" ? 10 : null };
        Drain(Make(before, tabs));
        tabs.Gone = false;
        if (step == "timeout") clock.Advance(Limits.ResultMs + 1);
        // The failed send's delivery wait runs on across the restart, and is over by now.
        if (step == "send") clock.Advance(Limits.DeliveryMs);
        var after = new FakePane();
        Drain(Make(after, tabs));
        return (before.Shown.ToString() + after.Shown, Journal(), tabs);
    }

    /// <summary>A consumer that ends with "Ready." and no result document, as consumer-3 did, has not done the order: nst sends
    /// it back to write one, and the producer hears of it through an nst line; the owner is asked nothing.</summary>
    [Fact]
    public void An_end_without_a_result_document_is_not_done_and_goes_back_to_the_consumer()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { BareReplies = 1, Answer = _ => "Ready." } };
        var pane = new FakePane();
        Queue("write up the state");
        Drain(Make(pane, tabs));
        var consumer = tabs.Consumer("consumer-1");
        Assert.Equal(["write up the state", Handoff.SendBack], consumer.Sends);
        var record = Assert.Single(Journal());
        Assert.Equal((OrderState.Done, 1, FakeConsumer.Document), (record.State, record.Returns, record.Report));
        var shown = pane.Shown.ToString();
        Assert.Contains($"nst: order 1: consumer-1 ended without a result document, so nst sent it back to write one (time 1 of {Limits.HandTries}); its last words: Ready.\n", shown);
        Assert.DoesNotContain("?", shown);
    }

    [Fact]
    public void A_consumer_that_never_sends_a_result_document_fails_after_the_hand_tries()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { BareReplies = 99 } };
        var pane = new FakePane();
        Queue("write up the state");
        Drain(Make(pane, tabs));
        Assert.Equal(1 + Limits.HandTries, tabs.Consumer("consumer-1").Sends.Count);
        var record = Assert.Single(Journal());
        Assert.Equal(OrderState.Failed, record.State);
        Assert.Contains($"ended {Limits.HandTries + 1} times without sending a result document's path", record.Reason);
        Assert.DoesNotContain("?", pane.Shown.ToString());
    }

    /// <summary>A fresh consumer's opening ends before it takes the task, and that end is none of the order's.</summary>
    [Fact]
    public void An_opening_that_ends_before_the_task_is_taken_does_not_end_the_order()
    {
        var tabs = new FakeTabs { Make = _ => new FakeConsumer { Opening = "Ready." } };
        var pane = new FakePane();
        Queue("fix the typo");
        Drain(Make(pane, tabs));
        Assert.Equal(["fix the typo"], tabs.Consumer("consumer-1").Sends);
        var record = Assert.Single(Journal());
        Assert.Equal((OrderState.Done, "done: fix the typo", 0), (record.State, record.Result, record.Returns));
    }

    /// <summary>The producer reads a consumer's tab itself: its last lines, newest kept, within the line and character caps.</summary>
    [Fact]
    public void Consumer_tab_prints_the_last_lines_of_the_tab()
    {
        var tab = string.Join("\n", Enumerable.Range(1, 50).Select(i => $"line {i}")) + "\n";
        string? Pane(string label) => label == "consumer-7" ? tab : null;
        var output = new StringWriter();
        Assert.Equal(0, Handoff.Tab(output, "7", Pane, 5, 10_000));
        Assert.Equal("consumer-7: its last 5 of 50 lines\nline 46\nline 47\nline 48\nline 49\nline 50\n", output.ToString().ReplaceLineEndings("\n"));
        output = new StringWriter();
        Assert.Equal(0, Handoff.Tab(output, "7", Pane, 50, 100 + 3 * 8));
        Assert.Equal("consumer-7: its last 3 of 50 lines\nline 48\nline 49\nline 50\n", output.ToString().ReplaceLineEndings("\n"));
        output = new StringWriter();
        Assert.Equal(1, Handoff.Tab(output, "8", Pane, 5, 10_000));
        Assert.Contains("no tab consumer-8 is open", output.ToString());
        Assert.Equal(1, Handoff.Tab(new StringWriter(), "x", Pane, 5, 10_000));
    }

    [Fact]
    public void An_order_left_from_an_earlier_session_is_not_handed_out_until_the_producer_hands_it_again()
    {
        var queued = Queue("left queued");
        var handed = Queue("still running");
        var gone = Queue("tab gone");
        Put(Journal().Single(r => r.Id == handed.Id) with { State = OrderState.Handed });
        Put(Journal().Single(r => r.Id == gone.Id) with { State = OrderState.Handed });
        // nst up finds consumer-2's tab still open, and no tab for orders 1 and 3.
        Assert.Equal([queued.Id, gone.Id], Handoff.Leave(new OrderJournal(JournalFile), label => label == "consumer-" + handed.Id));
        Assert.Equal([OrderState.Left, OrderState.Handed, OrderState.Left], Journal().Select(r => r.State));
        var tabs = new FakeTabs();
        var handoff = Make(new FakePane(), tabs);
        handoff.Step();
        Assert.Empty(tabs.Opens);
        var listed = new StringWriter();
        Assert.Equal(0, Handoff.Left(listed, new OrderJournal(JournalFile)));
        Assert.Equal($"order [{queued.Id}] in {Work}: left queued\norder [{gone.Id}] in {Work}: tab gone\n", listed.ToString().ReplaceLineEndings("\n"));
        // The producer hands order 1 again; only then does the handoff open its tab.
        Assert.Equal(0, Handoff.Again(new StringWriter(), new OrderJournal(JournalFile), $"{queued.Id}"));
        Assert.Equal(1, Handoff.Again(new StringWriter(), new OrderJournal(JournalFile), $"{handed.Id}"));
        handoff.Step();
        Assert.Equal([(Work, "consumer-" + queued.Id)], tabs.Opens);
    }

    [Fact]
    public void Cancel_marks_an_order_cancelled_with_its_reason_and_the_handoff_never_hands_it_out()
    {
        Queue("old work");
        Put(Journal().Single() with { State = OrderState.Failed, Reason = "consumer-1 exited before its result" });
        var said = new StringWriter();
        Assert.Equal(0, Handoff.Cancel(said, new OrderJournal(JournalFile), "1", "consumer-1 tab closed with no change made"));
        var r = Journal().Single();
        Assert.Equal(OrderState.Cancelled, r.State);
        Assert.Equal("consumer-1 tab closed with no change made", r.Reason);
        Assert.Equal("order [1]: cancelled: consumer-1 tab closed with no change made\n", said.ToString().ReplaceLineEndings("\n"));
        var tabs = new FakeTabs();
        var pane = new FakePane();
        Make(pane, tabs).Step();
        Assert.Empty(tabs.Opens);
        Assert.Equal("", pane.Shown.ToString());
        var status = new StringWriter();
        Handoff.Status(status, new OrderJournal(JournalFile), "1");
        Assert.StartsWith("order [1]: Cancelled", status.ToString());
        // A done order stays done, a cancel names its reason, and an order that is not journaled is named.
        Put(r with { State = OrderState.Done });
        Assert.Equal(1, Handoff.Cancel(new StringWriter(), new OrderJournal(JournalFile), "1", "late"));
        Assert.Equal(1, Handoff.Cancel(new StringWriter(), new OrderJournal(JournalFile), "9", "none"));
    }
}

/// <summary>A clock a test moves by hand.</summary>
sealed class FakeClock : TimeProvider
{
    DateTimeOffset now = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => now;

    public void Advance(int ms) => now = now.AddMilliseconds(ms);
}

/// <summary>The agents' session in memory: consumer tabs by label, every open and close, and switches that make a step fail.</summary>
sealed class FakeTabs : IConsumerTabs
{
    readonly Dictionary<string, FakeConsumer> open = [];

    readonly List<(string Label, FakeConsumer Consumer)> made = [];

    /// <summary>Makes the consumer of each tab that opens.</summary>
    public Func<string, FakeConsumer> Make { get; set; } = _ => new FakeConsumer();

    /// <summary>How many opens of a label fail.</summary>
    public Dictionary<string, int> FailOpens { get; } = [];

    public Action<string>? OnOpen { get; set; }

    /// <summary>Every call, here and in every consumer, throws SessionGone.</summary>
    public bool Gone { get; set; }

    /// <summary>Every open asked for, the failed ones among them.</summary>
    public List<(string Folder, string Label)> Opens { get; } = [];

    public List<string> Closes { get; } = [];

    public IEnumerable<string> OpenLabels => open.Keys;

    /// <summary>The consumer last made for label, open or not.</summary>
    public FakeConsumer Consumer(string label) => made.Last(m => m.Label == label).Consumer;

    /// <summary>How many times task is in any consumer's transcript.</summary>
    public int Delivered(string task) => made.Select(m => m.Consumer).Distinct().Sum(c => c.Delivered(task));

    public void Present()
    {
        if (Gone) throw new SessionGone("the agents' session is gone");
    }

    /// <summary>Puts consumer in an open tab labeled label, as one left open before a restart.</summary>
    public FakeConsumer Preopen(string label, FakeConsumer consumer)
    {
        consumer.Tabs = this;
        open[label] = consumer;
        made.Add((label, consumer));
        return consumer;
    }

    /// <summary>Takes the tab away without the handoff closing it, as the owner closing it would.</summary>
    public void Drop(string label) => open.Remove(label);

    public IConsumerLink Open(string folder, string label, bool research)
    {
        Present();
        OnOpen?.Invoke(label);
        Opens.Add((folder, label));
        if (FailOpens.TryGetValue(label, out var n) && n > 0)
        {
            FailOpens[label] = n - 1;
            throw new InvalidOperationException("herdr tab create: exit 1");
        }
        return Preopen(label, Make(label));
    }

    public IConsumerLink? Find(string label)
    {
        Present();
        return open.GetValueOrDefault(label);
    }

    public void Close(string label)
    {
        Present();
        Closes.Add(label);
        open.Remove(label);
    }
}

/// <summary>A consumer agent in memory: a transcript, and switches that make each step fail.</summary>
sealed class FakeConsumer : IConsumerLink
{
    readonly List<TranscriptEntry> transcript = [];

    /// <summary>The session the consumer's tab is in.</summary>
    public FakeTabs? Tabs { get; set; }

    /// <summary>Every text Send was handed, in order, the failed sends among them.</summary>
    public List<string> Sends { get; } = [];

    /// <summary>The result a task gets at once; null leaves it to Reply.</summary>
    public Func<string, string>? Answer { get; set; } = task => "done: " + task;

    /// <summary>Guard reasons written after the task, before its result.</summary>
    public List<string> Deny { get; init; } = [];

    /// <summary>This many sends fail.</summary>
    public int FailSends { get; set; }

    /// <summary>A failing send still reaches the transcript.</summary>
    public bool QueueFailed { get; set; }

    /// <summary>A queued failing send reaches the transcript only at this many-th transcript read after it; 0 is at once.</summary>
    public int QueueAfterReads { get; set; }

    /// <summary>The text of a queued failing send not in the transcript yet, and the reads it still waits for.</summary>
    (string Text, int Reads)? landing;

    /// <summary>The consumer takes the task, then exits before any result.</summary>
    public bool ExitOnSend { get; set; }

    public bool Exited { get; set; }

    /// <summary>Each read finds one more entry that does not end the turn.</summary>
    public bool Busy { get; set; }

    /// <summary>How many user entries in the transcript hold task.</summary>
    public int Delivered(string task) => transcript.Count(e => e.Role == "user" && e.Text == task);

    void Present() => Tabs?.Present();

    public string? Session => "s-1";

    public bool Running()
    {
        Present();
        return !Exited;
    }

    public void Send(string text)
    {
        Present();
        Sends.Add(text);
        if (FailSends > 0)
        {
            FailSends--;
            if (QueueFailed && QueueAfterReads > 0) landing = (text, QueueAfterReads);
            else if (QueueFailed) Record(text);
            throw new InvalidOperationException("herdr agent prompt: exit 1 timeout");
        }
        // A fresh session ends its opening turn before it takes the task, which lands some reads later.
        if (Opening is { } said) { Opening = null; Bare(said); landing = (text, 3); return; }
        Record(text);
    }

    /// <summary>The words a fresh session ends its opening turn with before it takes the first task, or null for none.</summary>
    public string? Opening { get; set; }

    /// <summary>How many of the next replies end the turn without sending a result document.</summary>
    public int BareReplies { get; set; }

    /// <summary>Puts task in the transcript, then the refusals, then the result unless the consumer exits or waits for Reply.</summary>
    public void Record(string task)
    {
        transcript.Add(new(transcript.Count, "user", task, false));
        foreach (var reason in Deny) Refuse(reason);
        if (ExitOnSend) { Exited = true; return; }
        if (Answer is not { } answer) return;
        if (BareReplies > 0) { BareReplies--; Bare(answer(task)); }
        else Reply(answer(task));
    }

    /// <summary>Puts a result that ends the consumer's turn in the transcript, sent with the path of an existing result document.</summary>
    public void Reply(string result) => transcript.Add(new(transcript.Count, "assistant", result, true, Told: Document));

    /// <summary>Puts a reply that ends the consumer's turn without sending a result document.</summary>
    public void Bare(string result) => transcript.Add(new(transcript.Count, "assistant", result, true));

    /// <summary>The result document a reply sends: a file that exists.</summary>
    public static readonly string Document = typeof(FakeConsumer).Assembly.Location;

    /// <summary>Puts a tool call the guard denied, with its reason, in the transcript.</summary>
    public void Refuse(string reason) => transcript.Add(new(transcript.Count, "denied", reason, false));

    public long End()
    {
        Present();
        return transcript.Count;
    }

    public IReadOnlyList<TranscriptEntry> After(long position)
    {
        Present();
        if (landing is var (text, reads))
        {
            landing = reads > 1 ? (text, reads - 1) : null;
            if (reads <= 1) Record(text);
        }
        if (Busy) transcript.Add(new(transcript.Count, "assistant", "still working", false));
        return transcript.Skip((int)position).ToList();
    }
}
