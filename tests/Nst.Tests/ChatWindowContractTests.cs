using System.Text;
using Xunit;

namespace Nst.Tests;

/// <summary>The chat window keeps contracts/chat-window.md: one test or more per clause, named by its id, with Herdr and the producer faked.</summary>
public sealed partial class ChatWindowContractTests : IDisposable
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

    /// <summary>The producer's answer reaches chat however many tool steps came before it, also when keys already standing in
    /// its input line went in front of the message, as at 18:28.</summary>
    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "")]
    [InlineData(5, "")]
    [InlineData(3, "\uB294")]
    public void An_answer_after_tool_steps_prints_in_chat(int steps, string stray)
    {
        var producer = new FakeProducer { ToolSteps = steps, StrayKeys = stray };
        var pane = new FakePane("what is order 3 doing?");
        Window(pane, producer).Run();
        Assert.Contains(Answered(1, "answer: what is order 3 doing?"), pane.Shown.ToString());
        Assert.Equal(ChatState.Printed, Assert.Single(Journal()).State);
    }
}
