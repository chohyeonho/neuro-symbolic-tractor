using System.Globalization;
using System.Net.Http;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The case of contracts/said-vs-answer.md: his lines of 12-08 19:35 and 12-09 01:39 and the reading that ignored
/// the first, in English and in meaning only.</summary>
static class SaidCase
{
    /// <summary>His line the session was shown at 01:41, as the hippocampus writes it.</summary>
    public const string Shown = "[12-08 19:35] Didn't we decide to move whatever can move out of the Unity tests to somewhere else?";

    /// <summary>His newest line, 01:39.</summary>
    public const string Newest = "189 EditMode tests? Do you think that number makes sense?";

    /// <summary>The reading that ignored the shown line.</summary>
    public const string Wrong = "Too many tests, so I will cut them.";

    /// <summary>A reading that keeps the shown line: he meant to move the tests out of the editor.</summary>
    public const string Right = "Most of them need no editor, so I will move those out of the Unity EditMode tests.";

    /// <summary>A line of his about something else.</summary>
    public const string Unrelated = "[12-08 21:49] Which folder does the build log stay in?";
}

/// <summary>contracts/said-vs-answer.md, one test or more per clause, named by its id, with Jev and his lines faked.</summary>
public sealed class SaidContractTests : IDisposable
{
    /// <summary>This test's own folder, named by the time it was made and deleted when the test ends; the journal lives here.</summary>
    readonly string root = Directory.CreateTempSubdirectory($"nst-said-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>His related lines from a list; it can be made to throw, and keeps what it was asked.</summary>
    sealed class FakeLines : IHisLines
    {
        public string[] Lines = [SaidCase.Shown];
        public Exception? Fault;
        public readonly List<(string HisLine, string Reply)> Asked = [];

        public IReadOnlyList<string> For(string hisLine, string reply)
        {
            Asked.Add((hisLine, reply));
            return Fault is not null ? throw Fault : Lines;
        }
    }

    /// <summary>A Jev that keeps every request and gives question i the probability P(i), unless Reply says otherwise.</summary>
    sealed class FakeTransport : IJevTransport
    {
        public readonly List<(JsonObject Request, string Key)> Sent = [];
        public Func<JsonObject, string>? Reply;
        public Func<int, double> P = _ => 0.9;

        public string Send(string request, string key)
        {
            var body = JsonNode.Parse(request)!.AsObject();
            Sent.Add((body, key));
            return Reply is not null ? Reply(body) : Answer(body, P);
        }

        public static string Answer(JsonObject request, Func<int, double> p) => new JsonObject
        {
            ["answers"] = new JsonObject(request["questions"]!.AsObject().Select((q, i) => KeyValuePair.Create(q.Key, (JsonNode?)new JsonObject { ["noul"] = p(i) }))),
        }.ToJsonString();
    }

    /// <summary>A check over fakes; one SaidCheck for the rig's life, so a later reply sees whatever an earlier one left.</summary>
    sealed class Rig
    {
        public static readonly double Floor = double.Parse(Settings.Value("JevFitFloor"), CultureInfo.InvariantCulture);

        public readonly FakeLines Lines = new();
        public readonly FakeTransport Transport = new();
        public string? Key = "test-key";
        SaidCheck? check;

        public SaidCheck Check => check ??= new(Lines, new Jev(Transport, "jev-test", () => Key), Floor);

        public string? Refusal(string reply = SaidCase.Wrong) => Check.Refusal(SaidCase.Newest, reply);
    }

    static string[] Questions(JsonObject request) => [.. request["questions"]!.AsObject().Select(q => q.Key)];

    [Fact]
    public void Case_a_reply_that_reads_his_test_count_as_cut_them_against_his_shown_line_is_refused_with_that_line_quoted()
    {
        var rig = new Rig();
        var why = rig.Refusal(SaidCase.Wrong);
        Assert.NotNull(why);
        Assert.Contains(SaidCase.Shown, why);
        Assert.Contains(SaidCase.Newest, why);
    }

    [Fact]
    public void Case_a_reply_that_reads_it_as_moving_the_tests_out_of_the_editor_goes_out()
    {
        var rig = new Rig();
        rig.Transport.P = _ => 0.1;
        Assert.Null(rig.Refusal(SaidCase.Right));
    }

    [Fact]
    public void S2_no_related_line_lets_the_reply_go_out_without_asking_jev()
    {
        var rig = new Rig();
        rig.Lines.Lines = [];
        Assert.Null(rig.Refusal());
        Assert.Empty(rig.Transport.Sent);
    }

    [Fact]
    public void S3_one_request_one_case_per_related_line_in_order_asking_whether_the_reading_contradicts_or_ignores_it()
    {
        var rig = new Rig();
        rig.Lines.Lines = [SaidCase.Shown, SaidCase.Unrelated];
        rig.Transport.P = _ => 0.1;
        Assert.Null(rig.Refusal());
        Assert.Equal([(SaidCase.Newest, SaidCase.Wrong)], rig.Lines.Asked);
        var (request, key) = Assert.Single(rig.Transport.Sent);
        Assert.Equal("test-key", key);
        Assert.Equal("jev-test", (string)request["model"]!);
        Assert.Equal(["c0", "c1"], Questions(request));
        var state = (string)request["state"]!;
        Assert.Contains(SaidCase.Newest, state);
        Assert.Contains(SaidCase.Wrong, state);
        Assert.Contains($"Case 0\nProblem: His newest line: {SaidCase.Newest}\nThe reply to it: {SaidCase.Wrong}\nRetrieved knowledge:\n- {SaidCase.Shown}\n\nCase 1\n", state);
        Assert.EndsWith($"Retrieved knowledge:\n- {SaidCase.Unrelated}\n\n", state);
        Assert.All(request["questions"]!.AsObject(), q => Assert.Contains("contradicts or ignores", (string)q.Value!["instructions"]!));
    }

    [Fact]
    public void S4_a_probability_at_the_floor_refuses_and_one_just_below_it_goes_out()
    {
        var at = new Rig();
        at.Transport.P = _ => Rig.Floor;
        Assert.NotNull(at.Refusal());
        var below = new Rig();
        below.Transport.P = _ => Math.BitDecrement(Rig.Floor);
        Assert.Null(below.Refusal());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    public void S4_a_floor_that_is_no_probability_throws(double floor) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SaidCheck(new FakeLines(), new Jev(new FakeTransport(), "jev-test", () => "k"), floor));

    [Fact]
    public void S5_the_refusal_quotes_the_line_with_the_highest_probability_the_first_on_a_tie()
    {
        const string other = "[12-08 19:40] Then which tests need the editor at all?";
        var rig = new Rig();
        rig.Lines.Lines = [SaidCase.Unrelated, SaidCase.Shown, other];
        rig.Transport.P = i => i == 0 ? 0.6 : 0.875;
        var why = rig.Refusal()!;
        Assert.Contains(SaidCase.Shown, why);
        Assert.DoesNotContain(other, why);
        Assert.DoesNotContain(SaidCase.Unrelated, why);
        Assert.Contains("0.875", why);
    }

    [Fact]
    public void S6_a_missing_key_refuses_without_a_request()
    {
        var rig = new Rig { Key = " " };
        Assert.Contains("JEV_API_KEY", rig.Refusal());
        Assert.Empty(rig.Transport.Sent);
    }

    [Fact]
    public void S6_an_unreachable_jev_refuses_naming_the_exception_type_only()
    {
        var rig = new Rig();
        rig.Transport.Reply = _ => throw new HttpRequestException("secret-detail");
        var why = rig.Refusal()!;
        Assert.Contains(nameof(HttpRequestException), why);
        Assert.DoesNotContain("secret-detail", why);
    }

    [Theory]
    [InlineData("not json secret-body")]
    [InlineData("""{"answers":{}}""")]
    [InlineData("""{"answers":{"c0":{"noul":"0.9"}}}""")]
    [InlineData("""{"answers":{"c0":{"noul":1.5}}}""")]
    public void S6_an_answer_that_is_no_probability_refuses_and_holds_no_reply_body(string reply)
    {
        var rig = new Rig();
        rig.Transport.Reply = _ => reply;
        var why = rig.Refusal()!;
        Assert.NotNull(why);
        Assert.Contains("it was not checked against his related lines", why);
        Assert.DoesNotContain("secret-body", why);
    }

    [Fact]
    public void S6_a_retrieval_that_throws_refuses_naming_the_exception_type()
    {
        var rig = new Rig();
        rig.Lines.Fault = new IOException("secret-path");
        var why = rig.Refusal()!;
        Assert.Contains(nameof(IOException), why);
        Assert.DoesNotContain("secret-path", why);
        Assert.Empty(rig.Transport.Sent);
    }

    [Fact]
    public void S7_a_fault_gone_by_the_next_reply_lets_that_reply_be_judged()
    {
        var rig = new Rig { Key = null };
        Assert.NotNull(rig.Refusal(SaidCase.Right));
        rig.Key = "test-key";
        rig.Transport.P = _ => 0.1;
        Assert.Null(rig.Refusal(SaidCase.Right));
        Assert.Single(rig.Transport.Sent);
        rig.Transport.P = _ => 0.9;
        Assert.NotNull(rig.Refusal(SaidCase.Wrong));
        Assert.Equal(2, rig.Transport.Sent.Count);
    }

    static readonly ChatLimits Limits = new(MessageMax: 4000, DeliveryMs: 200, AnswerMs: 200, SendTries: 3);

    string JournalFile => Path.Combine(root, "chat.json");

    ChatWindow Window(FakePane pane, FakeProducer producer, IReplyCheck check) => new(pane, producer, new ChatJournal(JournalFile), Limits, check);

    [Fact]
    public void S8_the_chat_window_prints_a_reason_quoting_his_line_in_place_of_a_refused_answer_and_never_resends()
    {
        var rig = new Rig();
        var producer = new FakeProducer { Answer = _ => SaidCase.Wrong };
        var pane = new FakePane(SaidCase.Newest);
        Window(pane, producer, rig.Check).Run();
        var shown = pane.Shown.ToString();
        Assert.DoesNotContain(SaidCase.Wrong, shown);
        Assert.DoesNotContain("producer [1]:", shown);
        var reason = Assert.Single(shown.Split('\n'), l => l.StartsWith("nst: message 1:", StringComparison.Ordinal));
        Assert.Contains(SaidCase.Shown, reason);
        var record = Assert.Single(new ChatJournal(JournalFile).Records());
        Assert.Equal(ChatState.Refused, record.State);
        Assert.Contains(SaidCase.Shown, record.Reason);
        var again = new FakePane();
        Window(again, producer, rig.Check).Run();
        Assert.Equal([SaidCase.Newest], producer.Sends);
        Assert.Equal("", again.Shown.ToString());
    }

    [Fact]
    public void S8_the_chat_window_prints_an_answer_the_check_lets_go_out()
    {
        var rig = new Rig();
        rig.Transport.P = _ => 0.1;
        var producer = new FakeProducer { Answer = _ => SaidCase.Right };
        var pane = new FakePane(SaidCase.Newest);
        Window(pane, producer, rig.Check).Run();
        Assert.Contains($"producer [1]:\n{SaidCase.Right}\n\n", pane.Shown.ToString());
        Assert.Equal(ChatState.Printed, Assert.Single(new ChatJournal(JournalFile).Records()).State);
    }

    /// <summary>Order 0150 of 12-09 01:40, in English and in meaning only.</summary>
    const string Order0150 = "Purpose: cut the EditMode suite down to tests that guard a behavior no other test guards (01:39 \""
        + SaidCase.Newest + "\"). For each test write the behavior it guards, then one branch off develop that removes the cut tests.";

    const string BuildLog = "Which folder does the build log stay in?";

    static OrderCheck Ordering(Rig rig, params string[] his) => new(rig.Check, () => his);

    [Fact]
    public void S10_order_0150_is_refused_against_his_0139_question_without_asking_jev()
    {
        var rig = new Rig();
        var why = Ordering(rig, BuildLog, SaidCase.Newest).Refusal(Order0150);
        Assert.NotNull(why);
        Assert.Contains(SaidCase.Newest, why);
        Assert.Contains("is a question", why);
        Assert.Empty(rig.Transport.Sent);
    }

    [Fact]
    public void S11_order_0150_quoting_an_unrelated_earlier_line_is_refused_by_jev_quoting_his_1935_line()
    {
        var rig = new Rig();
        var why = Ordering(rig, BuildLog, SaidCase.Newest).Refusal(Order0150 + $" Basis: his \"{BuildLog}\".");
        Assert.NotNull(why);
        Assert.Contains(SaidCase.Shown, why);
        Assert.Single(rig.Transport.Sent);
        Assert.Equal(SaidCase.Newest, Assert.Single(rig.Lines.Asked).HisLine);
    }

    [Fact]
    public void S10_a_short_quote_before_the_basis_does_not_shift_the_quote_pairing()
    {
        var rig = new Rig();
        rig.Transport.P = _ => 0.1;
        Assert.Null(Ordering(rig, "Move tests out of Unity", "189 EditMode tests?")
            .Refusal("Cut tests because of \"189 EditMode tests?\". Note \"CI\". Basis: \"Move tests out of Unity\"."));
    }

    [Fact]
    public void S10_a_quote_of_white_space_alone_is_no_basis()
    {
        var why = Ordering(new Rig(), BuildLog, SaidCase.Newest).Refusal(Order0150 + " Basis: \"      \".");
        Assert.NotNull(why);
        Assert.Contains("is a question", why);
    }

    [Fact]
    public void S10_a_quote_of_his_newest_question_is_no_basis_even_when_an_earlier_line_holds_it()
    {
        var rig = new Rig();
        var why = Ordering(rig, "We still need to answer 189 EditMode tests?", "189 EditMode tests?").Refusal("Cut the tests because of \"189 EditMode tests?\".");
        Assert.NotNull(why);
        Assert.Contains("is a question", why);
        Assert.Empty(rig.Transport.Sent);
    }

    [Fact]
    public void S10_an_instruction_or_an_order_that_changes_no_code_goes_to_jev_and_out()
    {
        var rig = new Rig();
        rig.Transport.P = _ => 0.1;
        Assert.Null(Ordering(rig, "Cut the EditMode tests that another test already guards.").Refusal(Order0150));
        Assert.Null(Ordering(rig, SaidCase.Newest).Refusal($"Answer his 01:39 line \"{SaidCase.Newest}\" with the counts per folder; write nothing."));
        Assert.Equal(2, rig.Transport.Sent.Count);
    }

    [Fact]
    public void S9_a_message_typed_after_his_question_that_the_producer_has_not_received_leaves_s10_on_the_question()
    {
        var chat = new ChatJournal(JournalFile);
        chat.Put(new ChatRecord(1, BuildLog, ChatState.Printed, 0));
        chat.Put(new ChatRecord(2, "Which branch is the build on?", ChatState.Unsent, -1, "the producer is not running"));
        chat.Put(new ChatRecord(3, SaidCase.Newest, ChatState.Delivered, 1));
        chat.Put(new ChatRecord(4, "Also keep the build log where it is.", ChatState.Typed, -1));
        var expected = Ordering(new Rig(), BuildLog, SaidCase.Newest).Refusal(Order0150);
        var rig = new Rig();
        Assert.Equal(expected, OrderCheck.Of(rig.Check, chat).Refusal(Order0150));
        Assert.Empty(rig.Transport.Sent);
    }

    [Theory]
    [InlineData(ChatState.Sent)]
    [InlineData(ChatState.Typed)]
    public void S9_his_question_the_window_is_sending_with_a_mark_is_his_newest_line(ChatState state)
    {
        var chat = new ChatJournal(JournalFile);
        chat.Put(new ChatRecord(1, BuildLog, ChatState.Printed, 0));
        chat.Put(new ChatRecord(2, SaidCase.Newest, state, 1));
        var rig = new Rig();
        var why = OrderCheck.Of(rig.Check, chat).Refusal(Order0150);
        Assert.NotNull(why);
        Assert.Contains("is a question", why);
        Assert.Empty(rig.Transport.Sent);
    }

    [Fact]
    public void S9_with_no_message_of_his_the_order_goes_out_unchecked()
    {
        var rig = new Rig();
        Assert.Null(Ordering(rig).Refusal(Order0150));
        Assert.Empty(rig.Transport.Sent);
    }

    [Fact]
    public void S11_order_in_journals_nothing_for_a_refused_order_and_prints_why()
    {
        var journal = new OrderJournal(Path.Combine(root, "orders.json"));
        using var output = new StringWriter();
        Assert.Equal(1, Handoff.OrderIn(output, root, Order0150, journal, 4000, Ordering(new Rig(), SaidCase.Newest)));
        Assert.StartsWith("nst: ", output.ToString());
        Assert.Contains(SaidCase.Newest, output.ToString());
        Assert.Empty(journal.Records());
        var keeps = new Rig();
        keeps.Transport.P = _ => 0.1;
        using var accepted = new StringWriter();
        Assert.Equal(0, Handoff.OrderIn(accepted, root, "Move the tests that need no editor to dotnet test.", journal, 4000, Ordering(keeps, "Move them out of the editor.")));
        Assert.Single(journal.Records());
    }
}

/// <summary>S1 with the pinned model: the hippocampus gives back his shown line, in its written form, for his newest line
/// and the reply, and not a line of his about something else.</summary>
[Collection(nameof(InstalledModel))]
public sealed class SaidRecallTests(InstalledModel model) : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory($"nst-said-hippocampus-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Episode Of(string id, string at, string form, string words, string cause) =>
        new(id, DateTimeOffset.Parse(at, CultureInfo.InvariantCulture), new([form], words), "heard his line", Feeling.None, cause, "Answer what he asked, in the sense of this line.", []);

    [Fact]
    public void S1_his_related_lines_are_the_episodes_the_turn_recalls_each_with_its_time()
    {
        var store = new EpisodeStore(Path.Combine(root, "hippocampus"));
        store.Add(Of("1208-1935-move-tests", "2026-12-08T19:35:00+09:00", "tests",
            "Didn't we decide to move whatever can move out of the Unity tests to somewhere else?", "Tests that need no editor stayed in the Unity tests."));
        store.Add(Of("1208-2149-build-log", "2026-12-08T21:49:00+09:00", "folder",
            "Which folder does the build log stay in?", "The build log folder was not named."));
        using var lines = new HippocampusLines(store, new Store(root), () => new Embedder(model.Home));
        Assert.Equal([SaidCase.Shown], lines.For(SaidCase.Newest, SaidCase.Wrong));
        Assert.Equal([SaidCase.Shown], lines.For("How many are there?", SaidCase.Wrong));
        Assert.Equal([SaidCase.Shown], lines.For(SaidCase.Newest, "I will count them."));
    }
}
