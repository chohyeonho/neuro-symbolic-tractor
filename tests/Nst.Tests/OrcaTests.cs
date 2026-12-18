using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>An agents' session whose producer runs on a window in an Orca tab opens its consumers and workers as Orca terminals,
/// as skim did, hands its orders there with no Herdr, and hears a consumer's tell through its inbox. Orca's CLI is faked here: it
/// keeps terminals, worktrees and repositories as orca.exe answers them, and a terminal it starts runs a fake agent that writes the
/// session record and transcript nst agent writes.</summary>
public sealed class OrcaTests : IDisposable
{
    readonly string home = Path.Combine(Path.GetTempPath(), "nst-orca-" + Guid.NewGuid().ToString("N")[..8]);
    readonly AgentFiles files;
    readonly FakeOrca orca = new();

    public OrcaTests()
    {
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable(Settings.TestHomeVariable, home);
        files = new(Path.Combine(home, "sessions"), Path.Combine(home, "projects"));
        orca.Started = (handle, id) => orca.Records[handle] = new SessionRecord(files, Environment.ProcessId, id);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Settings.TestHomeVariable, null);
        // git keeps its objects read-only, so a test repository may stay behind in the temp folder.
        try { Directory.Delete(home, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static IReadOnlyList<string> Program(string role, string id) => ["nst", "agent", role, id];

    string Folder(string name)
    {
        var folder = Path.Combine(home, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    OrcaConsumerTabs Tabs(string session = "nst-test", Func<string, string?>? checkout = null) =>
        new(orca, session, Program, files, 5000, checkout);

    [Fact]
    public void A_consumer_tab_opens_as_an_Orca_terminal_in_its_folders_workspace_titled_by_its_label()
    {
        var folder = Folder("consumer-1");
        orca.Worktrees.Add(folder);
        var link = Tabs().Open(folder, "consumer-1", research: false);

        var create = orca.Calls.Single(c => c[0] == "terminal" && c[1] == "create");
        Assert.Equal("path:" + folder.Replace('\\', '/'), FakeOrca.Opt(create, "--worktree"));
        Assert.Equal("consumer-1", FakeOrca.Opt(create, "--title"));
        var command = FakeOrca.Opt(create, "--command")!;
        Assert.Contains("Set-Location -LiteralPath '" + folder + "'", command);
        Assert.Contains("'consumer' '" + link.Session + "'", command);
        Assert.True(link.Running());
        Assert.NotNull(Tabs().Find("consumer-1"));
    }

    [Fact]
    public void A_folder_Orca_shows_no_workspace_for_opens_under_its_repository_checkout_added_to_Orca_first()
    {
        var main = Folder("repo");
        var folder = Folder("repo-wt");
        Tabs(checkout: _ => main).Open(folder, "consumer-2", research: true);

        Assert.Contains(orca.Calls, c => c[0] == "repo" && c[1] == "add" && FakeOrca.Opt(c, "--path") == main.Replace('\\', '/'));
        var create = orca.Calls.Single(c => c[0] == "terminal" && c[1] == "create");
        Assert.Equal("path:" + main.Replace('\\', '/'), FakeOrca.Opt(create, "--worktree"));
        // The line still moves to the consumer's own folder, and a research order runs nst agent research.
        Assert.Contains("Set-Location -LiteralPath '" + folder + "'", FakeOrca.Opt(create, "--command"));
        Assert.Contains("'research'", FakeOrca.Opt(create, "--command"));
    }

    [Fact]
    public void Another_nst_process_of_the_session_finds_and_closes_the_tab_by_its_label()
    {
        var folder = Folder("c3");
        orca.Worktrees.Add(folder);
        Tabs().Open(folder, "consumer-3", research: false);

        var other = Tabs();
        Assert.NotNull(other.Find("consumer-3"));
        other.Close("consumer-3");

        Assert.Contains(orca.Calls, c => c[0] == "terminal" && c[1] == "close" && c.Contains("--tab"));
        Assert.Null(Tabs().Find("consumer-3"));
    }

    [Fact]
    public void A_tab_closed_in_Orca_is_found_no_more()
    {
        var folder = Folder("c4");
        orca.Worktrees.Add(folder);
        var link = (OrcaAgent)Tabs().Open(folder, "consumer-4", research: false);
        orca.Terminals.RemoveAll(t => t.Handle == link.Handle);

        Assert.Null(Tabs().Find("consumer-4"));
    }

    [Fact]
    public void An_order_goes_to_an_Orca_consumer_tab_and_is_done_once_its_consumer_tells_the_producer_its_result_document()
    {
        var folder = Folder("work");
        orca.Worktrees.Add(folder);
        var document = Path.Combine(home, "1_result.md");
        File.WriteAllText(document, "result");
        orca.Sent = (handle, text) =>
        {
            var record = orca.Records[handle];
            record.Owner(text);
            record.Tool(new ToolCall("tell", [AgentPanes.ProducerTab, document], null), "told producer");
            record.Answer("done");
        };
        var journal = new OrderJournal(Path.Combine(home, "orders.json"));
        journal.Add(WorkOrder.Parse(folder, "fix the thing\n- in src/x.cs", 14000), _ => document);
        var pane = new Pane();
        var handoff = new Handoff(pane, Tabs(), journal, new(14000, 4, 3, 600000, 2000), TimeProvider.System);

        for (var i = 0; i < 5 && journal.Records()[0].State != OrderState.Done; i++) { handoff.Step(); Drain(); }

        var order = journal.Records()[0];
        Assert.Equal(OrderState.Done, order.State);
        Assert.Equal(document, order.Report);
        // The task reached the consumer whole, its line ends kept, and through its inbox, never typed into the terminal.
        Assert.Equal(order.Task, orca.Taken.Single());
        Assert.DoesNotContain(orca.Calls, c => c[0] == "terminal" && c[1] == "send");
        Assert.Contains(orca.Calls, c => c[0] == "terminal" && c[1] == "rename" && FakeOrca.Opt(c, "--title") == "consumer-1");
    }

    /// <summary>Hands each fake agent the text waiting in its session's inbox, as nst agent takes it.</summary>
    void Drain()
    {
        foreach (var (handle, record) in orca.Records.ToList())
            foreach (var text in OrcaSeat.Take(OrcaSeat.Inbox(files, record.Id)))
            {
                orca.Taken.Add(text);
                orca.Sent?.Invoke(handle, text);
            }
    }

    [Fact]
    public void A_new_worktree_is_made_by_Orca_with_no_parent_under_its_repository()
    {
        var main = Folder("gitrepo");
        Assert.Equal(0, Proc.Run("git", ["init", "-q", main], main, 30000).Code);
        Proc.Run("git", ["-C", main, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty", "-m", "first"], main, 30000);
        orca.Repos.Add(("repo-1", main));
        var made = new OrcaWorkFolders(orca, new GitWorkFolders()).Add(main, "consumer-5");

        var create = orca.Calls.Single(c => c[0] == "worktree" && c[1] == "create");
        Assert.Equal("id:repo-1", FakeOrca.Opt(create, "--repo"));
        Assert.Equal("consumer-5", FakeOrca.Opt(create, "--name"));
        Assert.Contains("--no-parent", create);
        Assert.Equal(Path.GetFullPath(Path.Combine(home, "orca", "consumer-5")), made);
    }

    [Fact]
    public void A_producers_worker_runs_in_an_Orca_tab_of_its_own_whose_answer_comes_back_and_whose_tab_then_closes()
    {
        var folder = Folder("wk");
        orca.Worktrees.Add(folder);
        orca.Sent = (handle, text) => { orca.Records[handle].Owner(text); orca.Records[handle].Answer("found it"); };

        using var stop = new CancellationTokenSource();
        var agent = Task.Run(() => { while (!stop.IsCancellationRequested) { Drain(); Thread.Sleep(20); } });
        var answer = OrcaWorkers.Hire(Tabs(), folder, "look for it", research: false, 5000, 50);
        stop.Cancel();
        agent.Wait();

        Assert.Equal("found it", answer);
        var create = orca.Calls.Single(c => c[0] == "terminal" && c[1] == "create");
        Assert.StartsWith("producer-worker-", FakeOrca.Opt(create, "--title"));
        Assert.Contains("'worker'", FakeOrca.Opt(create, "--command"));
        Assert.Empty(orca.Terminals);
    }

    [Fact]
    public void A_consumers_tell_reaches_the_Orca_producer_through_the_sessions_inbox()
    {
        var seat = OrcaSeat.Take("nst-seat", "term_p", home);
        Assert.Equal(seat.Pid, OrcaSeat.Live("nst-seat")!.Pid);
        var document = Path.Combine(home, "r.md");
        File.WriteAllText(document, "x");

        var code = Tell.Send(TextWriter.Null, AgentPanes.ProducerTab, document, line => OrcaSeat.Post("nst-seat", line));

        Assert.Equal(0, code);
        Assert.Equal(new[] { document }, OrcaSeat.Taken("nst-seat"));
        Assert.Empty(OrcaSeat.Taken("nst-seat"));
    }

    [Fact]
    public void A_seat_whose_producer_process_ended_is_not_live()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OrcaSeat.File("nst-gone"))!);
        File.WriteAllText(OrcaSeat.File("nst-gone"), new JsonObject { ["producer"] = "t", ["window"] = home, ["pid"] = int.MaxValue, ["started"] = DateTimeOffset.Now.ToString("O") }.ToJsonString());
        Assert.Null(OrcaSeat.Live("nst-gone"));
    }

    [Fact]
    public void A_consumer_turn_that_called_no_tool_goes_back_to_it_as_the_work_to_do_now()
    {
        Assert.Contains("not a readiness check", AgentSession.ConsumerTurn([], "준비됐습니다.", "fix the thing"));
        Assert.Null(AgentSession.ConsumerTurn([new ToolCall("read", ["a"], null)], "done", "fix the thing"));
    }

    [Fact]
    public void An_Orca_answer_gives_its_result_or_the_failure_it_names()
    {
        Assert.Equal("h", OrcaCli.Answer(["terminal", "show"], 0, "{\"ok\":true,\"result\":{\"terminal\":{\"handle\":\"h\"}}}", "")["terminal"]!["handle"]!.GetValue<string>());
        var e = Assert.Throws<InvalidOperationException>(() => OrcaCli.Answer(["terminal", "show"], 1, "{\"ok\":false,\"error\":{\"message\":\"terminal_handle_stale\"}}", ""));
        Assert.Contains("terminal_handle_stale", e.Message);
    }

    sealed class Pane : IChatPane
    {
        public readonly List<string> Lines = [];
        public string? ReadLine() => null;
        public void Write(string text) => Lines.Add(text);
    }

    /// <summary>Orca's CLI as orca.exe answers the calls nst makes, over terminals, worktrees and repositories kept in memory.</summary>
    sealed class FakeOrca : IOrca
    {
        public readonly List<string[]> Calls = [];
        public readonly List<(string Handle, string Title)> Terminals = [];
        public readonly List<string> Worktrees = [];
        public readonly List<(string Id, string Path)> Repos = [];
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, SessionRecord> Records = [];

        /// <summary>Every text an agent took from its inbox.</summary>
        public readonly System.Collections.Concurrent.ConcurrentBag<string> Taken = [];

        /// <summary>What the started terminal's agent does, given its handle and the session id its line names.</summary>
        public Action<string, string>? Started;

        /// <summary>What the agent does with a line typed into its terminal.</summary>
        public Action<string, string>? Sent;

        public static string? Opt(string[] call, string name) => Array.IndexOf(call, name) is var i and >= 0 && i + 1 < call.Length ? call[i + 1] : null;

        public JsonObject Call(params string[] args)
        {
            Calls.Add(args);
            switch ((args[0], args[1]))
            {
                case ("terminal", "create"):
                    var handle = "term_" + Guid.NewGuid().ToString("N")[..8];
                    Terminals.Add((handle, Opt(args, "--title")!));
                    var command = Opt(args, "--command")!;
                    var id = command[(command.LastIndexOf(" '", StringComparison.Ordinal) + 2)..].TrimEnd('\'');
                    Started?.Invoke(handle, id);
                    return new() { ["terminal"] = new JsonObject { ["handle"] = handle } };
                case ("terminal", "list"):
                    return new() { ["terminals"] = new JsonArray([.. Terminals.Select(t => (JsonNode)new JsonObject { ["handle"] = t.Handle, ["title"] = t.Title })]) };
                case ("terminal", "send"):
                    if (!Terminals.Any(t => t.Handle == Opt(args, "--terminal"))) throw new InvalidOperationException("orca terminal send failed: terminal_handle_stale");
                    Sent?.Invoke(Opt(args, "--terminal")!, Opt(args, "--text")!);
                    return [];
                case ("terminal", "rename"):
                    return [];
                case ("terminal", "close"):
                    Terminals.RemoveAll(t => t.Handle == Opt(args, "--terminal"));
                    return [];
                case ("worktree", "list"):
                    return new() { ["worktrees"] = new JsonArray([.. Worktrees.Select(w => (JsonNode)new JsonObject { ["path"] = w.Replace('\\', '/') })]) };
                case ("worktree", "create"):
                    var made = Path.Combine(Environment.GetEnvironmentVariable(Settings.TestHomeVariable)!, "orca", Opt(args, "--name")!);
                    Directory.CreateDirectory(made);
                    Worktrees.Add(made);
                    return new() { ["worktree"] = new JsonObject { ["id"] = "wt", ["path"] = made.Replace('\\', '/') } };
                case ("repo", "list"):
                    return new() { ["repos"] = new JsonArray([.. Repos.Select(r => (JsonNode)new JsonObject { ["id"] = r.Id, ["path"] = r.Path.Replace('\\', '/') })]) };
                case ("repo", "add"):
                    Repos.Add(("repo-" + Repos.Count, Opt(args, "--path")!));
                    return [];
                default:
                    throw new InvalidOperationException($"the fake Orca does not answer {args[0]} {args[1]}");
            }
        }
    }
}
