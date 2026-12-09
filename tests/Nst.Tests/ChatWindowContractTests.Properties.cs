using Xunit;

namespace Nst.Tests;

/// <summary>The contract's properties: at most once (C16), same pane in order (C17), a reason for every failure (C18) and nothing lost (C19).</summary>
public sealed partial class ChatWindowContractTests
{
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
            // The owner types nothing until the next idle pass has read message 2 again after the replies landed, however
            // slow the reads are: the first pass reads 2 then 1, the replies landing on that second read.
            HoldUntil = ("the third read after message 2 waited its limit", () => Volatile.Read(ref calls) >= 3),
            AfterWrite = text => { if (text.StartsWith("nst: message 2: no answer", StringComparison.Ordinal)) calls = 0; },
        };
        Window(pane, producer, Limits with { AnswerMs = 100 }).Run();
        Assert.True(pane.HoldFailure is null, pane.HoldFailure);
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
