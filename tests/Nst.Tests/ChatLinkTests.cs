using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The parts of nst chat the contract tests fake: the transcript reader, the agent's files, the journal's errors and the action itself.</summary>
public sealed class ChatLinkTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>A Korean word, built from its code points, since this repository holds no Hangul.</summary>
    static readonly string Korean = new([(char)0xC548, (char)0xB155]);

    /// <summary>Transcript lines in the shape the agent writes them, one JSON object per line.</summary>
    internal static string Owner(string text) => new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = text } }.ToJsonString();

    static string Meta(string text) => new JsonObject { ["type"] = "user", ["isMeta"] = true, ["message"] = new JsonObject { ["role"] = "user", ["content"] = text } }.ToJsonString();

    static string ToolResult() => new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["content"] = "ok" }) } }.ToJsonString();

    internal static string Block(string message, string stop, string type, string text = "") => new JsonObject
    {
        ["type"] = "assistant",
        ["message"] = new JsonObject
        {
            ["id"] = message, ["role"] = "assistant", ["stop_reason"] = stop,
            ["content"] = new JsonArray(type == "text" ? new JsonObject { ["type"] = "text", ["text"] = text } : new JsonObject { ["type"] = type }),
        },
    }.ToJsonString();

    internal static string Bookkeeping() => new JsonObject { ["type"] = "system", ["subtype"] = "stop_hook_summary" }.ToJsonString();

    /// <summary>An attachment the agent writes for one Stop hook that ran: hook_success, or hook_blocking_error when the hook
    /// blocked the stop and the turn goes on.</summary>
    static string StopHook(string type) => new JsonObject
    {
        ["type"] = "attachment",
        ["attachment"] = new JsonObject { ["type"] = type, ["hookName"] = "Stop", ["hookEvent"] = "Stop" },
    }.ToJsonString();

    /// <summary>A line of the agent's own bookkeeping, of the kind type, written beside the turn whenever it makes a request
    /// or notes the session.</summary>
    static string Beside(string type = "data-flow-records") => new JsonObject { ["type"] = type, ["sessionId"] = "s-1" }.ToJsonString();

    /// <summary>The hooks' summary after a stop, with the feedback of each hook that blocked it.</summary>
    static string Summary(params string[] errors) => new JsonObject
    {
        ["type"] = "system", ["subtype"] = "stop_hook_summary", ["hookCount"] = 2,
        ["hookErrors"] = new JsonArray(errors.Select(e => (JsonNode)JsonValue.Create(e)!).ToArray()),
        ["failedHookErrorIndexes"] = new JsonArray(), ["preventedContinuation"] = false,
    }.ToJsonString();

    static string Attachment(string type) => new JsonObject { ["type"] = "attachment", ["attachment"] = new JsonObject { ["type"] = type } }.ToJsonString();

    /// <summary>The lines the agent writes for a reply a Stop hook blocks and the reply after it, where the block's lines end,
    /// and the line at which the turn has ended; with attachment in an earlier agent's order, a hook_blocking_error attachment
    /// before the summary, and without it in the order agent 2.1.340 wrote in a real run, the block only in hookErrors.</summary>
    internal static (string[] Lines, int Held, int Ends) Blocked(string text, string first, string then, bool attachment)
    {
        string[] lines = attachment
            ?
            [
                Chained(Owner(text), "u1", null),
                Chained(Block("m1", "end_turn", "thinking"), "a1", "u1"), Chained(Block("m1", "end_turn", "text", first), "a2", "a1"), Beside(),
                Chained(StopHook("hook_success"), "h1", "a2"),
                Chained(Meta("Stop hook feedback:\nsay more"), "h2", "h1"),
                Chained(StopHook("hook_blocking_error"), "h3", "h2"),
                Chained(Summary("say more"), "h4", "h3"),
                Beside(),
                Chained(Block("m2", "end_turn", "text", then), "a3", "h4"),
                Chained(StopHook("hook_success"), "h5", "a3"),
                Chained(Bookkeeping(), "h6", "h5"),
            ]
            :
            [
                Chained(Owner(text), "u1", null),
                Chained(Block("m1", "end_turn", "text", first), "a1", "u1"),
                Chained(Attachment("prompt_snapshot"), "p1", "a1"),
                Chained(StopHook("hook_success"), "h1", "p1"),
                Beside("last-prompt"), Beside("ai-title"), Beside("mode"), Beside("permission-mode"), Beside("session-owner"),
                Chained(Meta("Stop hook feedback:\nsay more"), "h2", "h1"),
                Chained(Summary("say more"), "h4", "h2"),
                Beside(), Beside("api-request-blob"), Beside("api-request"), Beside(),
                Chained(Block("m2", "end_turn", "thinking"), "a3", "h4"), Chained(Block("m2", "end_turn", "text", then), "a4", "a3"),
                Chained(StopHook("hook_success"), "h5", "a4"),
                Chained(Bookkeeping(), "h6", "h5"),
                Chained(new JsonObject { ["type"] = "system", ["subtype"] = "turn_duration" }.ToJsonString(), "d1", "h6"),
            ];
        var rest = Array.FindIndex(lines, l => l.Contains("\"m2\"", StringComparison.Ordinal));
        return (lines, rest, Array.FindIndex(lines, l => l.Contains("\"h6\"", StringComparison.Ordinal)));
    }

    /// <summary>The lines the agent writes for a prompt that arrives while it is mid-turn: the queue taking it, the queue
    /// handing it over, and the prompt folded into the running turn as an attachment of the kind mode.</summary>
    internal static string[] Queued(string text, string mode = "prompt") =>
    [
        new JsonObject { ["type"] = "queue-operation", ["operation"] = "enqueue", ["sessionId"] = "s-1" }.ToJsonString(),
        new JsonObject { ["type"] = "queue-operation", ["operation"] = "remove", ["sessionId"] = "s-1", ["content"] = text }.ToJsonString(),
        new JsonObject { ["type"] = "attachment", ["attachment"] = new JsonObject { ["type"] = "queued_command", ["prompt"] = text, ["commandMode"] = mode } }.ToJsonString(),
    ];

    /// <summary>The prompt of a queued command attachment as a list of content blocks, which the agent writes as well as a string.</summary>
    static string QueuedBlocks(params string[] texts) => new JsonObject
    {
        ["type"] = "attachment",
        ["attachment"] = new JsonObject
        {
            ["type"] = "queued_command", ["commandMode"] = "prompt",
            ["prompt"] = new JsonArray(texts.Select(t => (JsonNode)new JsonObject { ["type"] = "text", ["text"] = t }).ToArray()),
        },
    }.ToJsonString();

    /// <summary>The lines the agent writes for a prompt that waited for the next turn: the queue taking it, the queue handing it
    /// over at the turn's start, and an ordinary user line.</summary>
    static string[] NextTurn(string text) =>
    [
        new JsonObject { ["type"] = "queue-operation", ["operation"] = "enqueue", ["sessionId"] = "s-1", ["content"] = text }.ToJsonString(),
        new JsonObject { ["type"] = "queue-operation", ["operation"] = "dequeue", ["sessionId"] = "s-1" }.ToJsonString(),
        Owner(text),
    ];

    /// <summary>line with its place in the agent's chain of lines: its own uuid and the uuid of the line it follows.</summary>
    internal static string Chained(string line, string uuid, string? parent)
    {
        var node = JsonNode.Parse(line)!.AsObject();
        node["uuid"] = uuid;
        node["parentUuid"] = parent;
        return node.ToJsonString();
    }

    internal static void Append(string file, params string[] lines) => File.AppendAllText(file, string.Concat(lines.Select(l => l + "\n")), Utf8);

    [Fact]
    public void A_queued_prompt_given_as_content_blocks_reads_as_the_owners_message()
    {
        var file = Path.Combine(root, "t.jsonl");
        Append(file, QueuedBlocks("first", Korean), Block("m1", "end_turn", "text", "ok"), Bookkeeping());
        Assert.Equal([("user", "first\n" + Korean), ("assistant", "ok")], new Transcript(file).After(0).Select(e => (e.Role, e.Text)));
    }

    [Fact]
    public void A_prompt_that_waited_for_the_next_turn_reads_as_the_owners_message_and_a_remove_alone_proves_nothing()
    {
        var file = Path.Combine(root, "t.jsonl");
        Append(file, [.. NextTurn("hi"), Block("m1", "end_turn", "text", "hello"), Bookkeeping(), .. Queued("lost")[..2]]);
        Assert.Equal([("user", "hi"), ("assistant", "hello")], new Transcript(file).After(0).Select(e => (e.Role, e.Text)));
    }

    [Fact]
    public void The_answer_to_a_prompt_folded_into_a_running_turn_is_the_reply_whose_chain_runs_through_it()
    {
        var file = Path.Combine(root, "t.jsonl");
        var producer = new ChainProducer(file);
        var pane = new FakePane("hi");
        new ChatWindow(pane, producer, new ChatJournal(Path.Combine(root, "chat.json")), new(4000, 200, 2000, 3, 2)).Run();
        Assert.Equal("producer [1]:\nanswer: hi\n\n", pane.Shown.ToString());
    }

    /// <summary>A producer busy with a turn when the prompt comes: the prompt is folded into the turn as an attachment, a
    /// reply on another branch of the chain ends a turn after it, and the reply that follows the attachment answers it.</summary>
    sealed class ChainProducer(string file) : IProducerLink
    {
        readonly Transcript transcript = new(file);

        public bool Running() => true;

        public string? Session => "s-1";

        public void Send(string text)
        {
            var queued = Queued(text);
            Append(file, Chained(Owner("busy"), "u1", null), Chained(Block("m1", "tool_use", "tool_use"), "a1", "u1"), Chained(ToolResult(), "t1", "a1"),
                queued[0], queued[1], Chained(queued[2], "q1", "t1"),
                Chained(Block("m2", "end_turn", "text", "another branch"), "b1", "t1"), Bookkeeping(),
                Chained(Block("m3", "end_turn", "text", "answer: " + text), "a2", "q1"), Bookkeeping());
        }

        public long End() => transcript.End();

        public IReadOnlyList<TranscriptEntry> After(long position) => transcript.After(position);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_stop_a_stop_hook_blocks_does_not_end_the_turn_and_no_stop_ends_it_before_its_hooks_ran(bool attachment)
    {
        var file = Path.Combine(root, "t.jsonl");
        var transcript = new Transcript(file);
        var (lines, _, end) = Blocked("hi", "first try", "answer: hi", attachment);
        // Read as the agent writes each line: the turn ends only once the continued reply's hooks have run without a block.
        for (var i = 0; i < lines.Length; i++)
        {
            Append(file, lines[i]);
            var ends = transcript.After(0).Where(e => e.EndsTurn).Select(e => e.Text).ToList();
            if (i < end) Assert.True(ends.Count == 0, $"the turn ended after line {i}: {string.Join(", ", ends)}");
            else Assert.Equal(["answer: hi"], ends);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_blocked_stop_ends_at_the_owners_next_message_when_no_reply_goes_on(bool attachment)
    {
        var file = Path.Combine(root, "t.jsonl");
        // The owner presses Esc in the producer pane before the continued reply is written: the agent writes an owner line.
        var (lines, held, _) = Blocked("hi", "first try", "answer: hi", attachment);
        Append(file, lines[..held]);
        Append(file, Chained(Owner("[Request interrupted by user]"), "i1", "h4"));
        Assert.Equal(["first try"], new Transcript(file).After(0).Where(e => e.EndsTurn).Select(e => e.Text));
    }

    [Fact]
    public void A_stop_the_agent_goes_on_from_after_a_meta_line_does_not_end_the_turn()
    {
        var file = Path.Combine(root, "t.jsonl");
        // The agent asks itself to go on after a reply that showed nothing: a meta user line, a request, and a reply on the same chain.
        Append(file, Chained(Owner("hi"), "u1", null), Chained(Block("m1", "end_turn", "thinking"), "a1", "u1"),
            Chained(Meta("[Your previous response had no visible output. Please continue.]"), "c1", "a1"), Beside(),
            Chained(Block("m2", "end_turn", "text", "answer: hi"), "a2", "c1"), Chained(StopHook("hook_success"), "h1", "a2"), Chained(Bookkeeping(), "h2", "h1"));
        Assert.Equal([(4L, "answer: hi")], new Transcript(file).After(0).Where(e => e.EndsTurn).Select(e => (e.Position, e.Text)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_window_prints_a_reply_a_stop_hook_blocked_and_the_reply_after_it_as_one_answer_once(bool attachment)
    {
        var file = Path.Combine(root, "t.jsonl");
        var producer = new BlockedProducer(file, attachment);
        var pane = new FakePane("hi");
        new ChatWindow(pane, producer, new ChatJournal(Path.Combine(root, "chat.json")), new(4000, 200, 2000, 3, 2)).Run();
        Assert.Equal("producer [1]:\nfirst try\n\nanswer: hi\n\n", pane.Shown.ToString());
        Assert.Equal(ChatState.Printed, Assert.Single(new ChatJournal(Path.Combine(root, "chat.json")).Records()).State);
    }

    /// <summary>A producer whose Stop hook blocks its first reply once: it writes the recorded order up to the hooks' summary of
    /// the block when it is sent a message, and the continued reply only after the window has read that much a few times.</summary>
    sealed class BlockedProducer(string file, bool attachment) : IProducerLink
    {
        readonly Transcript transcript = new(file);

        string[] rest = [];

        int reads;

        public bool Running() => true;

        public string? Session => "s-1";

        public void Send(string text)
        {
            var (lines, at, _) = Blocked(text, "first try", "answer: " + text, attachment);
            Append(file, lines[..at]);
            rest = lines[at..];
        }

        public long End() => transcript.End();

        public IReadOnlyList<TranscriptEntry> After(long position)
        {
            if (rest.Length > 0 && ++reads == 3) { Append(file, rest); rest = []; }
            return transcript.After(position);
        }
    }

    [Fact]
    public void A_prompt_queued_while_the_agent_was_mid_turn_reads_as_the_owners_message_and_a_queued_notice_does_not()
    {
        var file = Path.Combine(root, "t.jsonl");
        var transcript = new Transcript(file);
        Append(file, [Owner("busy"), Block("m1", "tool_use", "text", "working"), Block("m1", "tool_use", "tool_use"), ToolResult(),
            .. Queued("a notice", "task-notification"), .. Queued("hi " + Korean), Block("m2", "end_turn", "text", "hello"), Bookkeeping()]);
        Assert.Equal([(9L, "user", "hi " + Korean, false), (10, "assistant", "hello", true)], transcript.After(4).Select(e => (e.Position, e.Role, e.Text, e.EndsTurn)));
    }

    [Fact]
    public void A_transcript_gives_owner_messages_and_answer_blocks_and_ends_the_turn_only_once_the_reply_was_written_whole()
    {
        var file = Path.Combine(root, "t.jsonl");
        var transcript = new Transcript(file);
        Assert.Equal(0, transcript.End());
        Append(file, Bookkeeping(), Owner("hi " + Korean), Meta("a reminder"), Block("m1", "tool_use", "thinking"), Block("m1", "tool_use", "text", "looking"),
            Block("m1", "tool_use", "tool_use"), ToolResult(), Block("m2", "end_turn", "thinking"), Block("m2", "end_turn", "text", "done ✅"));
        Assert.Equal(9, transcript.End());
        var entries = transcript.After(1);
        Assert.Equal([(1L, "user", "hi " + Korean), (3, "assistant", ""), (4, "assistant", "looking"), (5, "assistant", ""), (7, "assistant", ""), (8, "assistant", "done ✅")],
            entries.Select(e => (e.Position, e.Role, e.Text)));
        // The last block may still have blocks of its reply coming, so it ends nothing until a later line shows.
        Assert.DoesNotContain(entries, e => e.EndsTurn);
        Append(file, Bookkeeping());
        Assert.Equal([8L], transcript.After(1).Where(e => e.EndsTurn).Select(e => e.Position));
    }

    [Fact]
    public void A_transcript_reads_no_half_written_line_and_reads_a_file_that_shrank_from_its_start()
    {
        var file = Path.Combine(root, "t.jsonl");
        var transcript = new Transcript(file);
        Append(file, Owner("one"));
        File.AppendAllText(file, Owner("two")[..10], Utf8);
        Assert.Equal(1, transcript.End());
        File.AppendAllText(file, Owner("two")[10..] + "\n", Utf8);
        Assert.Equal(["one", "two"], transcript.After(0).Select(e => e.Text));
        File.WriteAllText(file, Owner("new") + "\n", Utf8);
        Assert.Equal(["new"], transcript.After(0).Select(e => e.Text));
    }

    [Fact]
    public void The_window_prints_the_whole_answer_a_transcript_holds_once_the_turn_ends()
    {
        // The producer turns each message into a work order, as it would with nst order.
        var orders = new OrderJournal(Path.Combine(root, "orders.json"));
        var producer = new TranscriptProducer(Path.Combine(root, "t.jsonl"), text => orders.Add(WorkOrder.Parse(root, "act on: " + text.Replace('\n', ' '), 4000)));
        var pane = new FakePane("first\\", "second", "again");
        new ChatWindow(pane, producer, new ChatJournal(Path.Combine(root, "chat.json")), new(4000, 200, 2000, 3, 2)).Run();
        Assert.Equal("producer [1]:\nworking on it\n\nfirst\nsecond done\n\nproducer [2]:\nworking on it\n\nagain done\n\n", pane.Shown.ToString());
        Assert.All(new ChatJournal(Path.Combine(root, "chat.json")).Records(), r => Assert.Equal(ChatState.Printed, r.State));
        var handoff = new Handoff(pane, new FakeTabs(), orders, new(4000, 2, 1, 60_000, 200), TimeProvider.System);
        for (var i = 0; i < 50 && handoff.Step(); i++) { }
        Assert.Equal([(OrderState.Done, "done: act on: first second"), (OrderState.Done, "done: act on: again")], orders.Records().Select(r => (r.State, r.Result)));
        // The next message comes back through the same producer and transcript; Jev finds its answer against a past line of his.
        var held = new FakePane("cut the tests");
        var check = new SaidCheck(new PastLine("[12-08 19:35] Move the tests out of the editor."), new Jev(new Against(), "jev-test", () => "k"), SaidCheck.Floor());
        new ChatWindow(held, producer, new ChatJournal(Path.Combine(root, "chat.json")), new(4000, 200, 2000, 3, 2), check).Run();
        // The answer is held back, so the producer is asked again, and the answer to that is held back too.
        const string HeldBack = "nst: message 3: the answer is held back: its reading of his line \"cut the tests\" contradicts or ignores his line "
            + "\"[12-08 19:35] Move the tests out of the editor.\" (Jev 0.9)";
        Assert.Equal((ChatState.Refused, $"{HeldBack}; it stays open and the producer is asked to answer it again\n{HeldBack}; 2 answers to it were held back, so it is not asked again\n"),
            (new ChatJournal(Path.Combine(root, "chat.json")).Records()[^1].State, held.Shown.ToString()));
    }

    /// <summary>His one past line, recalled for every turn.</summary>
    sealed class PastLine(string line) : IHisLines
    {
        public IReadOnlyList<string> For(string hisLine, string reply) => [line];
    }

    /// <summary>A Jev that finds every reading against the line it is asked about.</summary>
    sealed class Against : IJevTransport
    {
        public string Send(string request, string key) => new JsonObject
        {
            ["answers"] = new JsonObject(JsonNode.Parse(request)!["questions"]!.AsObject().Select(q => KeyValuePair.Create(q.Key, (JsonNode?)new JsonObject { ["noul"] = 0.9 }))),
        }.ToJsonString();
    }

    /// <summary>A producer that writes what it is sent, and its answer, into a transcript file the way the agent does.</summary>
    sealed class TranscriptProducer(string file, Action<string>? order = null) : IProducerLink
    {
        readonly Transcript transcript = new(file);

        int replies;

        public bool Running() => true;

        public string? Session => "s-1";

        public void Send(string text)
        {
            var id = $"m{++replies}";
            order?.Invoke(text);
            Append(file, Owner(text), Block(id + "a", "tool_use", "text", "working on it"), Block(id + "a", "tool_use", "tool_use"), ToolResult(),
                Block(id, "end_turn", "thinking"), Block(id, "end_turn", "text", text + " done"), Bookkeeping());
        }

        public long End() => transcript.End();

        public IReadOnlyList<TranscriptEntry> After(long position) => transcript.After(position);
    }

    [Fact]
    public void Agent_files_name_the_session_of_an_agent_process_and_find_its_transcript_in_any_subfolder()
    {
        var (sessions, transcripts) = (Directory.CreateDirectory(Path.Combine(root, "sessions")).FullName, Directory.CreateDirectory(Path.Combine(root, "transcripts", "a-folder")).FullName);
        File.WriteAllText(Path.Combine(sessions, "42.json"), """{"pid":42,"sessionId":"s-1"}""");
        File.WriteAllText(Path.Combine(sessions, "43.json"), "{ not json");
        File.WriteAllText(Path.Combine(transcripts, "s-1.jsonl"), "");
        var files = AgentFiles.Of(new Dictionary<string, IReadOnlyList<string>> { ["AgentSessionFolder"] = [sessions], ["AgentTranscriptFolder"] = [Path.Combine(root, "transcripts")] });
        Assert.Equal("s-1", files.Session(42));
        Assert.Null(files.Session(43));
        Assert.Null(files.Session(44));
        Assert.Equal(Path.Combine(transcripts, "s-1.jsonl"), files.Transcript("s-1"));
        Assert.Null(files.Transcript("s-2"));
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void The_walk_below_a_shell_finds_the_agent_through_a_cycle_a_reused_pid_and_console_hosts()
    {
        var at = new DateTime(2026, 12, 9, 4, 0, 0);
        // The shell 10 started the shim 20, which started the agent 30. The snapshot also holds a loop back to the shell,
        // a console host, a process 50 older than the shell that names it as parent because Windows reused pid 10, and 50's child.
        ProcessEntry[] snapshot =
        [
            new(10, 30, "powershell.exe"), new(20, 10, "node.exe"), new(30, 20, "claude.exe"), new(40, 30, "conhost.exe"),
            new(41, 10, "OpenConsole.exe"), new(50, 10, "old.exe"), new(60, 50, "older-child.exe"), new(70, 99, "elsewhere.exe"),
        ];
        var born = new Dictionary<long, DateTime>
        {
            [10] = at, [20] = at.AddSeconds(1), [30] = at.AddSeconds(2), [40] = at.AddSeconds(2), [41] = at,
            [50] = at.AddHours(-1), [60] = at.AddMinutes(-30), [70] = at,
        };
        Assert.Equal([20L, 30], ShellChildren.Below(snapshot, 10, id => born.TryGetValue(id, out var t) ? (true, t) : (false, null)));
        // A process that is gone has nothing below it.
        Assert.Empty(ShellChildren.Below(snapshot, 99, id => born.TryGetValue(id, out var t) ? (true, t) : (false, null)));
    }

    [Fact]
    public void Agent_files_name_the_machine_key_they_lack()
    {
        Assert.Contains("AgentSessionFolder", Assert.Throws<InvalidOperationException>(() => AgentFiles.Of(new Dictionary<string, IReadOnlyList<string>>())).Message);
        Assert.Contains("relative", Assert.Throws<InvalidOperationException>(() => AgentFiles.Of(new Dictionary<string, IReadOnlyList<string>>
            { ["AgentSessionFolder"] = ["sessions"], ["AgentTranscriptFolder"] = [root] })).Message);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{"messages":[{"id":1,"text":"a","state":"Lost","mark":0}]}""")]
    [InlineData("""{"messages":[{"id":1,"text":"a","state":"1","mark":0}]}""")]
    [InlineData("""{"messages":[{"id":1,"state":"Typed","mark":0}]}""")]
    public void A_journal_that_cannot_be_read_names_itself(string text)
    {
        var file = Path.Combine(root, "chat.json");
        File.WriteAllText(file, text);
        Assert.Contains(file, Assert.Throws<InvalidOperationException>(() => new ChatJournal(file).Records()).Message);
    }

    [Fact]
    public void A_journal_held_open_for_reading_for_a_moment_does_not_fail_the_next_put()
    {
        var file = Path.Combine(root, "chat.json");
        new ChatJournal(file).Put(new ChatRecord(1, "a", ChatState.Typed, -1));
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        // The reader lets go when Put's first move is refused, not after a set time, so the next try finds the file free.
        var refused = 0;
        var chat = new ChatJournal(file, () => { if (++refused == 1) held.Dispose(); });
        try { chat.Put(new ChatRecord(2, "b", ChatState.Typed, -1)); }
        finally { held.Dispose(); }
        Assert.True(refused > 0, "the reader held open did not refuse the move");
        Assert.Equal([1L, 2L], chat.Records().Select(r => r.Id));
    }

    [Fact]
    public async Task A_journal_another_process_reads_while_the_window_writes_it_takes_every_put()
    {
        var file = Path.Combine(root, "chat.json");
        var chat = new ChatJournal(file);
        chat.Put(new ChatRecord(1, "a", ChatState.Typed, -1));
        using var stop = new CancellationTokenSource();
        var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // nst order reads the journal through its own ChatJournal while the window replaces the file, until the Puts end.
        var reads = 0;
        var reader = Task.Factory.StartNew(() =>
        {
            do { new ChatJournal(file).Records(); Interlocked.Increment(ref reads); firstRead.TrySetResult(); } while (!stop.IsCancellationRequested);
        }, TaskCreationOptions.LongRunning);
        // A reader that fails before its first read ends the wait and fails the test with its error.
        if (await Task.WhenAny(firstRead.Task, reader) == reader) await reader;
        // The window keeps writing until the reader has read twenty times since the writes began, so reads fall between
        // the writes however the threads run.
        var before = Volatile.Read(ref reads);
        var lastId = 1;
        try
        {
            while (lastId < 200 || Volatile.Read(ref reads) - before < 20)
            {
                // A reader that stopped with an error fails the test with that error.
                if (reader.IsCompleted) await reader;
                if (lastId >= 2000) Assert.Fail("the reader did not read 20 times while the window wrote");
                chat.Put(new ChatRecord(++lastId, "b", ChatState.Typed, -1));
            }
        }
        finally { stop.Cancel(); }
        await reader;
        Assert.True(Volatile.Read(ref reads) - before >= 20);
        Assert.Equal(lastId, chat.Records().Count);
    }

    [Fact]
    public void The_longest_message_fits_a_windows_command_line_even_with_every_character_quoted()
    {
        var limits = ChatLimits.Configured();
        Assert.True(limits.DeliveryMs > 0 && limits.AnswerMs > 0 && limits.SendTries > 0);
        // A herdr call is its exe's path, the session and pane, and the text, whose every quote may take a backslash.
        Assert.True(2 * limits.MessageMax + 1000 < 32767);
    }

    [Fact]
    public void A_consumer_tab_may_not_take_the_chat_tabs_label() =>
        Assert.Contains(AgentPanes.ChatTab, Assert.Throws<InvalidOperationException>(() =>
            new AgentPanes(new Herdr(Path.Combine(root, "no-herdr.exe"), 1000)).Consumer(["agent"], "nst-000000000000", root, AgentPanes.ChatTab)).Message);

    [Fact]
    public void Nst_chat_refuses_to_run_without_a_terminal()
    {
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "nst"), ["chat"])
            { WorkingDirectory = root, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = root;
        using var nst = System.Diagnostics.Process.Start(start)!;
        nst.StandardInput.Close();
        var said = nst.StandardOutput.ReadToEnd();
        Assert.True(nst.WaitForExit(60000));
        Assert.Equal(1, nst.ExitCode);
        Assert.Contains("runs in a terminal", said);
        Assert.Empty(Directory.GetFiles(root, "*.chat.json", SearchOption.AllDirectories));
    }
}
