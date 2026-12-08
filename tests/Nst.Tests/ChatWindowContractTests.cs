using System.Text;
using Xunit;

namespace Nst.Tests;

/// <summary>The chat window keeps contracts/chat-window.md: one test or more per clause, named by its id, with Herdr and the producer faked.</summary>
public sealed class ChatWindowContractTests : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends; the journal lives here.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string JournalFile => Path.Combine(root, "chat.json");

    static readonly ChatLimits Limits = new(MessageMax: 4000, DeliveryMs: 200, AnswerMs: 200, SendTries: 3);

    /// <summary>Korean words, as escapes, since this repository holds no Hangul: hello, and next.</summary>
    const string Hello = "\uC548\uB155\uD558\uC138\uC694", Next = "\uB2E4\uC74C";

    ChatWindow Window(FakePane pane, IProducerLink producer, ChatLimits? limits = null) =>
        new(pane, producer, new ChatJournal(JournalFile), limits ?? Limits);

    IReadOnlyList<ChatRecord> Journal() => new ChatJournal(JournalFile).Records();

    /// <summary>The reason lines the window printed.</summary>
    static List<string> Reasons(string shown) => shown.Split('\n').Where(l => l.StartsWith("nst:", StringComparison.Ordinal)).ToList();

    static int Count(string text, string part)
    {
        var n = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    static string Answered(long id, string answer) => $"producer [{id}]:\n{answer}\n\n";

    [Fact]
    public void C1_runs_on_windows_only()
    {
        Assert.True(OperatingSystem.IsWindows());
        Assert.Null(ChatWindow.Unsupported());
    }

    [Fact]
    public void C2_a_typed_line_is_one_message_kept_as_typed()
    {
        Assert.Equal("  hello there  ", new ChatInput(Limits.MessageMax).Feed("  hello there  "));
        var producer = new FakeProducer();
        Window(new FakePane("  hi ", "yo"), producer).Run();
        Assert.Equal(["  hi ", "yo"], producer.Sends);
    }

    [Fact]
    public void C2_the_line_end_is_not_part_of_the_message()
    {
        using var pane = new ChatConsole(new MemoryStream(Encoding.UTF8.GetBytes("hi\r\nyo\n")), new MemoryStream());
        Assert.Equal("hi", pane.ReadLine());
        Assert.Equal("yo", pane.ReadLine());
        Assert.Null(pane.ReadLine());
    }

    [Fact]
    public void C3_a_trailing_backslash_continues_the_message_with_a_line_break()
    {
        var input = new ChatInput(Limits.MessageMax);
        Assert.Null(input.Feed("first \\"));
        Assert.Equal("first \nsecond", input.Feed("second"));
        Assert.Equal("ends in \\", input.Feed("ends in \\\\"));
    }

    [Fact]
    public void C3_a_message_of_several_lines_goes_in_one_send()
    {
        var producer = new FakeProducer();
        Window(new FakePane("a\\", "b\\", "c"), producer).Run();
        Assert.Equal(["a\nb\nc"], producer.Sends);
        Assert.Equal(1, producer.Delivered("a\nb\nc"));
    }

    [Fact]
    public void C4_a_blank_message_is_not_sent_journaled_or_answered()
    {
        var input = new ChatInput(Limits.MessageMax);
        Assert.Null(input.Feed(""));
        Assert.Null(input.Feed(" \t "));
        Assert.Null(input.Feed("\\"));
        Assert.Null(input.Feed(""));
        var producer = new FakeProducer();
        var pane = new FakePane("", "   ", "\t", " \\", "");
        Window(pane, producer).Run();
        Assert.Empty(producer.Sends);
        Assert.Equal("", pane.Shown.ToString());
        Assert.Empty(Journal());
    }

    [Fact]
    public void C5_a_message_over_the_limit_is_refused_and_takes_no_id()
    {
        Assert.Equal(new string('a', 10), new ChatInput(10).Feed(new string('a', 10)));
        var refused = Assert.Throws<InvalidOperationException>(() => new ChatInput(10).Feed(new string('a', 11)));
        Assert.Contains("11", refused.Message);
        Assert.Contains("10", refused.Message);
        var producer = new FakeProducer();
        var pane = new FakePane(new string('a', 11), "ok");
        Window(pane, producer, Limits with { MessageMax = 10 }).Run();
        Assert.Equal(["ok"], producer.Sends);
        Assert.Contains("10", Assert.Single(Reasons(pane.Shown.ToString())));
        var record = Assert.Single(Journal());
        Assert.Equal((1L, "ok"), (record.Id, record.Text));
    }

    [Fact]
    public void C5_an_answer_of_any_length_prints_whole()
    {
        var answer = string.Concat(Enumerable.Repeat("0123456789", 20_000));
        var producer = new FakeProducer { Answer = _ => answer };
        var pane = new FakePane("long please");
        Window(pane, producer).Run();
        Assert.Contains(Answered(1, answer), pane.Shown.ToString());
    }

    [Fact]
    public void C6_korean_and_emoji_pass_unchanged_both_ways()
    {
        const string said = Hello + ", producer 👋🏽 🇰🇷", answer = Next + ": fine ✅ 👍";
        var producer = new FakeProducer { Answer = _ => answer };
        var pane = new FakePane(said);
        Window(pane, producer).Run();
        Assert.Equal([said], producer.Sends);
        Assert.Contains(Answered(1, answer), pane.Shown.ToString());
    }

    [Fact]
    public void C6_a_surrogate_pair_counts_as_two_code_units_and_is_never_split()
    {
        Assert.Equal("👋", new ChatInput(2).Feed("👋"));
        Assert.Throws<InvalidOperationException>(() => new ChatInput(2).Feed("a👋"));
    }

    [Theory]
    [InlineData("\u001b[2J", "U+001B")]
    [InlineData("ring\u0007", "U+0007")]
    [InlineData("x\u0000y", "U+0000")]
    [InlineData("del\u007f", "U+007F")]
    [InlineData("next\u0085line", "U+0085")]
    [InlineData("a\rb", "U+000D")]
    public void C7_a_control_character_other_than_tab_refuses_the_message(string line, string named)
    {
        Assert.Contains(named, Assert.Throws<InvalidOperationException>(() => new ChatInput(Limits.MessageMax).Feed(line)).Message);
        var producer = new FakeProducer();
        var pane = new FakePane(line);
        Window(pane, producer).Run();
        Assert.Empty(producer.Sends);
        Assert.Contains(named, Assert.Single(Reasons(pane.Shown.ToString())));
    }

    [Fact]
    public void C7_a_tab_is_kept_and_a_lone_surrogate_is_refused()
    {
        Assert.Equal("a\tb", new ChatInput(Limits.MessageMax).Feed("a\tb"));
        Assert.Throws<InvalidOperationException>(() => new ChatInput(Limits.MessageMax).Feed("a\ud800b"));
    }

    [Fact]
    public void C7_an_answer_cannot_drive_the_pane_terminal()
    {
        var producer = new FakeProducer { Answer = _ => "ok\u001b[31mred\u0007\nnext\tline" };
        var pane = new FakePane("colour?");
        Window(pane, producer).Run();
        var shown = pane.Shown.ToString();
        Assert.DoesNotContain('\u001b', shown);
        Assert.DoesNotContain('\u0007', shown);
        Assert.Contains("okU+001B[31mredU+0007\nnext\tline", shown);
    }

    [Fact]
    public void C8_a_message_waits_for_the_producer_and_later_ones_queue_behind_it()
    {
        var producer = new FakeProducer { DownFor = 3 };
        var pane = new FakePane("one", "two");
        Window(pane, producer).Run();
        Assert.Equal(["one", "two"], producer.Sends);
        var shown = pane.Shown.ToString();
        Assert.Single(Reasons(shown), r => r.StartsWith("nst: message 1:", StringComparison.Ordinal));
        var first = shown.IndexOf(Answered(1, "answer: one"), StringComparison.Ordinal);
        Assert.True(first >= 0 && first < shown.IndexOf(Answered(2, "answer: two"), StringComparison.Ordinal));
    }

    [Fact]
    public void C8_a_message_still_waiting_when_input_ends_stays_typed_for_the_next_start()
    {
        var producer = new FakeProducer { Down = true };
        Window(new FakePane("hello"), producer).Run();
        Assert.Empty(producer.Sends);
        Assert.Equal(ChatState.Typed, Assert.Single(Journal()).State);
        producer.Down = false;
        var pane = new FakePane();
        Window(pane, producer).Run();
        Assert.Equal(1, producer.Delivered("hello"));
        Assert.Contains(Answered(1, "answer: hello"), pane.Shown.ToString());
    }

    [Fact]
    public void C9_a_gone_session_stops_the_window_with_a_reason_and_keeps_the_message()
    {
        var producer = new FakeProducer { Gone = true };
        var pane = new FakePane("hello", "more");
        Window(pane, producer).Run();
        Assert.Contains("nst up", Assert.Single(Reasons(pane.Shown.ToString())));
        var record = Assert.Single(Journal());
        Assert.Equal(("hello", ChatState.Typed), (record.Text, record.State));
        producer.Gone = false;
        var next = new FakePane();
        Window(next, producer).Run();
        Assert.Equal(["hello"], producer.Sends);
        Assert.Contains(Answered(1, "answer: hello"), next.Shown.ToString());
    }

    [Fact]
    public void C10_the_console_reads_and_writes_utf8_without_a_byte_order_mark()
    {
        using var input = new MemoryStream([.. Encoding.UTF8.GetBytes(Hello + " 👋\r\n"), 0xFF, 0xFE, 0x41, (byte)'\n', .. Encoding.UTF8.GetBytes(Next + "\n")]);
        using var output = new MemoryStream();
        using var pane = new ChatConsole(input, output);
        Assert.Equal(Hello + " 👋", pane.ReadLine());
        Assert.Throws<InvalidOperationException>(() => pane.ReadLine());
        Assert.Equal(Next, pane.ReadLine());
        Assert.Null(pane.ReadLine());
        pane.Write(Next + " ✅");
        Assert.Equal(new UTF8Encoding(false).GetBytes(Next + " ✅"), output.ToArray());
    }

    [Fact]
    public void C10_an_unreadable_line_prints_a_reason_and_the_next_line_is_still_sent()
    {
        var producer = new FakeProducer();
        var pane = new FakePane(FakePane.Unreadable, "after");
        Window(pane, producer).Run();
        Assert.Equal(["after"], producer.Sends);
        Assert.NotEmpty(Reasons(pane.Shown.ToString()));
    }

    [Fact]
    public void C10_input_that_cannot_be_read_prints_a_reason_and_the_lines_before_it_are_still_sent()
    {
        var producer = new FakeProducer();
        var pane = new FakePane("hi") { ReadFails = true };
        Window(pane, producer).Run();
        Assert.Equal(["hi"], producer.Sends);
        var shown = pane.Shown.ToString();
        Assert.Equal(1, Count(shown, Answered(1, "answer: hi")));
        Assert.Single(Reasons(shown), r => r.StartsWith("nst: the chat pane's input cannot be read", StringComparison.Ordinal));
    }

    [Fact]
    public void C11_a_failed_send_is_sent_again_once_the_transcript_shows_it_did_not_arrive()
    {
        var producer = new FakeProducer { FailSends = 1 };
        var pane = new FakePane("hi");
        Window(pane, producer).Run();
        Assert.Equal(["hi", "hi"], producer.Sends);
        Assert.Equal(1, producer.Delivered("hi"));
        Assert.Single(Reasons(pane.Shown.ToString()), r => r.StartsWith("nst: message 1:", StringComparison.Ordinal));
        Assert.Equal(1, Count(pane.Shown.ToString(), Answered(1, "answer: hi")));
    }

    [Fact]
    public void C11_a_failed_send_that_was_queued_anyway_is_not_sent_again()
    {
        var producer = new FakeProducer { FailSends = 1, QueueFailed = true };
        var pane = new FakePane("hi");
        Window(pane, producer).Run();
        Assert.Equal(["hi"], producer.Sends);
        Assert.Equal(1, producer.Delivered("hi"));
        Assert.Contains(Answered(1, "answer: hi"), pane.Shown.ToString());
    }

    [Fact]
    public void C11_a_message_every_send_failed_is_unsent_with_a_reason()
    {
        var producer = new FakeProducer { FailSends = 99 };
        var pane = new FakePane("hi");
        Window(pane, producer).Run();
        Assert.Equal(Limits.SendTries, producer.Sends.Count);
        Assert.Equal(0, producer.Delivered("hi"));
        var record = Assert.Single(Journal());
        Assert.Equal(ChatState.Unsent, record.State);
        Assert.False(string.IsNullOrEmpty(record.Reason));
        Assert.NotEmpty(Reasons(pane.Shown.ToString()));
    }

    [Fact]
    public void C12_no_answer_in_time_prints_a_reason_and_the_window_moves_on()
    {
        var producer = new FakeProducer { Silent = true };
        var pane = new FakePane("slow", "next");
        Window(pane, producer).Run();
        Assert.Equal(["slow", "next"], producer.Sends);
        var reasons = Reasons(pane.Shown.ToString());
        Assert.Contains(reasons, r => r.StartsWith("nst: message 1:", StringComparison.Ordinal));
        Assert.Contains(reasons, r => r.StartsWith("nst: message 2:", StringComparison.Ordinal));
        Assert.All(Journal(), r => Assert.Equal(ChatState.Delivered, r.State));
    }

    [Fact]
    public void C12_a_late_answer_prints_at_the_next_start_under_its_own_id()
    {
        var producer = new FakeProducer { Silent = true };
        Window(new FakePane("slow"), producer).Run();
        producer.Reply("late ✅");
        var pane = new FakePane();
        Window(pane, producer).Run();
        Assert.Equal(["slow"], producer.Sends);
        Assert.Contains(Answered(1, "late ✅"), pane.Shown.ToString());
        Assert.Equal(ChatState.Printed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C13_a_pane_closed_mid_answer_gets_the_whole_answer_at_the_next_start_and_nothing_is_resent()
    {
        var answer = string.Concat(Enumerable.Repeat("abcdefghij", 10));
        var producer = new FakeProducer { Answer = _ => answer };
        Window(new FakePane("hi") { CloseAfterChars = 30 }, producer).Run();
        Assert.Equal(ChatState.Delivered, Assert.Single(Journal()).State);
        var pane = new FakePane();
        Window(pane, producer).Run();
        Assert.Equal(1, Count(pane.Shown.ToString(), Answered(1, answer)));
        Assert.Equal(["hi"], producer.Sends);
        Assert.Equal(ChatState.Printed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C13_a_pane_closed_mid_answer_first_seen_after_the_producer_stopped_leaves_the_message_delivered()
    {
        var answer = string.Concat(Enumerable.Repeat("abcdefghij", 10));
        // The message lands on the second look, the one after the producer is found stopped.
        var producer = new FakeProducer { Answer = _ => answer, LagReads = 2 };
        producer.AfterSend = _ => producer.DownFor = 1;
        Window(new FakePane("hi") { CloseAfterChars = 30 }, producer).Run();
        Assert.Equal(ChatState.Delivered, Assert.Single(Journal()).State);
        var pane = new FakePane();
        Window(pane, producer).Run();
        Assert.Equal(1, Count(pane.Shown.ToString(), Answered(1, answer)));
        Assert.Equal(["hi"], producer.Sends);
        Assert.Equal(ChatState.Printed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C13_an_unknown_messages_late_answer_cut_by_a_closing_pane_prints_whole_at_the_next_start()
    {
        var answer = string.Concat(Enumerable.Repeat("abcdefghij", 100));
        var producer = new FakeProducer { Answer = _ => answer };
        new ChatJournal(JournalFile).Put(new(1, "hi", ChatState.Sent, 0, Session: "a"));
        producer.Land("hi", reads: 60);
        // The unknown line is about 230 characters, so the pane closes inside the answer that follows it.
        var first = new FakePane { HoldMs = 3000, CloseAfterChars = 600 };
        Window(first, producer).Run();
        Assert.Equal(1, UnknownLines(first.Shown.ToString(), 1));
        Assert.Equal(0, Count(first.Shown.ToString(), Answered(1, answer)));
        Assert.Equal(ChatState.Delivered, Assert.Single(Journal()).State);
        var second = new FakePane();
        Window(second, producer).Run();
        Assert.Equal(1, Count(second.Shown.ToString(), Answered(1, answer)));
        Assert.Empty(producer.Sends);
        Assert.Equal(ChatState.Printed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C14_a_producer_that_crashes_after_delivery_leaves_the_message_unanswered_and_unsent_again()
    {
        var producer = new FakeProducer { CrashOnDelivery = true };
        var pane = new FakePane("hi");
        Window(pane, producer).Run();
        var record = Assert.Single(Journal());
        Assert.Equal(ChatState.Unanswered, record.State);
        Assert.False(string.IsNullOrEmpty(record.Reason));
        Assert.Single(Reasons(pane.Shown.ToString()), r => r.StartsWith("nst: message 1:", StringComparison.Ordinal));
        producer.Down = false;
        Window(new FakePane(), producer).Run();
        Assert.Equal(["hi"], producer.Sends);
        Assert.Equal(1, producer.Delivered("hi"));
    }

    [Fact]
    public void C14_a_producer_that_stops_after_a_failed_send_gets_the_message_once_it_runs_again()
    {
        var producer = new FakeProducer { FailSends = 1, DownAfterFailedSend = 3 };
        var pane = new FakePane("hi");
        Window(pane, producer).Run();
        Assert.Equal(1, producer.Delivered("hi"));
        Assert.Contains(Answered(1, "answer: hi"), pane.Shown.ToString());
    }

    [Fact]
    public void C14_a_producer_that_stops_after_a_send_it_never_wrote_gets_the_message_once_it_runs_again()
    {
        var producer = new FakeProducer { LoseSends = 1 };
        producer.AfterSend = _ => { if (producer.Sends.Count == 1) producer.DownFor = 3; };
        var pane = new FakePane("hi");
        Window(pane, producer).Run();
        Assert.Equal(["hi", "hi"], producer.Sends);
        Assert.Equal(1, producer.Delivered("hi"));
        Assert.Equal(1, Count(pane.Shown.ToString(), Answered(1, "answer: hi")));
        Assert.Equal(ChatState.Printed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C14_a_delivered_message_from_another_producer_session_ends_unanswered_and_holds_no_new_message()
    {
        new ChatJournal(JournalFile).Put(new(1, "hi", ChatState.Delivered, 0, Session: "a"));
        var producer = new FakeProducer { Session = "b" };
        var pane = new FakePane("next");
        var limits = Limits with { AnswerMs = 10_000 };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Window(pane, producer, limits).Run();
        Assert.True(clock.ElapsedMilliseconds < limits.AnswerMs, $"the window took {clock.ElapsedMilliseconds} ms");
        Assert.Equal(["next"], producer.Sends);
        Assert.Contains(Answered(2, "answer: next"), pane.Shown.ToString());
        var records = Journal();
        Assert.Equal((ChatState.Unanswered, "the producer's session changed after the message reached it; it is not sent again"), (records[0].State, records[0].Reason));
        Assert.Single(Reasons(pane.Shown.ToString()), r => r.StartsWith("nst: message 1: the producer's session changed", StringComparison.Ordinal));
        Assert.Equal((ChatState.Printed, "b"), (records[1].State, records[1].Session));
    }

    [Fact]
    public void C14_a_late_message_from_another_producer_session_never_takes_an_answer_of_the_new_session()
    {
        var producer = new FakeProducer { Silent = true };
        // Message 1 waited its limit in session a; the producer comes back in session b before message 2 is delivered.
        var pane = new FakePane("hi", "hi")
        {
            HoldMs = 500,
            AfterWrite = text =>
            {
                if (!text.StartsWith("nst: message 1: no answer", StringComparison.Ordinal)) return;
                producer.Switch("b");
                producer.Silent = false;
            },
        };
        Window(pane, producer).Run();
        Assert.Equal(["hi", "hi"], producer.Sends);
        var shown = pane.Shown.ToString();
        Assert.Equal(0, Count(shown, "producer [1]:"));
        Assert.Equal(1, Count(shown, Answered(2, "answer: hi")));
        var records = Journal();
        Assert.Equal((ChatState.Unanswered, "the producer's session changed after the message reached it; it is not sent again"), (records[0].State, records[0].Reason));
        Assert.Equal((ChatState.Printed, "b"), (records[1].State, records[1].Session));
    }

    [Fact]
    public void C14_a_sent_message_whose_producer_comes_back_in_another_session_is_sent_there_and_never_takes_an_answer_at_its_old_mark()
    {
        // The message never reaches session a; session b already holds an equal message and a reply to it at a's mark.
        var producer = new FakeProducer { LagReads = 1000 };
        producer.AfterSend = text =>
        {
            if (producer.Session == "b") return;
            producer.Switch("b");
            producer.Answer = _ => "b's earlier reply";
            producer.Record("hi");
            producer.Answer = t => "answer: " + t;
            producer.LagReads = 0;
        };
        var pane = new FakePane("hi");
        Window(pane, producer).Run();
        Assert.Equal(["hi", "hi"], producer.Sends);
        var shown = pane.Shown.ToString();
        Assert.Equal(0, Count(shown, "b's earlier reply"));
        Assert.Equal(1, Count(shown, Answered(1, "answer: hi")));
        var record = Assert.Single(Journal());
        Assert.Equal((ChatState.Printed, "b", 2L), (record.State, record.Session, record.Mark));
    }

    /// <summary>The one line that shows message id as unknown.</summary>
    static int UnknownLines(string shown, long id) => Reasons(shown).Count(r => r.StartsWith($"nst: message {id}: unknown:", StringComparison.Ordinal));

    [Fact]
    public void C15_a_message_tried_in_another_producer_session_is_unknown_and_is_not_sent_again()
    {
        // At mark 0 in session b's transcript stands an earlier "hi", which is not the message session a was sent.
        var producer = new FakeProducer { Session = "b" };
        producer.Record("hi");
        new ChatJournal(JournalFile).Put(new(1, "hi", ChatState.Sent, 0, Session: "a"));
        var pane = new FakePane("next");
        Window(pane, producer).Run();
        Assert.Equal(["next"], producer.Sends);
        var shown = pane.Shown.ToString();
        Assert.Equal(0, Count(shown, Answered(1, "answer: hi")));
        Assert.Equal(1, UnknownLines(shown, 1));
        Assert.Contains(Reasons(shown), r => r.StartsWith("nst: message 1:", StringComparison.Ordinal) && r.Contains("session", StringComparison.Ordinal));
        Assert.Contains(Answered(2, "answer: next"), shown);
        var record = Journal()[0];
        Assert.Equal((ChatState.Unknown, 0L, "a"), (record.State, record.Mark, record.Session));
        Assert.False(string.IsNullOrEmpty(record.Reason));
    }

    [Fact]
    public void C15_crash_point_1_before_the_send_the_message_is_journaled_as_tried_and_is_unknown_at_the_next_start_and_never_sent()
    {
        // The window dies after it journaled the send as tried and before agent prompt ran.
        var producer = new FakeProducer { OnSend = _ => throw new Died() };
        Assert.Throws<Died>(() => Window(new FakePane("hi"), producer).Run());
        var tried = Assert.Single(Journal());
        Assert.True(tried is { State: ChatState.Typed, Mark: >= 0, Session: "a" }, $"the journal holds {tried}");
        producer.OnSend = null;
        var pane = new FakePane();
        Window(pane, producer).Run();
        Assert.Empty(producer.Sends);
        Assert.Equal(0, producer.Delivered("hi"));
        Assert.Equal(1, UnknownLines(pane.Shown.ToString(), 1));
        Assert.Equal(0, Count(pane.Shown.ToString(), "producer [1]:"));
        Assert.Equal(ChatState.Unknown, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C15_crash_point_2_right_after_the_send_the_message_reaches_the_transcript_once_and_its_answer_prints_once()
    {
        // agent prompt returned and the window died before it journaled Sent; the busy agent writes the prompt a little later.
        var producer = new FakeProducer { LagReads = 5 };
        producer.AfterSend = _ => throw new Died();
        Assert.Throws<Died>(() => Window(new FakePane("hi"), producer).Run());
        var tried = Assert.Single(Journal());
        Assert.True(tried is { State: ChatState.Typed, Mark: >= 0 }, $"the journal holds {tried}");
        producer.AfterSend = null;
        var pane = new FakePane();
        Window(pane, producer).Run();
        Assert.Equal(["hi"], producer.Sends);
        Assert.Equal(1, producer.Delivered("hi"));
        Assert.Equal(1, Count(pane.Shown.ToString(), Answered(1, "answer: hi")));
        Assert.Equal(0, UnknownLines(pane.Shown.ToString(), 1));
        Assert.Equal(ChatState.Printed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C15_crash_point_3_right_after_the_transcript_match_the_answer_prints_once_at_the_next_start_and_nothing_is_resent()
    {
        var producer = new FakeProducer { Silent = true };
        // The first call after the journal took the match is the window's next step, so dying there is dying right after it.
        producer.OnCall = () => { if (Journal() is [{ State: ChatState.Delivered }]) throw new Died(); };
        var first = new FakePane("hi");
        Assert.Throws<Died>(() => Window(first, producer).Run());
        producer.OnCall = null;
        producer.Silent = false;
        producer.Reply("answer: hi");
        var second = new FakePane();
        Window(second, producer).Run();
        Assert.Equal(["hi"], producer.Sends);
        Assert.Equal(1, producer.Delivered("hi"));
        Assert.Equal(1, Count(first.Shown.ToString() + second.Shown, Answered(1, "answer: hi")));
        Assert.Equal(0, UnknownLines(first.Shown.ToString() + second.Shown, 1));
        Assert.Equal(ChatState.Printed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C15_crash_point_4_right_after_the_print_the_next_start_shows_the_answer_once_and_nothing_is_resent()
    {
        var producer = new FakeProducer();
        // The answer reached the pane, and the window died before it journaled Printed.
        var first = new FakePane("hi") { AfterWrite = text => { if (text.StartsWith("producer [1]:", StringComparison.Ordinal)) throw new Died(); } };
        Assert.Throws<Died>(() => Window(first, producer).Run());
        Assert.Equal(1, Count(first.Shown.ToString(), Answered(1, "answer: hi")));
        var second = new FakePane();
        Window(second, producer).Run();
        Assert.Equal(["hi"], producer.Sends);
        Assert.Equal(1, producer.Delivered("hi"));
        Assert.Equal(1, Count(second.Shown.ToString(), Answered(1, "answer: hi")));
        Assert.Equal(ChatState.Printed, Assert.Single(Journal()).State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void C15_a_window_reopened_while_a_sent_message_is_not_yet_in_the_transcript_never_sends_it_again(bool lands)
    {
        var producer = new FakeProducer();
        new ChatJournal(JournalFile).Put(new(1, "hi", ChatState.Sent, 0, Session: "a"));
        if (lands) producer.Land("hi", reads: 5);
        var pane = new FakePane();
        Window(pane, producer).Run();
        Assert.Empty(producer.Sends);
        Assert.Equal(lands ? 1 : 0, producer.Delivered("hi"));
        var shown = pane.Shown.ToString();
        Assert.Equal(lands ? 1 : 0, Count(shown, Answered(1, "answer: hi")));
        Assert.Equal(lands ? 0 : 1, UnknownLines(shown, 1));
        Assert.Equal(lands ? ChatState.Printed : ChatState.Unknown, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C15_an_unknown_message_that_reaches_the_transcript_later_while_the_window_runs_prints_its_answer_once()
    {
        var producer = new FakeProducer();
        new ChatJournal(JournalFile).Put(new(1, "hi", ChatState.Sent, 0, Session: "a"));
        producer.Land("hi", reads: 60);
        var pane = new FakePane { HoldMs = 3000 };
        Window(pane, producer).Run();
        Assert.Empty(producer.Sends);
        Assert.Equal(1, producer.Delivered("hi"));
        var shown = pane.Shown.ToString();
        Assert.Equal(1, UnknownLines(shown, 1));
        Assert.Equal(1, Count(shown, Answered(1, "answer: hi")));
        Assert.True(shown.IndexOf("nst: message 1: unknown:", StringComparison.Ordinal) < shown.IndexOf(Answered(1, "answer: hi"), StringComparison.Ordinal));
        var record = Assert.Single(Journal());
        Assert.Equal((ChatState.Printed, null), (record.State, record.Reason));
    }

    [Fact]
    public void C15_the_journal_is_one_json_file_holding_each_messages_last_record()
    {
        var journal = new ChatJournal(JournalFile);
        journal.Put(new(1, Hello + " 👋", ChatState.Typed, 0));
        journal.Put(new(1, Hello + " 👋", ChatState.Sent, 0));
        journal.Put(new(2, "two", ChatState.Typed, 2, Session: "s-1"));
        Assert.Equal([JournalFile], Directory.GetFiles(root));
        Assert.NotNull(Settings.Json(File.ReadAllText(JournalFile)));
        Assert.Equal([new ChatRecord(1, Hello + " 👋", ChatState.Sent, 0), new ChatRecord(2, "two", ChatState.Typed, 2, Session: "s-1")], Journal());
    }

    [Fact]
    public void C15_every_message_is_journaled_before_it_is_sent()
    {
        IReadOnlyList<ChatRecord>? seen = null;
        var producer = new FakeProducer();
        producer.OnSend = _ => seen = Journal();
        Window(new FakePane("hi"), producer).Run();
        // The mark and its session, journaled before agent prompt runs, are the record that a send was tried.
        var tried = Assert.Single(seen!);
        Assert.Equal(("hi", ChatState.Typed, "a"), (tried.Text, tried.State, tried.Session));
        Assert.True(tried.Mark >= 0);
    }

    [Fact]
    public void C15_the_next_start_resumes_open_messages_in_id_order_before_any_message_typed_since()
    {
        var producer = new FakeProducer();
        producer.Record("b");
        producer.Record("c");
        var journal = new ChatJournal(JournalFile);
        journal.Put(new(1, "b", ChatState.Sent, 0));
        journal.Put(new(2, "c", ChatState.Delivered, 2));
        journal.Put(new(3, "a", ChatState.Typed, -1));
        var pane = new FakePane("new");
        Window(pane, producer).Run();
        Assert.Equal(["a", "new"], producer.Sends);
        var shown = pane.Shown.ToString();
        var at = new[] { "b", "c", "a", "new" }.Select((t, i) => shown.IndexOf(Answered(i + 1, "answer: " + t), StringComparison.Ordinal)).ToList();
        Assert.All(at, i => Assert.True(i >= 0));
        Assert.Equal(at.Order(), at);
        Assert.Equal([1L, 2, 3, 4], Journal().Select(r => r.Id));
        Assert.All(Journal(), r => Assert.Equal(ChatState.Printed, r.State));
    }

    [Theory]
    [InlineData("down")]
    [InlineData("send")]
    [InlineData("queued")]
    [InlineData("silent")]
    [InlineData("pane")]
    [InlineData("crash")]
    [InlineData("gone")]
    public void C16_each_step_fails_in_turn_and_no_message_is_delivered_twice(string step)
    {
        var producer = new FakeProducer();
        var first = new FakePane("hi") { CloseAfterChars = step == "pane" ? 20 : null };
        Break(producer, step);
        Window(first, producer).Run();
        Mend(producer, step);
        var second = new FakePane("again");
        Window(second, producer).Run();
        Assert.Equal(1, producer.Delivered("hi"));
        Assert.Equal(1, producer.Delivered("again"));
        var shown = first.Shown.ToString() + second.Shown;
        Assert.Equal(step == "crash" ? 0 : 1, Count(shown, step == "silent" ? "late answer" : "answer: hi"));
        Assert.Equal(1, Count(shown, Answered(2, "answer: again")));
    }

    [Fact]
    public void C16_a_message_the_busy_producer_queued_into_its_running_turn_prints_its_answer_once_and_is_not_sent_again()
    {
        var producer = new QueuingProducer(Path.Combine(root, "t.jsonl"));
        var first = new FakePane("hi");
        Window(first, producer).Run();
        var second = new FakePane();
        Window(second, producer).Run();
        Assert.Equal(["hi"], producer.Sends);
        Assert.Equal(1, Count(first.Shown.ToString() + second.Shown, Answered(1, "answer: hi")));
        Assert.Equal(ChatState.Printed, Assert.Single(Journal()).State);
    }

    [Fact]
    public void C16_a_delivered_message_the_transcript_no_longer_shows_is_not_sent_again()
    {
        new ChatJournal(JournalFile).Put(new(1, "hi", ChatState.Delivered, 0, Session: "a"));
        var producer = new FakeProducer { DownFor = 3 };
        var pane = new FakePane { HoldMs = 500 };
        Window(pane, producer).Run();
        Assert.Empty(producer.Sends);
        Assert.Contains("nst: message 1: the producer is not running; the message is looked for in its transcript once it runs, and is not sent again", Reasons(pane.Shown.ToString()));
        Assert.DoesNotContain(Reasons(pane.Shown.ToString()), r => r.Contains("sent once it runs", StringComparison.Ordinal));
        Assert.Single(Reasons(pane.Shown.ToString()), r => r.StartsWith(
            "nst: message 1: the journal shows the producer took it but its transcript no longer holds it", StringComparison.Ordinal));
        Assert.Equal(ChatState.Unanswered, Assert.Single(Journal()).State);
    }

    /// <summary>A producer busy with a turn of its own: the agent writes what it is sent the way it writes a prompt that
    /// arrives mid-turn, as queue lines and an attachment and no user line, and answers inside that turn.</summary>
    sealed class QueuingProducer(string file) : IProducerLink
    {
        readonly Transcript transcript = new(file);

        public List<string> Sends { get; } = [];

        public bool Running() => true;

        public string? Session => "s-1";

        public void Send(string text)
        {
            Sends.Add(text);
            ChatLinkTests.Append(file, [ChatLinkTests.Block("busy", "tool_use", "text", "on another report"), .. ChatLinkTests.Queued(text),
                ChatLinkTests.Block("done", "end_turn", "text", "answer: " + text), ChatLinkTests.Bookkeeping()]);
        }

        public long End() => transcript.End();

        public IReadOnlyList<TranscriptEntry> After(long position) => transcript.After(position);
    }

    [Fact]
    public void C17_every_answer_prints_in_the_pane_under_its_id_in_message_order()
    {
        var producer = new FakeProducer();
        var pane = new FakePane("one", "two", "three");
        Window(pane, producer).Run();
        Assert.Equal(["one", "two", "three"], producer.Sends);
        Assert.Equal(Answered(1, "answer: one") + Answered(2, "answer: two") + Answered(3, "answer: three"), pane.Shown.ToString());
    }

    [Fact]
    public void C17_a_late_answer_that_lands_with_the_next_answer_prints_first()
    {
        var producer = new FakeProducer { Silent = true };
        // Message 1 waited its limit; its answer lands just before message 2 and its answer.
        producer.OnSend = text =>
        {
            if (text != "two") return;
            producer.Reply("answer: one");
            producer.Silent = false;
        };
        var pane = new FakePane("one", "two") { HoldMs = 500 };
        Window(pane, producer, Limits with { AnswerMs = 100 }).Run();
        Assert.Equal(["one", "two"], producer.Sends);
        var shown = pane.Shown.ToString();
        var first = shown.IndexOf(Answered(1, "answer: one"), StringComparison.Ordinal);
        var second = shown.IndexOf(Answered(2, "answer: two"), StringComparison.Ordinal);
        Assert.True(first >= 0 && second >= 0 && first < second, $"the pane shows:\n{shown}");
    }

    [Fact]
    public void C17_a_late_answer_written_between_its_check_and_the_next_answers_read_still_prints_first()
    {
        var producer = new FakeProducer { Silent = true };
        var calls = -1;
        producer.AfterSend = text => { if (text == "two") calls = 0; };
        // Both replies land after Late() read message 1 and before Answer reads message 2.
        producer.OnCall = () =>
        {
            if (calls < 0 || ++calls != 2) return;
            producer.Reply("answer: one", owner: 0);
            producer.Reply("answer: two", owner: 1);
        };
        var pane = new FakePane("one", "two") { HoldMs = 500 };
        Window(pane, producer, Limits with { AnswerMs = 100 }).Run();
        var shown = pane.Shown.ToString();
        var first = shown.IndexOf(Answered(1, "answer: one"), StringComparison.Ordinal);
        var second = shown.IndexOf(Answered(2, "answer: two"), StringComparison.Ordinal);
        Assert.True(first >= 0 && second >= 0 && first < second, $"the pane shows:\n{shown}");
    }

    [Fact]
    public void C17_late_answers_that_land_together_while_the_window_idles_print_in_message_order()
    {
        var producer = new FakeProducer { Silent = true };
        var calls = -1;
        // Both replies land between two reads of one idle pass over the messages that waited their limit.
        producer.OnCall = () =>
        {
            if (calls < 0 || ++calls != 2) return;
            producer.Reply("answer: one", owner: 0);
            producer.Reply("answer: two", owner: 1);
        };
        var pane = new FakePane("one", "two")
        {
            HoldMs = 1000,
            AfterWrite = text => { if (text.StartsWith("nst: message 2: no answer", StringComparison.Ordinal)) calls = 0; },
        };
        Window(pane, producer, Limits with { AnswerMs = 100 }).Run();
        var shown = pane.Shown.ToString();
        var first = shown.IndexOf(Answered(1, "answer: one"), StringComparison.Ordinal);
        var second = shown.IndexOf(Answered(2, "answer: two"), StringComparison.Ordinal);
        Assert.True(first >= 0 && second >= 0 && first < second, $"the pane shows:\n{shown}");
    }

    [Theory]
    [InlineData("long")]
    [InlineData("control")]
    [InlineData("unreadable")]
    [InlineData("down")]
    [InlineData("gone")]
    [InlineData("allsends")]
    [InlineData("silent")]
    [InlineData("crash")]
    public void C18_every_failure_prints_a_reason_line_in_the_pane(string failure)
    {
        var producer = new FakeProducer();
        var line = failure switch { "long" => new string('a', 11), "control" => "a\u001bb", "unreadable" => FakePane.Unreadable, _ => "hi" };
        Break(producer, failure);
        var pane = new FakePane(line);
        Window(pane, producer, Limits with { MessageMax = 10 }).Run();
        Assert.NotEmpty(Reasons(pane.Shown.ToString()));
    }

    [Theory]
    [InlineData("down")]
    [InlineData("send")]
    [InlineData("allsends")]
    [InlineData("queued")]
    [InlineData("silent")]
    [InlineData("pane")]
    [InlineData("crash")]
    [InlineData("gone")]
    public void C19_after_any_failure_and_the_next_start_every_accepted_message_is_still_in_the_journal(string step)
    {
        const string said = Hello + " 👋 first";
        var producer = new FakeProducer();
        Break(producer, step);
        Window(new FakePane(said) { CloseAfterChars = step == "pane" ? 20 : null }, producer).Run();
        Mend(producer, step);
        Window(new FakePane("second\\", "line"), producer).Run();
        var records = Journal();
        Assert.Equal([(1L, said), (2L, "second\nline")], records.Select(r => (r.Id, r.Text)));
        Assert.All(records, r => Assert.True(
            r.State is ChatState.Printed or ChatState.Typed or ChatState.Sent or ChatState.Delivered
            || r.State is ChatState.Unanswered or ChatState.Unsent or ChatState.Unknown && !string.IsNullOrEmpty(r.Reason)));
        Assert.Equal(ChatState.Printed, records[1].State);
    }

    /// <summary>Makes one step of the producer fail.</summary>
    static void Break(FakeProducer producer, string step)
    {
        switch (step)
        {
            case "down": producer.Down = true; break;
            case "send": producer.FailSends = 1; break;
            case "allsends": producer.FailSends = 99; break;
            case "queued": producer.FailSends = 1; producer.QueueFailed = true; break;
            case "silent": producer.Silent = true; break;
            case "crash": producer.CrashOnDelivery = true; break;
            case "gone": producer.Gone = true; break;
        }
    }

    /// <summary>Mends what Break broke, as a restarted producer or session would; a silent producer answers late.</summary>
    static void Mend(FakeProducer producer, string step)
    {
        producer.Down = producer.Gone = producer.Silent = false;
        producer.FailSends = 0;
        if (step == "silent") producer.Reply("late answer");
    }
}

/// <summary>A scripted chat pane: the lines it types, everything written to it, and a close after so many characters.</summary>
sealed class FakePane(params string[] lines) : IChatPane
{
    /// <summary>A line that reads as bytes that are not UTF-8.</summary>
    public const string Unreadable = "\uffff unreadable";

    readonly Queue<string> typed = new(lines);

    bool closed;

    public StringBuilder Shown { get; } = new();

    /// <summary>When set, the pane takes this many characters in all, then closes.</summary>
    public int? CloseAfterChars { get; init; }

    /// <summary>Runs after each write has reached the pane.</summary>
    public Action<string>? AfterWrite { get; init; }

    /// <summary>How long input goes on, typing nothing, after the last line, as an owner who has not typed yet.</summary>
    public int HoldMs { get; init; }

    /// <summary>When set, a read after the last line throws, as a console whose input broke.</summary>
    public bool ReadFails { get; init; }

    public string? ReadLine()
    {
        if (!typed.TryDequeue(out var line))
        {
            if (ReadFails) throw new IOException("the handle is invalid");
            if (HoldMs > 0) Thread.Sleep(HoldMs);
            return null;
        }
        return line == Unreadable ? throw new InvalidOperationException("the line holds bytes that are not UTF-8") : line;
    }

    public void Write(string text)
    {
        if (closed) throw new IOException("the pane is closed");
        if (CloseAfterChars is { } most && Shown.Length + text.Length > most)
        {
            Shown.Append(text, 0, most - Shown.Length);
            closed = true;
            throw new IOException("the pane closed");
        }
        Shown.Append(text);
        AfterWrite?.Invoke(text);
    }
}

/// <summary>A producer agent in memory: a transcript, and switches that make each step fail.</summary>
sealed class FakeProducer : IProducerLink
{
    readonly List<TranscriptEntry> transcript = [];

    /// <summary>A message the producer took that reaches its transcript only after so many more reads of it.</summary>
    (string Text, int Reads)? landing;

    /// <summary>Every text Send was handed, in order, the failed sends among them.</summary>
    public List<string> Sends { get; } = [];

    public Func<string, string> Answer { get; set; } = text => "answer: " + text;

    public Action<string>? OnSend { get; set; }

    /// <summary>Runs once a send has returned, as herdr answering that it wrote the prompt.</summary>
    public Action<string>? AfterSend { get; set; }

    /// <summary>Runs at the start of every call the window makes.</summary>
    public Action? OnCall { get; set; }

    /// <summary>When above zero, a successful send reaches the transcript only after this many reads of it, as an agent
    /// busy with a turn writes a prompt it took later.</summary>
    public int LagReads { get; set; }

    /// <summary>Running answers false this many times first.</summary>
    public int DownFor { get; set; }

    /// <summary>Running answers false until this is cleared.</summary>
    public bool Down { get; set; }

    /// <summary>This many sends fail.</summary>
    public int FailSends { get; set; }

    /// <summary>A failing send still reaches the transcript.</summary>
    public bool QueueFailed { get; set; }

    /// <summary>After a failing send, Running answers false this many times.</summary>
    public int DownAfterFailedSend { get; set; }

    /// <summary>This many successful sends never reach the transcript, as a prompt the agent lost when it stopped.</summary>
    public int LoseSends { get; set; }

    /// <summary>Messages reach the transcript, but no answer comes.</summary>
    public bool Silent { get; set; }

    /// <summary>The next message reaches the transcript, then the producer stops before it answers.</summary>
    public bool CrashOnDelivery { get; set; }

    /// <summary>Every call throws SessionGone.</summary>
    public bool Gone { get; set; }

    /// <summary>The agent session the producer runs, whose transcript this is.</summary>
    public string? Session { get; set; } = "a";

    /// <summary>How many user entries in the transcript hold text.</summary>
    public int Delivered(string text) => transcript.Count(e => e.Role == "user" && e.Text == text);

    void Present()
    {
        if (Gone) throw new SessionGone("the agents' session is gone");
        OnCall?.Invoke();
    }

    /// <summary>The producer comes back in another agent session, whose transcript starts empty.</summary>
    public void Switch(string session)
    {
        Session = session;
        transcript.Clear();
        landing = null;
    }

    /// <summary>Puts text in the transcript, as Record does, after reads more reads of it.</summary>
    public void Land(string text, int reads) => landing = (text, reads);

    public bool Running()
    {
        Present();
        if (DownFor > 0) { DownFor--; return false; }
        return !Down;
    }

    public void Send(string text)
    {
        Present();
        OnSend?.Invoke(text);
        Sends.Add(text);
        if (FailSends > 0)
        {
            FailSends--;
            if (QueueFailed) Record(text);
            DownFor += DownAfterFailedSend;
            throw new InvalidOperationException("herdr agent prompt: exit 1 timeout");
        }
        if (LoseSends > 0) LoseSends--;
        else if (LagReads > 0) Land(text, LagReads);
        else Record(text);
        AfterSend?.Invoke(text);
    }

    /// <summary>Puts text in the transcript as the owner's message and, unless silent or crashing, the answer after it.</summary>
    public void Record(string text)
    {
        transcript.Add(new(transcript.Count, "user", text, false));
        if (CrashOnDelivery) { CrashOnDelivery = false; Down = true; return; }
        if (!Silent) Reply(Answer(text));
    }

    /// <summary>Puts an answer that ends the producer's turn in the transcript.</summary>
    public void Reply(string answer, long? owner = null) => transcript.Add(new(transcript.Count, "assistant", answer, true, owner));

    public long End()
    {
        Present();
        return transcript.Count;
    }

    public IReadOnlyList<TranscriptEntry> After(long position)
    {
        Present();
        if (landing is { } l)
        {
            landing = l.Reads <= 1 ? null : (l.Text, l.Reads - 1);
            if (landing is null) Record(l.Text);
        }
        return transcript.Skip((int)position).ToList();
    }
}

/// <summary>The chat window's process dying at one point of its work: thrown by a fake, it is caught nowhere in the window, so
/// nothing after that point runs and the journal on disk is all the next start has.</summary>
sealed class Died() : Exception("the chat window's process died here");
