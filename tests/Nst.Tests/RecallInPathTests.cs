using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>One message of his through the whole skeleton: the chat window hands it to the producer with the cases the real
/// Recall calls up from a small case store printed under his line, the transcript and back; then a case marked as a wrong
/// fit, judged by the Verifier. The ids are those of contracts/recall-in-path.md. The cases are the seeds of data/hippocampus.json.</summary>
[Collection(nameof(InstalledModel))]
public sealed class RecallInPathTests(InstalledModel model) : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory($"nst-recall-path-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static readonly JsonNode Data = Settings.Json(File.ReadAllText(Path.Combine(Repo.Root, "tests", "Nst.Tests", "data", "hippocampus.json")))!;

    static Episode[] Seeds => Data["episodes"].Deserialize<Episode[]>(EpisodeStore.Options)!;

    static string HisLine(string turn) => (string)Data["turns"]![turn]!["hisLine"]!;

    /// <summary>The chat window's limits in these tests.</summary>
    static readonly ChatLimits Window = new(4000, 2000, 60000, 3);

    PromptJournals Journals() => new(new ChatJournal(Path.Combine(root, "chat.json")), new OrderJournal(Path.Combine(root, "orders.json")),
        new RecallJournal(Path.Combine(root, "recall.jsonl")));

    [Fact]
    public void R01_to_R09_his_message_reaches_the_producer_with_the_cases_it_recalls_under_his_line_and_a_misfit_becomes_a_problem_the_verifier_scores()
    {
        var store = new EpisodeStore(Path.Combine(root, "hippocampus"));
        foreach (var seed in Seeds) store.Add(seed);
        var (scolding, rushed) = (Seeds[0], Seeds[1]);
        var strategies = new Store(Path.Combine(root, "store"));
        var journals = Journals();
        // The producer's work state: one open order, and one done, which is not work in hand.
        const string Open = "Review the said-vs-answer branch";
        journals.Orders.Add(WorkOrder.Parse(root, Open, 4000));
        var done = journals.Orders.Add(WorkOrder.Parse(root, "Build the chat window", 4000));
        journals.Orders.Put(done with { State = OrderState.Done, Result = "built" });

        using var recall = new PromptRecall(store, strategies, () => new Embedder(model.Home), journals);
        var file = Path.Combine(root, "t.jsonl");
        var producer = new EchoProducer(file);
        var (unrelated, presumption) = (HisLine("unrelated"), HisLine("presumption"));
        var pane = new FakePane(unrelated, presumption);
        new ChatWindow(pane, producer, journals.Chat, Window, recall: recall).Run();

        // R1, R5: a line that calls up no case goes alone; a line that calls one up carries the block under it, unchanged above it.
        Assert.Equal(unrelated, producer.Received[0]);
        var handed = producer.Received[1];
        Assert.StartsWith(presumption + "\n\n[NST CASE MEMORY]\n", handed);
        Assert.EndsWith("\n[/NST CASE MEMORY]", handed);
        // R2: the transcript holds what was handed, and the window found each message in it and printed its answer.
        Assert.Equal(producer.Received, new Transcript(file).After(0).Where(e => e.Role == "user").Select(e => e.Text));
        Assert.All(journals.Chat.Records(), r => Assert.Equal(ChatState.Printed, r.State));

        // R6: the block holds the recalled case's lesson and cause, in the order recalled.
        Assert.Contains($"The lesson: {rushed.ShouldHaveDone}", handed);
        Assert.Contains($"The judgment that was wrong: {rushed.Cause}", handed);
        Assert.True(handed.IndexOf(rushed.Id, StringComparison.Ordinal) < handed.IndexOf(scolding.Id, StringComparison.Ordinal), handed);
        // The answer that echoes what it got comes back through the transcript and prints in the window.
        Assert.Contains($"The lesson: {rushed.ShouldHaveDone}", pane.Shown.ToString());

        // R4, R7: each recall is one row: his chat message, the producer's session, the query, and the cases shown with their scores.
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
        var retrieval = new Recall(store, embedder, Gpu.Shared, Settings.Positive("RecallLimit"));
        var verifier = new Verifier(retrieval, new Jev(new Fits(), "jev-test", () => "k"), new CheckedLean(),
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
    public void R01_R03_a_recall_that_fails_sends_his_line_alone_once_and_says_so()
    {
        var store = new EpisodeStore(Path.Combine(root, "hippocampus"));
        foreach (var seed in Seeds) store.Add(seed);
        var journals = Journals();
        using var recall = new PromptRecall(store, new Store(Path.Combine(root, "store")), () => throw new IOException("no model"), journals);
        var producer = new EchoProducer(Path.Combine(root, "t.jsonl"));
        var line = HisLine("presumption");
        var pane = new FakePane(line);
        new ChatWindow(pane, producer, journals.Chat, Window, recall: recall).Run();
        Assert.Equal([line], producer.Received);
        Assert.Contains("nst: message 1: no past cases recalled (IOException); his line goes alone\n", pane.Shown.ToString());
        Assert.Equal(ChatState.Printed, Assert.Single(journals.Chat.Records()).State);
    }

    [Fact]
    public void R02_only_his_line_alone_or_with_a_whole_case_block_under_it_counts_as_his_message()
    {
        Assert.True(PromptRecall.Carries("continue", "continue"));
        Assert.True(PromptRecall.Carries("continue\n\n[NST CASE MEMORY]\nCase a\n[/NST CASE MEMORY]", "continue"));
        Assert.False(PromptRecall.Carries("continue please", "continue"));
        Assert.False(PromptRecall.Carries("continue\n\n[NST CASE MEMORY]\nCase a", "continue"));
        Assert.False(PromptRecall.Carries("continue\n\nmore", "continue"));
    }

    [Fact]
    public void R08_nst_misfit_refuses_a_case_never_shown_and_writes_nothing()
    {
        var work = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;
        var (code, said) = Run(work, null, "misfit", "1", Seeds[1].Id);
        Assert.Equal(1, code);
        Assert.Contains("is not in the recall journal", said);
        Assert.False(File.Exists(Path.Combine(root, ".nst", AgentPanes.SessionName(work) + ".recall.jsonl")));
    }

    [Fact]
    public void R08_nst_misfit_run_after_the_producer_moved_folders_marks_in_the_session_nst_up_opened()
    {
        // The producer started in work, where nst up opened its session, then moved into sub: Claude Code gives the shell it runs
        // nst misfit in the folder it started in as CLAUDE_PROJECT_DIR.
        var work = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(work, "sub")).FullName;
        var journal = Path.Combine(root, ".nst", AgentPanes.SessionName(work) + ".recall.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        new RecallJournal(journal).Add("s-9", 1, "query", [new Recalled(Seeds[1], 1, false)]);
        var (code, said) = Run(sub, work, "misfit", "1", Seeds[1].Id);
        Assert.True(code == 0, said);
        Assert.Equal([(1L, Seeds[1].Id, "owner")], new RecallJournal(journal).Misfits().Select(m => (m.Recall, m.Case, m.By)));
        Assert.False(File.Exists(Path.Combine(root, ".nst", AgentPanes.SessionName(sub) + ".recall.jsonl")));
    }

    [Fact]
    public void R09_the_verifier_counts_only_the_cases_shown_under_his_line()
    {
        // Three cases of one form whose fields are 300 characters each: each field is cut to its 300, and the block shows each case once.
        var store = new EpisodeStore(Path.Combine(root, "hippocampus"));
        var wide = new string('<', 300);
        foreach (var id in new[] { "wide-1", "wide-2", "wide-3" })
            store.Add(new Episode(id, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), new Situation(["keystone"], wide), wide, Feeling.None, wide, wide, []));
        var strategies = new Store(Path.Combine(root, "store"));
        var journals = Journals();
        using var recall = new PromptRecall(store, strategies, () => new Embedder(model.Home), journals);
        var handed = recall.Under(new ChatRecord(1, "keystone", ChatState.Typed, 0), "s-1");
        var row = Assert.Single(journals.Recalls.Recalls());
        Assert.Equal(["wide-1", "wide-2", "wide-3"], row.Cases.Order());
        Assert.Equal(row.Cases.Length, handed.Split('\n').Count(l => l.StartsWith("Case wide-", StringComparison.Ordinal)));
        // The Verifier's retrieval for the recall's query is what was shown, not the cases left out.
        using var embedder = new Embedder(model.Home);
        var retrieval = new Recall(store, embedder, Gpu.Shared, Settings.Positive("RecallLimit"));
        Assert.Equal(row.Cases, retrieval.Retrieve([new Problem(row.Query, [])], [strategies.Strategy()])[0][0]);
    }

    [Fact]
    public void R06_each_field_is_one_line_of_at_most_300_characters()
    {
        var seed = Seeds[1];
        // A line break inside a field does not add a line: the case is its id line and four.
        Assert.Equal(5, PromptRecall.Case(seed with { ShouldHaveDone = "first step\nsecond step" }).Split('\n').Length);
        // A field over 300 characters is cut to 300 with its "...".
        var cut = PromptRecall.Case(seed with { Act = new string('a', 301) });
        Assert.Contains("my act was: " + new string('a', 297) + "...", cut, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('a', 298), cut, StringComparison.Ordinal);
    }

    /// <summary>Runs nst as a separate process in folder cwd, with this test's folder as its home, and CLAUDE_PROJECT_DIR set to
    /// projectDir when given and removed otherwise, so a test run inside Claude Code does not inherit the host's.</summary>
    (int Code, string Out) Run(string cwd, string? projectDir, params string[] args)
    {
        var start = new ProcessStartInfo(DotnetHost.Path, [typeof(PromptRecall).Assembly.Location, .. args])
        {
            WorkingDirectory = cwd, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = root;
        if (projectDir is null) start.Environment.Remove("CLAUDE_PROJECT_DIR");
        else start.Environment["CLAUDE_PROJECT_DIR"] = projectDir;
        using var nst = Process.Start(start)!;
        nst.StandardInput.Close();
        var output = nst.StandardOutput.ReadToEndAsync();
        nst.StandardError.ReadToEnd();
        Assert.True(nst.WaitForExit(60000));
        return (nst.ExitCode, output.Result);
    }

    /// <summary>A producer that takes what the window hands it, writes it and an answer that echoes it into a transcript file the
    /// way the agent does.</summary>
    sealed class EchoProducer(string file) : IProducerLink
    {
        readonly Transcript transcript = new(file);

        int replies;

        public List<string> Received { get; } = [];

        public bool Running() => true;

        public string? Session => "s-1";

        public void Send(string text)
        {
            Received.Add(text);
            ChatLinkTests.Append(file, ChatLinkTests.Owner(text), ChatLinkTests.Block($"m{++replies}", "end_turn", "text", "what I got:\n" + text),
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
