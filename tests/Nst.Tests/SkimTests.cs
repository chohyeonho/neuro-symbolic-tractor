using Xunit;

namespace Nst.Tests;

/// <summary>nst skim runs skim's calls that fit Allow.skim, so a session whose only tool is nst still reads and answers his lines.</summary>
public sealed class SkimTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Guard Guard() => new(new Dictionary<string, IReadOnlyList<string>>(), "machine.json", _ => true);

    /// <summary>A stand-in skim that prints its words and exits 0.</summary>
    string FakeSkim()
    {
        var win = OperatingSystem.IsWindows();
        var exe = Path.Combine(root, win ? "skim.cmd" : "skim");
        File.WriteAllText(exe, win ? "@echo skim got %*\r\n@exit /b 0\r\n" : "#!/bin/sh\necho \"skim got $*\"\n");
        if (!win) File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return exe;
    }

    (int Code, string Out) Run(string call, bool named = true)
    {
        var machine = named ? new Dictionary<string, IReadOnlyList<string>> { ["Skim"] = [FakeSkim()] } : [];
        var output = new StringWriter();
        var code = Skim.RunWith(output, call, machine, Guard(), root);
        return (code, output.ToString());
    }

    /// <summary>What the producer and its subs run: finding, code outlines, reading lines, and his window lines. A word outside ASCII
    /// is quoted, as the guard reads every call.</summary>
    [Theory]
    [InlineData("find '피보나치 간격'")]
    [InlineData("code outline src/Gate.cs")]
    [InlineData("read C:/x/a.md --lines 10-20")]
    [InlineData("window lines")]
    [InlineData("window next")]
    [InlineData("window wait --for '생산'")]
    [InlineData("window close 16:13 --by answer")]
    [InlineData("window close 16:13 --by 'dropped: asked twice'")]
    [InlineData("window say --as '생산' --closes 16:13 'Done; the build passed.'")]
    [InlineData("window report --as '소비' 'see 0c32684'")]
    [InlineData("handoffs")]
    [InlineData("handoffs close h12 --because 'output: done'")]
    [InlineData("worker status")]
    public void Lets_through_what_the_producer_reads_and_answers_with(string call) => Assert.Null(Guard().Reason("skim " + call, root));

    /// <summary>Nothing that deploys, deletes, installs, launches, commits, opens a window or runs code.</summary>
    [Theory]
    [InlineData("deploy")]
    [InlineData("rm C:/x")]
    [InlineData("watch")]
    [InlineData("hook PreToolUse")]
    [InlineData("gate")]
    [InlineData("build")]
    [InlineData("commit --repo . --message-file m.txt")]
    [InlineData("bye")]
    [InlineData("switch launch x")]
    [InlineData("chatgpt ask 'x'")]
    [InlineData("window open")]
    [InlineData("window overturn ee91 --to c781")]
    [InlineData("window ledger-seed f.txt")]
    [InlineData("window lines extra")]
    [InlineData("window")]
    public void Refuses_every_other_skim_call(string call) => Assert.Contains("Allow.skim", Guard().Reason("skim " + call, root));

    /// <summary>At the producer's yes: asking ChatGPT, committing named paths and starting a successor from a brief, in the shapes the producer uses.</summary>
    [Theory]
    [InlineData("chatgpt ask --for 16:13 q.md 'a_답.md'")]
    [InlineData("chatgpt ask --for '12-08 16:13' q.md a.md --continue")]
    [InlineData("chatgpt ask --for 16:13 q.md a.md --dry-run")]
    [InlineData("chatgpt ask --for 16:13 --for 16:15 q.md a.md")]
    [InlineData("chatgpt ask-many --for 16:13 q1.md a1.md")]
    [InlineData("chatgpt ask-many --for 16:13 q1.md a1.md --for 16:15 q2.md a2.md --for 16:17 q3.md a3.md")]
    [InlineData("chatgpt ask-many --for 16:13 q1.md a1.md --for 16:15 q2.md a2.md --dry-run")]
    [InlineData("commit --repo . --message-file m.txt -- Gate.cs tests/GateTest.cs")]
    [InlineData("switch launch --brief tmp/handoff.md")]
    [InlineData("switch launch --brief tmp/handoff.md --title 'dj-ㅏ'")]
    [InlineData("switch launch --brief tmp/handoff.md --dry-run")]
    public void Lets_through_asking_chatgpt_committing_and_a_successor_launch(string call) => Assert.Null(Guard().Reason("skim " + call, root));

    /// <summary>A near miss of each: a program to run, a worktree launch, a missing --for or path list, or a stray flag.</summary>
    [Theory]
    [InlineData("chatgpt ask --for 16:13 q.md a.md --bridge C:/evil.exe")]
    [InlineData("chatgpt ask q.md a.md")]
    [InlineData("chatgpt ask --for 16:13 q.md")]
    [InlineData("chatgpt ask-many --for 16:13 q1.md a1.md --bridge C:/evil.exe")]
    [InlineData("chatgpt ask-many --for 16:13 q1.md")]
    [InlineData("commit --repo . --message-file m.txt")]
    [InlineData("commit --repo . --message-file m.txt -- -A")]
    [InlineData("commit --repo . -- Gate.cs")]
    [InlineData("switch launch --worktree path:C:/x --title t --line go --command 'claude --dangerously-skip-permissions'")]
    [InlineData("switch launch --brief b.md --command calc")]
    [InlineData("switch launch --brief b.md --repo C:/other")]
    [InlineData("switch write --repo . --none")]
    public void Refuses_a_near_miss_of_those_shapes(string call) => Assert.Contains("fits no shape in Allow.skim", Guard().Reason("skim " + call, root));

    [Fact]
    public void Refuses_chaining_or_help_on_the_new_shapes()
    {
        Assert.Contains("one command's worth", Run("commit --repo . --message-file m.txt -- a.cs; deploy").Out);
        Assert.Contains("one command's worth", Run("switch launch --brief b.md | rm -rf C:/x").Out);
        Assert.Contains("never hands skim", Run("chatgpt ask-many --help").Out);
    }

    [Fact]
    public void Runs_skim_with_the_calls_words_and_prints_what_it_prints()
    {
        var (code, output) = Run("window close 16:13 --by answer");
        Assert.Equal(0, code);
        Assert.Contains("skim got window close 16:13 --by answer", output);
    }

    [Fact]
    public void Refuses_a_call_outside_allow_skim_without_running_skim()
    {
        var (code, output) = Run("deploy");
        Assert.Equal(1, code);
        Assert.Contains("fits no shape in Allow.skim", output);
        Assert.DoesNotContain("skim got", output);
    }

    [Theory]
    [InlineData("window lines; rm -rf C:/x")]
    [InlineData("window lines | find x")]
    [InlineData("window lines && deploy")]
    public void Refuses_a_call_of_more_than_one_command(string call)
    {
        var (code, output) = Run(call);
        Assert.Equal(1, code);
        Assert.Contains("one command's worth", output);
        Assert.DoesNotContain("skim got", output);
    }

    [Theory]
    [InlineData("window close --help")]
    [InlineData("find -h")]
    public void Never_hands_skim_help(string call)
    {
        var (code, output) = Run(call);
        Assert.Equal(1, code);
        Assert.Contains("never hands skim", output);
        Assert.DoesNotContain("skim got", output);
    }

    [Fact]
    public void Keeps_skims_first_lines_within_the_cap_and_says_how_many_it_left_out()
    {
        var output = new StringWriter { NewLine = "\n" };
        Skim.Print(output, string.Join('\n', Enumerable.Range(1, 30).Select(n => $"line {n}")), maxLines: 10, maxChars: 10_000);
        var printed = output.ToString().TrimEnd('\n').Split('\n');
        Assert.Equal(10, printed.Length);
        Assert.Equal("line 9", printed[8]);
        Assert.Equal("nst skim: 21 more lines of skim's output left out by nst's output cap", printed[9]);
    }

    [Fact]
    public void Prints_skims_output_whole_when_it_fits()
    {
        var output = new StringWriter { NewLine = "\n" };
        Skim.Print(output, "open lines 2", maxLines: 10, maxChars: 10_000);
        Assert.Equal("open lines 2\n", output.ToString());
    }

    [Fact]
    public void Gives_the_line_to_add_when_the_machine_file_names_no_skim()
    {
        var (code, output) = Run("window lines", named: false);
        Assert.Equal(1, code);
        Assert.Contains("\"Skim\": [", output);
    }
}
