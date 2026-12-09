using Xunit;

namespace Nst.Tests;

/// <summary>The contract's failure clauses: a failed send (C11), no answer in time (C12), a closing pane (C13) and a stopped producer (C14).</summary>
public sealed partial class ChatWindowContractTests
{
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
        // The owner types nothing until the transcript read that lands the message, however slow the reads before it are.
        var first = new FakePane { HoldUntil = ("the read that lands the message", () => producer.Landed), CloseAfterChars = 600 };
        Window(first, producer).Run();
        Assert.True(first.HoldFailure is null, first.HoldFailure);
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
    public void C14_a_delivered_message_resumed_before_the_producer_is_found_never_takes_an_answer_of_the_session_it_is_found_in()
    {
        new ChatJournal(JournalFile).Put(new(1, "hi", ChatState.Delivered, 0, Session: "a"));
        // The window starts while the producer cannot be found; the first read of its transcript finds it in session b,
        // whose transcript holds the same text, as the owner typed it again in the producer's pane, and its answer.
        var producer = new FakeProducer { Session = null, FoundAs = "b", DownFor = 1 };
        producer.Record("hi");
        var pane = new FakePane();
        Window(pane, producer).Run();
        var record = Assert.Single(Journal());
        Assert.Equal((ChatState.Unanswered, "the producer's session changed after the message reached it; it is not sent again"), (record.State, record.Reason));
        Assert.Equal(0, Count(pane.Shown.ToString(), "producer [1]:"));
        Assert.Empty(producer.Sends);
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
}
