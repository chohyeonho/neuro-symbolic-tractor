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
    static string Owner(string text) => new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = text } }.ToJsonString();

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

    /// <summary>The lines the agent writes for a prompt that arrives while it is mid-turn: the queue taking it, the queue
    /// handing it over, and the prompt folded into the running turn as an attachment of the kind mode.</summary>
    internal static string[] Queued(string text, string mode = "prompt") =>
    [
        new JsonObject { ["type"] = "queue-operation", ["operation"] = "enqueue", ["sessionId"] = "s-1" }.ToJsonString(),
        new JsonObject { ["type"] = "queue-operation", ["operation"] = "remove", ["sessionId"] = "s-1", ["content"] = text }.ToJsonString(),
        new JsonObject { ["type"] = "attachment", ["attachment"] = new JsonObject { ["type"] = "queued_command", ["prompt"] = text, ["commandMode"] = mode } }.ToJsonString(),
    ];

    internal static void Append(string file, params string[] lines) => File.AppendAllText(file, string.Concat(lines.Select(l => l + "\n")), Utf8);

    [Fact]
    public void A_prompt_queued_while_the_agent_was_mid_turn_reads_as_the_owners_message_and_a_queued_notice_does_not()
    {
        var file = Path.Combine(root, "t.jsonl");
        var transcript = new Transcript(file);
        Append(file, [Owner("busy"), Block("m1", "tool_use", "text", "working"), Block("m1", "tool_use", "tool_use"), ToolResult(),
            .. Queued("a notice", "task-notification"), .. Queued("hi " + Korean), Block("m2", "end_turn", "text", "hello"), Bookkeeping()]);
        var entries = transcript.After(4);
        Assert.Equal([(9L, "user", "hi " + Korean, false), (10, "assistant", "hello", true)], entries.Select(e => (e.Position, e.Role, e.Text, e.EndsTurn)));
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
    public void A_transcript_reads_no_half_written_line_and_reads_a_replaced_file_from_its_start()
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
        var producer = new TranscriptProducer(Path.Combine(root, "t.jsonl"));
        var pane = new FakePane("first\\", "second", "again");
        new ChatWindow(pane, producer, new ChatJournal(Path.Combine(root, "chat.json")), new(4000, 200, 2000, 3)).Run();
        Assert.Equal("producer [1]:\nworking on it\n\nfirst\nsecond done\n\nproducer [2]:\nworking on it\n\nagain done\n\n", pane.Shown.ToString());
        Assert.All(new ChatJournal(Path.Combine(root, "chat.json")).Records(), r => Assert.Equal(ChatState.Printed, r.State));
    }

    /// <summary>A producer that writes what it is sent, and its answer, into a transcript file the way the agent does.</summary>
    sealed class TranscriptProducer(string file) : IProducerLink
    {
        readonly Transcript transcript = new(file);

        int replies;

        public bool Running() => true;

        public string? Session => "s-1";

        public void Send(string text)
        {
            var id = $"m{++replies}";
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
