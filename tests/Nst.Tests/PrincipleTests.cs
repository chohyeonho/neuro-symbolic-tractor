using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>nst with no arguments prints what nst is, then the eight first principle lines; nst help is the plain list of its commands, and which
/// principle an action keeps is only in the machine-read model.</summary>
public sealed class PrincipleTests
{
    /// <summary>Runs the built nst with args and returns its exit code and what it printed.</summary>
    static (int Code, string Output) Nst(params string[] args)
    {
        var start = new ProcessStartInfo(DotnetHost.Path, [typeof(Guard).Assembly.Location, .. args]) { RedirectStandardOutput = true };
        using var nst = Process.Start(start)!;
        var output = nst.StandardOutput.ReadToEnd();
        nst.WaitForExit();
        return (nst.ExitCode, output.Replace("\r\n", "\n"));
    }

    /// <summary>The line of each principle in knowledge/principles.md: the first sentence after each heading's Keywords line.</summary>
    static IEnumerable<string> PrincipleLines() =>
        File.ReadAllText(Path.Combine(Repo.Root, "knowledge", "principles.md")).Replace("\r\n", "\n").Split("\n## ").Skip(1)
            .Select(section => section.Split('\n').Skip(1).First(l => l.Length > 0 && !l.StartsWith("Keywords:") && !l.StartsWith("Related:")))
            .Select(line => line.Contains(". ") ? line[..(line.IndexOf(". ") + 1)] : line);

    [Fact]
    public void Nst_with_no_arguments_prints_what_nst_does_then_the_eight_principle_lines_word_for_word_then_one_line_to_the_commands()
    {
        var (code, output) = Nst();
        Assert.Equal(0, code);
        // The machine file's own principle lines, when it holds them, stand in place of the English ones.
        Assert.Equal([.. ActionTests.About, .. global::Nst.PrincipleLines.Shown([.. PrincipleLines()]), "nst help lists the commands."], output.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(8, PrincipleLines().Count());
        Assert.Equal("Choose by thesis, antithesis and synthesis.", PrincipleLines().First());
        Assert.Equal("Put out a first draft and do the rest in parallel; wait only for review of hard-to-undo steps.", PrincipleLines().ElementAt(2));
    }

    [Fact]
    public void Nst_help_prints_only_the_command_list_with_no_principle_line_or_heading()
    {
        var (code, output) = Nst("help");
        Assert.Equal(0, code);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("usage:", lines[0]);
        Assert.All(lines[1..], l => Assert.StartsWith("  nst ", l));
        Assert.All(PrincipleLines(), p => Assert.DoesNotContain(p, output));
        Assert.DoesNotContain("principle", output);
        Assert.Equal(output, Nst("--help").Output);
    }

    [Fact]
    public void Every_action_of_nst_keeps_one_of_the_eight_principles_in_the_json_model_and_is_listed_once_in_the_help()
    {
        var (code, json) = Nst("actions", "--json");
        Assert.Equal(0, code);
        var actions = JsonNode.Parse(json)!.AsArray().Select(a => ((string)a!["name"]!, (int)a!["principle"]!)).ToList();
        Assert.All(actions, a => Assert.InRange(a.Item2, 1, 8));
        var listed = Nst("help").Output.Split('\n').Where(l => l.StartsWith("  nst ", StringComparison.Ordinal)).Select(l => l[6..].Split(' ')[0]).Where(n => n != "actions").ToList();
        Assert.Equal(actions.Select(a => a.Item1).Order(), listed.Order());
    }
}
