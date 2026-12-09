using Xunit;

namespace Nst.Tests;

/// <summary>The contract's journal and recovery clause (C15).</summary>
public sealed partial class ChatWindowContractTests
{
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
        // The owner types nothing until the transcript read that lands the message, however slow the reads before it are.
        var pane = new FakePane { HoldUntil = ("the read that lands the message", () => producer.Landed) };
        Window(pane, producer).Run();
        Assert.True(pane.HoldFailure is null, pane.HoldFailure);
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
}
