using System.Diagnostics;
using Xunit;

namespace Nst.Tests;

/// <summary>nst as the harness: the engine has no tool of its own, a model's tool call runs an nst action, a worker gets the same
/// tools and no others, and the run tool reaches only the allowed shapes of git, gh and dotnet.</summary>
public sealed class HarnessTests
{
    readonly string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "nst-harness-" + Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>An engine that answers with the scripted replies in order and keeps every message it was sent.</summary>
    sealed class Scripted(params string[] replies) : IEngine
    {
        readonly Queue<string> left = new(replies);
        public List<string> Sent { get; } = [];
        public string Turn(string text) { Sent.Add(text); return left.Count > 0 ? left.Dequeue() : "done"; }
        public void Dispose() { }
    }

    Guard Guard() => new(new Dictionary<string, IReadOnlyList<string>> { ["ProtectedRepos"] = [Path.Combine(root, "repo")] }, "machine.json", _ => true);

    /// <summary>Runs the built nst with the call's action and args in folder, under a home whose machine file makes root the one work root.</summary>
    (int Code, string Text) Nst(ToolCall call, string folder)
    {
        var home = Path.Combine(root, "home");
        Directory.CreateDirectory(Path.Combine(home, ".nst"));
        File.WriteAllText(Path.Combine(home, ".nst", "machine.json"), $$"""{"WorkRoots":["{{root.Replace('\\', '/')}}"]}""");
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "nst"), call.Action == Harness.Bare ? [] : [call.Action, .. call.Args])
            { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = home;
        using var nst = Process.Start(start)!;
        var (o, e) = (nst.StandardOutput.ReadToEnd(), nst.StandardError.ReadToEnd());
        Assert.True(nst.WaitForExit(60000));
        return (nst.ExitCode, (o + e).TrimEnd());
    }

    /// <summary>A stand-in engine program: Windows PowerShell running a script that speaks nst's engine lines, saying it has the
    /// tools named and answering each message with "heard: " and the message, after the system prompt's first line.</summary>
    IReadOnlyList<string> Standin(string tools)
    {
        var script = Path.Combine(root, "engine-" + Guid.NewGuid().ToString("N")[..6] + ".ps1");
        File.WriteAllText(script, "param($tools)\n" + """
            $system = ''
            while ($null -ne ($line = [Console]::In.ReadLine())) {
                $asked = $line | ConvertFrom-Json
                if ($null -ne $asked.system) { $system = ($asked.system -split "`n")[0]; [Console]::Out.WriteLine('{"ready":true,"tools":' + $tools + '}') }
                elseif ($null -ne $asked.user) { [Console]::Out.WriteLine((@{ reply = "heard: " + $asked.user + " under " + $system } | ConvertTo-Json -Compress)) }
                [Console]::Out.Flush()
            }
            """);
        return [Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, tools];
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void An_engine_with_no_tool_of_its_own_gets_nsts_system_prompt_and_answers_each_turn_in_one_conversation()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the stand-in engine is a PowerShell script");
        using var engine = new ProcessEngine(Standin("[]"), root, "you are nst's engine\nmore");
        Assert.Equal("heard: one under you are nst's engine", engine.Turn("one"));
        Assert.Equal("heard: two under you are nst's engine", engine.Turn("two"));
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void An_engine_that_says_it_has_a_tool_of_its_own_is_refused_before_the_model_hears_anything()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the stand-in engine is a PowerShell script");
        var refused = Assert.Throws<InvalidOperationException>(() => new ProcessEngine(Standin("""["Bash","Grep"]"""), root, "p"));
        Assert.Contains("""the engine says it has tools of its own (["Bash","Grep"]), so nst does not use it""", refused.Message);
        var silent = Assert.Throws<InvalidOperationException>(() => new ProcessEngine(Standin("null"), root, "p"));
        Assert.Contains("tools of its own (none named)", silent.Message);
    }

    [Fact]
    public void An_engine_program_that_cannot_start_is_named()
    {
        var missing = Assert.Throws<InvalidOperationException>(() => new ProcessEngine([Path.Combine(root, "no-such-engine.exe")], root, "p"));
        Assert.Contains("no-such-engine.exe cannot start", missing.Message);
        Assert.Contains("nst needs AgentProgram", Assert.Throws<InvalidOperationException>(() => new ProcessEngine([], root, "p")).Message);
    }
    [Fact]
    public void A_tool_call_from_the_model_runs_the_nst_action_and_its_result_goes_back_to_the_model()
    {
        var file = Path.Combine(root, "a.md").Replace('\\', '/');
        File.WriteAllText(file, "# 메모\nthe fibonacci spacing rule\n");
        var engine = new Scripted($$"""TOOL {"action":"read","args":["{{file}}","2"]}""", "line 2 holds the rule");
        var answer = new Harness(_ => throw new InvalidOperationException("no worker here"), Nst, Guard(), 5).Ask(engine, "read line 2", root);
        Assert.Equal("line 2 holds the rule", answer);
        Assert.StartsWith("RESULT read exit 0", engine.Sent[1]);
        Assert.Contains("2: the fibonacci spacing rule", engine.Sent[1]);
    }

    [Fact]
    public void A_worker_is_another_engine_with_the_same_tools_and_cannot_start_workers_of_its_own()
    {
        var file = Path.Combine(root, "b.txt").Replace('\\', '/');
        File.WriteAllText(file, "nothing here\n");
        var main = new Scripted($$"""TOOL {"action":"worker","args":["{{root.Replace('\\', '/')}}","read b.txt"]}""", "the worker read it");
        var worker = new Scripted(
            $$"""TOOL {"action":"read","args":["{{file}}","1-"]}""" + "\n" + """TOOL {"action":"worker","args":["C:/","go deeper"]}""" + "\n" + """TOOL {"action":"grep","args":["x"]}""",
            "nothing here, says b.txt");
        var started = new List<string>();
        var answer = new Harness(folder => { started.Add(folder); return worker; }, Nst, Guard(), 5).Ask(main, "hand b.txt to a worker", root);
        Assert.Equal("the worker read it", answer);
        Assert.Equal([root], started);
        // The worker's read ran through the same nst actions; it could start no worker and had no grep.
        Assert.Contains("1: nothing here", worker.Sent[1]);
        Assert.Contains("a worker cannot start workers of its own", worker.Sent[1]);
        Assert.Contains("there is no tool grep in nst; use search", worker.Sent[1]);
        Assert.Contains("worker answered:\nnothing here, says b.txt", main.Sent[1]);
        // A worker's engine comes from the same starter as the main one, so it gets the one system prompt and the one list of tools.
        Assert.DoesNotContain("agent-ask", Harness.ActionNames());
        Assert.DoesNotContain("up", Harness.ActionNames());
        Assert.Contains("read", Harness.ActionNames());
    }

    [Theory]
    [InlineData("grep|x|f", "for grep use the nst tool search")]
    [InlineData("cat|f", "for cat use the nst tool read")]
    [InlineData("curl|https://example.com", "run reaches only git, gh, dotnet, not curl")]
    [InlineData("git|push|--force", "nst guard")]
    [InlineData("git|reset|--hard", "nst guard")]
    [InlineData("gh|pr|merge|1", "nst guard")]
    [InlineData("dotnet|run|x.cs", "nst guard")]
    [InlineData("git|commit|-m|say \"hi\"", "no argument with a double quote")]
    public void The_run_tool_refuses_every_program_and_shape_outside_the_allowed_list(string call, string said)
    {
        var (code, text) = new Harness(_ => throw new InvalidOperationException(), Nst, Guard(), 5).RunProgram(call.Split('|'), root);
        Assert.Equal(1, code);
        Assert.Contains(said, text);
    }

    [Fact]
    public void The_run_tool_runs_an_allowed_shape_with_no_shell()
    {
        var (code, text) = new Harness(_ => throw new InvalidOperationException(), Nst, Guard(), 5).RunProgram(["git", "status"], root);
        // Not a repository, so git itself fails; the guard let the shape through.
        Assert.DoesNotContain("nst guard", text);
        Assert.Contains("not a git repository", text);
        Assert.NotEqual(0, code);
    }

    [Theory]
    [InlineData("Bash", "use run")]
    [InlineData("Read", "use read")]
    [InlineData("Agent", "use worker")]
    [InlineData("frobnicate", "the tools are")]
    public void A_tool_the_harness_does_not_have_is_refused_naming_the_one_to_use(string action, string said)
    {
        var engine = new Scripted($$"""TOOL {"action":"{{action}}","args":[]}""", "ok");
        new Harness(_ => throw new InvalidOperationException(), Nst, Guard(), 5).Ask(engine, "go", root);
        Assert.Contains(said, engine.Sent[1]);
    }

    [Fact]
    public void A_model_that_never_answers_is_stopped_after_the_round_cap()
    {
        var engine = new Scripted([.. Enumerable.Repeat("""TOOL {"action":"frobnicate","args":[]}""", 10)]);
        Assert.Contains("after 3 rounds", new Harness(_ => throw new InvalidOperationException(), Nst, Guard(), 3).Ask(engine, "go", root));
    }

    [Fact]
    public void An_unreadable_tool_line_is_answered_with_why_and_not_run()
    {
        var engine = new Scripted("TOOL {not json", "ok");
        new Harness(_ => throw new InvalidOperationException(), Nst, Guard(), 5).Ask(engine, "go", root);
        Assert.StartsWith("RESULT refused\nnst could not read the tool line", engine.Sent[1]);
    }

    [Fact]
    public void A_consumer_turn_that_ends_with_only_local_text_is_refused_and_one_that_tells_the_producer_passes()
    {
        var told = new List<string>();
        (int, string) Run(ToolCall call, string folder) { told.Add(string.Join(' ', call.Args)); return (0, "told producer"); }
        Harness Consumer() => new(_ => throw new InvalidOperationException(), Run, Guard(), 5) { TurnCheck = (passed, reply, request) => Harness.ConsumerEnd(passed, reply, request, 3, 240) };
        // Local text only: nst sends the refusal back, and the model then tells the producer before it ends.
        var local = new Scripted("fixed it, all done", """TOOL {"action":"tell","args":["producer","C:/work/order-1.result.md"]}""", "order 1 fixed, path sent");
        Assert.Equal("order 1 fixed, path sent", Consumer().Ask(local, "fix it", root));
        Assert.StartsWith("nst refuses to end this turn", local.Sent[1]);
        Assert.Contains("\"tell\"", local.Sent[1]);
        Assert.Equal(["producer C:/work/order-1.result.md"], told);
        // A turn that told the producer ends at its answer, with no refusal.
        var sent = new Scripted("""TOOL {"action":"tell","args":["producer","C:/work/order-1.result.md"]}""", "done");
        Assert.Equal("done", Consumer().Ask(sent, "fix it", root));
        Assert.Equal(2, sent.Sent.Count);
        Assert.DoesNotContain(sent.Sent, s => s.StartsWith("nst refuses", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("1758 order fixed, path sent, waiting", null)]
    [InlineData("I fixed the line for you.", "written to a reader")]
    [InlineData("Sent the path to the producer.", "written to a reader")]
    [InlineData("one\ntwo\nthree\nfour", "over a note's 3 lines")]
    [InlineData("fixed the stale line in the readme of the clone", "repeats the request")]
    public void A_consumers_tab_text_is_a_short_note_for_itself(string note, string? refused)
    {
        IReadOnlyList<ToolCall> told = [new("tell", ["producer", "C:/work/order-1.result.md"], null)];
        var why = Harness.ConsumerEnd(told, note, "Please fix the stale line in the readme of the clone and commit it", 3, 240);
        if (refused is null) Assert.Null(why);
        else Assert.Contains(refused, why);
        Assert.Contains("over a note's 3 lines and 240 characters", Harness.ConsumerEnd(told, new string('a', 241), "x", 3, 240));
    }

    [Fact]
    public void A_new_session_first_runs_nst_with_no_arguments()
    {
        var engine = new Scripted("""TOOL {"action":"nst","args":[]}""", "ready");
        var screen = new StringWriter();
        var answer = AgentSession.Open(new Harness(_ => throw new InvalidOperationException(), Nst, Guard(), 5), engine, root, null, screen);
        Assert.Equal(Harness.FirstAct, engine.Sent[0]);
        Assert.Equal("RESULT nst exit 0\n" + Nst(new(Harness.Bare, [], null), root).Text, engine.Sent[1]);
        Assert.Equal("ready", answer);
        Assert.StartsWith("> nst" + Environment.NewLine, screen.ToString());
    }

    [Fact]
    public void Nst_as_a_tool_takes_no_args()
    {
        var engine = new Scripted("""TOOL {"action":"nst","args":["read"]}""", "ok");
        new Harness(_ => throw new InvalidOperationException(), Nst, Guard(), 5).Ask(engine, "go", root);
        Assert.StartsWith("RESULT nst exit 1", engine.Sent[1]);
        Assert.Contains("takes no args", engine.Sent[1]);
    }

    [Fact]
    public void The_system_prompt_starts_with_the_global_line_word_for_word()
    {
        var home = Directory.CreateDirectory(Path.Combine(root, "profile", ".claude")).Parent!.FullName;
        Assert.Equal("", Harness.Global(home));
        File.WriteAllText(Path.Combine(home, ".claude", "CLAUDE.md"), "Use only the one tool.\n");
        Assert.Equal("Use only the one tool.", Harness.Global(home));
        var mine = Harness.Global(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Assert.StartsWith(mine, Harness.SystemPrompt(AgentPanes.ProducerTab));
        Assert.StartsWith(mine, Harness.SystemPrompt());
        Assert.Contains($"- {Harness.Bare}  nst with no arguments", Harness.SystemPrompt());
    }

    [Fact]
    public void An_opening_that_ends_without_running_nst_is_refused_until_it_does()
    {
        var engine = new Scripted("""<invoke_result>{"action":"nst","args":[]}</invoke_result>""", Harness.BareCall, "ready");
        var answer = AgentSession.Open(new Harness(_ => throw new InvalidOperationException(), Nst, Guard(), 5), engine, root, null, new StringWriter());
        Assert.StartsWith("nst refuses to end this turn: nst with no arguments has not run yet", engine.Sent[1]);
        Assert.EndsWith(Harness.BareCall, engine.Sent[1]);
        Assert.StartsWith("RESULT nst exit 0", engine.Sent[2]);
        Assert.Equal("ready", answer);
    }
}
