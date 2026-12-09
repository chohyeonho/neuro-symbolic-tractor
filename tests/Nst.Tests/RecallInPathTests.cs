using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>One message of his through the whole skeleton: the chat window, the producer agent's UserPromptSubmit hook with the
/// real Recall over a small case store, the transcript and back; then a case marked as a wrong fit, judged by the Verifier.
/// The ids are those of contracts/recall-in-path.md. The cases are the seeds of data/hippocampus.json.</summary>
[Collection(nameof(InstalledModel))]
public sealed class RecallInPathTests(InstalledModel model) : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory($"nst-recall-path-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static readonly JsonNode Data = Settings.Json(File.ReadAllText(Path.Combine(Repo.Root, "tests", "Nst.Tests", "data", "hippocampus.json")))!;

    static Episode[] Seeds => Data["episodes"].Deserialize<Episode[]>(EpisodeStore.Options)!;

    static string HisLine(string turn) => (string)Data["turns"]![turn]!["hisLine"]!;

    /// <summary>The JSON Claude Code hands a UserPromptSubmit hook on standard input.</summary>
    static string Payload(string prompt, string session, string cwd, string transcript) => new JsonObject
    {
        ["session_id"] = session, ["transcript_path"] = transcript, ["cwd"] = cwd, ["permission_mode"] = "default",
        ["hook_event_name"] = "UserPromptSubmit", ["prompt"] = prompt,
    }.ToJsonString();

    [Fact]
    public void R02_to_R09_his_message_reaches_the_producer_unchanged_with_the_cases_it_recalls_and_a_misfit_becomes_a_problem_the_verifier_scores()
    {
        var store = new EpisodeStore(Path.Combine(root, "hippocampus"));
        foreach (var seed in Seeds) store.Add(seed);
        var (scolding, rushed) = (Seeds[0], Seeds[1]);
        var strategies = new Store(Path.Combine(root, "store"));
        var journals = new PromptJournals(new ChatJournal(Path.Combine(root, "chat.json")), new OrderJournal(Path.Combine(root, "orders.json")),
            new RecallJournal(Path.Combine(root, "recall.jsonl")));
        // The producer's work state: one open order, and one done, which is not work in hand.
        const string Open = "Review the said-vs-answer branch";
        journals.Orders.Add(WorkOrder.Parse(root, Open, 4000));
        var done = journals.Orders.Add(WorkOrder.Parse(root, "Build the chat window", 4000));
        journals.Orders.Put(done with { State = OrderState.Done, Result = "built" });

        // The fake producer stands in for Claude Code: it runs the hook as Claude Code does, then answers with the context it got.
        using var hook = new RecallHook(store, strategies, () => new Embedder(model.Home));
        var file = Path.Combine(root, "t.jsonl");
        var producer = new HookedProducer(file, text => hook.Reply(Payload(text, "s-1", root, file), _ => journals));
        var (unrelated, presumption) = (HisLine("unrelated"), HisLine("presumption"));
        var pane = new FakePane(unrelated, presumption);
        new ChatWindow(pane, producer, journals.Chat, new(4000, 2000, 60000, 3)).Run();

        // R2: his text reaches the producer as he typed it, and the transcript holds it unchanged.
        Assert.Equal([unrelated, presumption], producer.Received);
        Assert.Equal([unrelated, presumption], new Transcript(file).After(0).Where(e => e.Role == "user").Select(e => e.Text));
        Assert.All(journals.Chat.Records(), r => Assert.Equal(ChatState.Printed, r.State));

        // R5: a line that calls up no case gets 0 cases, and the hook adds nothing.
        Assert.Null(producer.Replies[0]);

        // R2, R6: the hook's reply is context only, and the recalled case's lesson is in it.
        var reply = JsonNode.Parse(producer.Replies[1]!)!.AsObject();
        Assert.Equal(["hookSpecificOutput"], reply.Select(p => p.Key));
        var output = reply["hookSpecificOutput"]!.AsObject();
        Assert.Equal(["hookEventName", "additionalContext"], output.Select(p => p.Key));
        Assert.Equal("UserPromptSubmit", (string)output["hookEventName"]!);
        var context = (string)output["additionalContext"]!;
        Assert.StartsWith("[NST CASE MEMORY]", context);
        Assert.EndsWith("[/NST CASE MEMORY]", context);
        Assert.Contains($"The lesson: {rushed.ShouldHaveDone}", context);
        Assert.Contains($"The judgment that was wrong: {rushed.Cause}", context);
        Assert.True(context.IndexOf(rushed.Id, StringComparison.Ordinal) < context.IndexOf(scolding.Id, StringComparison.Ordinal), context);
        // The answer that echoes the context comes back through the transcript and prints in the window.
        Assert.Contains($"The lesson: {rushed.ShouldHaveDone}", pane.Shown.ToString());

        // R4, R7: each recall is one row: the prompt's chat message, the query, and the cases shown with their scores.
        var rows = journals.Recalls.Recalls();
        Assert.Equal([(1L, (long?)1, "s-1"), (2L, (long?)2, "s-1")], rows.Select(r => (r.Id, r.Prompt, r.Session)));
        Assert.Equal(string.Join('\n', unrelated, Open), rows[0].Query);
        Assert.Equal(string.Join('\n', presumption, unrelated, Open), rows[1].Query);
        Assert.Empty(rows[0].Cases);
        Assert.Empty(rows[0].Scores);
        Assert.Equal([rushed.Id, scolding.Id], rows[1].Cases);
        Assert.Equal(2, rows[1].Scores.Length);
        Assert.True(rows[1].Scores[0] > 0);

        // R8: a misfit names a case its recall showed; any other is refused and nothing is written.
        Assert.Throws<InvalidOperationException>(() => journals.Recalls.Misfit(1, rushed.Id, "owner"));
        Assert.Throws<InvalidOperationException>(() => journals.Recalls.Misfit(9, rushed.Id, "owner"));
        journals.Recalls.Misfit(2, rushed.Id, "owner");
        Assert.Equal([(2L, rushed.Id, "owner")], journals.Recalls.Misfits().Select(m => (m.Recall, m.Case, m.By)));

        // R9: the misfit is a problem of the Verifier's set, judged through the same Recall.
        var problem = Assert.Single(journals.Recalls.Problems());
        Assert.Equal(rows[1].Query, problem.Text);
        Assert.Empty(problem.Relevant);
        Assert.Equal([rushed.Id], problem.Misfits!);
        using var embedder = new Embedder(model.Home);
        var recall = new Recall(store, embedder, Gpu.Shared, Settings.Positive("RecallLimit"));
        var verifier = new Verifier(recall, new Jev(new Fits(), "jev-test", () => "k"), new CheckedLean(),
            Path.Combine(AppContext.BaseDirectory, "lean", "Article0.lean"), SaidCheck.Floor());
        // Weights that still call the misfit up solve nothing more; weights that leave it out solve the problem and are approved.
        var still = verifier.Verify([problem], [], strategies.Strategy(), new Strategy(0, 2, 0));
        Assert.False(still.Approved);
        Assert.Equal((0, 0), ((int)still.Evidence["before"]!, (int)still.Evidence["after"]!));
        var fixes = verifier.Verify([problem], [], strategies.Strategy(), new Strategy(0, 0, 1));
        Assert.True(fixes.Approved, fixes.Evidence.ToJsonString());
        Assert.Equal((0, 1), ((int)fixes.Evidence["before"]!, (int)fixes.Evidence["after"]!));
    }

    [Fact]
    public void R10_the_producers_settings_hold_one_recall_hook_beside_their_other_hooks_however_often_nst_up_writes_them()
    {
        var settings = Path.Combine(root, ".nst", AgentPanes.SessionName(root) + ".producer-settings.json");
        Assert.Equal(settings, AgentPanes.ProducerSettings(AgentPanes.SessionName(root), Path.Combine(root, ".nst", "machine.json")));
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        // A key and hooks that are not nst's recall hook stay as they are.
        var guard = """{"matcher":"*","hooks":[{"type":"command","command":"g","args":["guard-hook"]}]}""";
        var other = """{"type":"command","command":"other","args":["prompt"]}""";
        File.WriteAllText(settings, """{"model":"m","hooks":{"PreToolUse":[""" + guard + """],"UserPromptSubmit":[{"hooks":[""" + other + "]}]}}");
        RecallHook.Register(settings, ["C:/tools/nst.exe"]);
        var once = File.ReadAllText(settings);
        RecallHook.Register(settings, ["C:/tools/nst.exe"]);
        Assert.Equal(once, File.ReadAllText(settings));
        // An nst that moved replaces its entry instead of adding a second one.
        RecallHook.Register(settings, ["C:/new/dotnet.exe", "C:/new/nst.dll"]);
        var json = Settings.Json(File.ReadAllText(settings))!;
        Assert.Equal("m", (string?)json["model"]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(guard), Assert.Single(json["hooks"]!["PreToolUse"]!.AsArray())));
        var commands = json["hooks"]!["UserPromptSubmit"]!.AsArray().SelectMany(g => g!["hooks"]!.AsArray()).ToList();
        Assert.Equal(2, commands.Count);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(other), commands[0]));
        Assert.Equal(("command", "C:/new/dotnet.exe"), ((string?)commands[1]!["type"], (string?)commands[1]!["command"]));
        Assert.Equal(["C:/new/nst.dll", "recall-hook"], commands[1]!["args"]!.AsArray().Select(a => (string?)a));
        // A file not written yet holds the hook alone.
        var fresh = Path.Combine(root, "fresh", "s.producer-settings.json");
        RecallHook.Register(fresh, ["C:/tools/nst.exe"]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"hooks":{"UserPromptSubmit":[{"hooks":[{"type":"command","command":"C:/tools/nst.exe","args":["recall-hook"]}]}]}}"""),
            Settings.Json(File.ReadAllText(fresh))));
        // The producer starts with the machine file's GuardArguments naming that file, which keep their own form.
        var machine = new Dictionary<string, IReadOnlyList<string>> { ["GuardArguments"] = ["--settings", "{hooks}"] };
        Assert.Equal(["claude", "--x", "--settings", settings], AgentPanes.ProducerProgram(["claude", "--x"], machine, settings)!);
        var own = new Dictionary<string, IReadOnlyList<string>> { ["GuardArguments"] = ["--config={hooks}"] };
        Assert.Equal(["claude", "--config=" + settings], AgentPanes.ProducerProgram(["claude"], own, settings)!);
        // A machine file without GuardArguments, as on his machine, still hands the producer that file, as ["--settings","{hooks}"] would.
        Assert.Equal(["claude", "--settings", settings], AgentPanes.ProducerProgram(["claude"], new Dictionary<string, IReadOnlyList<string>>(), settings)!);
        // GuardArguments naming no {hooks} give the producer no settings file of nst's.
        Assert.Null(AgentPanes.ProducerProgram(["claude"], new Dictionary<string, IReadOnlyList<string>> { ["GuardArguments"] = ["--plain"] }, settings));
    }

    [Fact]
    public void R01_R03_R08_nst_reads_claude_codes_payload_on_standard_input_adds_nothing_for_no_case_and_refuses_a_misfit_never_shown()
    {
        var work = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;
        var line = HisLine("unrelated");
        Assert.Equal((0, ""), Run(work, Payload(line, "s-9", work, Path.Combine(root, "t.jsonl")), "recall-hook"));
        // R3: the journal of the agents' session nst up opens for the folder the producer started in, here the payload's cwd
        // since no CLAUDE_PROJECT_DIR is set, beside the machine file.
        var journal = new RecallJournal(Path.Combine(root, ".nst", AgentPanes.SessionName(work) + ".recall.jsonl"));
        var row = Assert.Single(journal.Recalls());
        Assert.Equal(("s-9", null, line), (row.Session, row.Prompt, row.Query));
        Assert.Empty(row.Cases);
        // R1: another event fails the action, which Claude Code does not take as a block.
        Assert.Equal(1, Run(work, Payload(line, "s-9", work, "t.jsonl").Replace("UserPromptSubmit", "PreToolUse", StringComparison.Ordinal), "recall-hook").Code);
        Assert.Single(journal.Recalls());
        // R1: a payload without session_id or transcript_path, or with a transcript_path that is not a string, fails the action
        // and journals nothing.
        foreach (var (key, value) in new (string, JsonNode?)[] { ("session_id", null), ("transcript_path", null), ("transcript_path", 5) })
        {
            var payload = JsonNode.Parse(Payload(line, "s-9", work, "t.jsonl"))!.AsObject();
            if (value is null) payload.Remove(key);
            else payload[key] = value;
            Assert.Equal((key, 1), (key, Run(work, payload.ToJsonString(), "recall-hook").Code));
            Assert.Single(journal.Recalls());
        }
        // R8: nst misfit refuses a case the recall did not show.
        var (code, said) = Run(work, "", "misfit", "1", Seeds[1].Id);
        Assert.Equal(1, code);
        Assert.Contains("did not show", said);
        Assert.Empty(journal.Misfits());
    }

    [Fact]
    public void R03_a_prompt_after_the_producer_moved_folders_uses_the_session_nst_up_opened()
    {
        // The producer started in work, where nst up opened its session, then moved into sub: Claude Code gives the hook the
        // folder it started in as CLAUDE_PROJECT_DIR and its current folder as the payload's cwd.
        var work = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(work, "sub")).FullName;
        Assert.Equal((0, ""), RunAs(sub, work, Payload(HisLine("unrelated"), "s-9", sub, Path.Combine(root, "t.jsonl")), "recall-hook"));
        Assert.Single(new RecallJournal(Path.Combine(root, ".nst", AgentPanes.SessionName(work) + ".recall.jsonl")).Recalls());
        Assert.False(File.Exists(Path.Combine(root, ".nst", AgentPanes.SessionName(sub) + ".recall.jsonl")));
    }

    [Fact]
    public void R09_the_verifier_counts_only_the_cases_the_hook_shows()
    {
        // Three cases of one form whose fields escape to six characters each ('<' is <): the hook's reply fits two of them.
        var store = new EpisodeStore(Path.Combine(root, "hippocampus"));
        var wide = new string('<', 300);
        foreach (var id in new[] { "wide-1", "wide-2", "wide-3" })
            store.Add(new Episode(id, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), new Situation(["keystone"], wide), wide, Feeling.None, wide, wide, []));
        var strategies = new Store(Path.Combine(root, "store"));
        var journals = new PromptJournals(new ChatJournal(Path.Combine(root, "chat.json")), new OrderJournal(Path.Combine(root, "orders.json")),
            new RecallJournal(Path.Combine(root, "recall.jsonl")));
        using var hook = new RecallHook(store, strategies, () => new Embedder(model.Home));
        Assert.NotNull(hook.Reply(Payload("keystone", "s-1", root, Path.Combine(root, "t.jsonl")), _ => journals));
        var row = Assert.Single(journals.Recalls.Recalls());
        Assert.Equal(2, row.Cases.Length);
        // The Verifier's retrieval for the recall's query is what the hook showed, not the third case it left out.
        using var embedder = new Embedder(model.Home);
        var recall = new Recall(store, embedder, Gpu.Shared, Settings.Positive("RecallLimit"));
        Assert.Equal(row.Cases, recall.Retrieve([new Problem(row.Query, [])], [strategies.Strategy()])[0][0]);
    }

    [Fact]
    public void R04_R07_a_prompt_queued_twice_is_the_message_the_chat_window_is_sending()
    {
        var journals = new PromptJournals(new ChatJournal(Path.Combine(root, "chat.json")), new OrderJournal(Path.Combine(root, "orders.json")),
            new RecallJournal(Path.Combine(root, "recall.jsonl")));
        // The window is sending the first "continue" (its mark is set); "check the build" and a second "continue" wait behind it.
        journals.Chat.Put(new ChatRecord(1, "continue", ChatState.Typed, 5));
        journals.Chat.Put(new ChatRecord(2, "check the build", ChatState.Typed, -1));
        journals.Chat.Put(new ChatRecord(3, "continue", ChatState.Typed, -1));
        using var hook = new RecallHook(new EpisodeStore(Path.Combine(root, "hippocampus")), new Store(Path.Combine(root, "store")), () => new Embedder(model.Home));
        Assert.Null(hook.Reply(Payload("continue", "s-1", root, Path.Combine(root, "t.jsonl")), _ => journals));
        var row = Assert.Single(journals.Recalls.Recalls());
        Assert.Equal(1L, row.Prompt);
        Assert.Equal("continue", row.Query);
    }

    [Fact]
    public void R06_each_field_is_one_line_of_at_most_300_characters()
    {
        var seed = Seeds[1];
        // A line break inside a field does not add a line: the case is its id line and four.
        Assert.Equal(5, RecallHook.Case(seed with { ShouldHaveDone = "first step\nsecond step" }).Split('\n').Length);
        // A field over 300 characters is cut to 300 with its "...".
        var cut = RecallHook.Case(seed with { Act = new string('a', 301) });
        Assert.Contains("my act was: " + new string('a', 297) + "...", cut, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('a', 298), cut, StringComparison.Ordinal);
    }

    /// <summary>Runs nst as a separate process in folder cwd, with this test's folder as its home, no CLAUDE_PROJECT_DIR and input on
    /// standard input.</summary>
    (int Code, string Out) Run(string cwd, string input, params string[] args) => RunAs(cwd, null, input, args);

    /// <summary>Runs nst as Run does, with CLAUDE_PROJECT_DIR set to projectDir when given and removed otherwise, so a test run
    /// inside Claude Code does not inherit the host's.</summary>
    (int Code, string Out) RunAs(string cwd, string? projectDir, string input, params string[] args)
    {
        var start = new ProcessStartInfo(DotnetHost.Path, [typeof(RecallHook).Assembly.Location, .. args])
        {
            WorkingDirectory = cwd, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
        };
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = root;
        if (projectDir is null) start.Environment.Remove("CLAUDE_PROJECT_DIR");
        else start.Environment["CLAUDE_PROJECT_DIR"] = projectDir;
        using var nst = Process.Start(start)!;
        nst.StandardInput.Write(input);
        nst.StandardInput.Close();
        var output = nst.StandardOutput.ReadToEndAsync();
        nst.StandardError.ReadToEnd();
        Assert.True(nst.WaitForExit(60000));
        return (nst.ExitCode, output.Result);
    }

    /// <summary>A producer that runs the hook on each message as Claude Code would, then writes the message and an answer that
    /// echoes the context it got into a transcript file the way the agent does.</summary>
    sealed class HookedProducer(string file, Func<string, string?> hook) : IProducerLink
    {
        readonly Transcript transcript = new(file);

        int replies;

        public List<string> Received { get; } = [];

        public List<string?> Replies { get; } = [];

        public bool Running() => true;

        public string? Session => "s-1";

        public void Send(string text)
        {
            Received.Add(text);
            var reply = hook(text);
            Replies.Add(reply);
            var context = reply is null ? "no case" : (string)JsonNode.Parse(reply)!["hookSpecificOutput"]!["additionalContext"]!;
            ChatLinkTests.Append(file, ChatLinkTests.Owner(text), ChatLinkTests.Block($"m{++replies}", "end_turn", "text", "the context I got:\n" + context),
                ChatLinkTests.Bookkeeping());
        }

        public long End() => transcript.End();

        public IReadOnlyList<TranscriptEntry> After(long position) => transcript.After(position);
    }

    /// <summary>A Jev that finds every case a fit.</summary>
    sealed class Fits : IJevTransport
    {
        public string Send(string request, string key) => new JsonObject
        {
            ["answers"] = new JsonObject(JsonNode.Parse(request)!["questions"]!.AsObject().Select(q => KeyValuePair.Create(q.Key, (JsonNode?)new JsonObject { ["noul"] = 0.9 }))),
        }.ToJsonString();
    }

    /// <summary>A Lean that checks Article 0.</summary>
    sealed class CheckedLean : ILeanRunner
    {
        public (int Code, string Output) Check(string file) => (0, "");
    }
}
