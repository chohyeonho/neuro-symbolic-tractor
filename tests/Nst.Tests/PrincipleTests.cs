using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The eight first principles as a part of nst: its help opens with them and lists every action under the one it keeps.</summary>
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

    [Fact]
    public void Nst_with_no_arguments_opens_with_the_eight_principle_lines_in_the_owners_order()
    {
        var lines = Nst().Output.Split('\n');
        Assert.Equal("nst keeps the first principles:", lines[0]);
        Assert.Equal(Enumerable.Range(1, 8).Select(n => $"  {n}. "), lines[1..9].Select(l => l[..(l.IndexOf('.') + 2)]));
        Assert.Equal("  1. Choose by thesis, antithesis and synthesis.", lines[1]);
        Assert.Equal("  3. Put out a first draft and do the rest in parallel; wait only for review of hard-to-undo steps.", lines[3]);
        Assert.Equal("  4. Carry a correction exactly as far as it was corrected.", lines[4]);
        Assert.Equal("  8. The yardstick is whether the least hand, head and management work is left to the owner.", lines[8]);
        Assert.Equal("usage, each action under the principle it keeps:", lines[9]);
    }

    [Fact]
    public void Every_action_of_nst_appears_under_exactly_one_principle()
    {
        var (code, json) = Nst("actions", "--json");
        Assert.Equal(0, code);
        var actions = JsonNode.Parse(json)!.AsArray().Select(a => ((string)a!["name"]!, (int)a!["principle"]!)).ToList();
        Assert.All(actions, a => Assert.InRange(a.Item2, 1, 8));
        var usage = Nst().Output;
        Assert.DoesNotContain("keeps no principle yet", usage);
        var listed = usage.Split('\n').Where(l => l.StartsWith("    nst ", StringComparison.Ordinal)).Select(l => l[8..].Split(' ')[0]).ToList();
        Assert.Equal(actions.Select(a => a.Item1).Order(), listed.Order());
        // Each action sits under the heading of its own principle.
        var under = 0;
        foreach (var line in usage.Split('\n'))
            if (line.StartsWith("  principle ", StringComparison.Ordinal)) under = int.Parse(line[12..line.IndexOf(':')]);
            else if (line.StartsWith("    nst ", StringComparison.Ordinal)) Assert.Equal(actions.Single(a => a.Item1 == line[8..].Split(' ')[0]).Item2, under);
    }
}
