using System.Text.RegularExpressions;
using Xunit;

namespace Nst.Tests;

/// <summary>The Verifier approves only what Article 0 allows, checks the Lean proof, and fails closed without the semantic judge.</summary>
public class VerifierTests
{
    [Fact]
    public void Approves_exactly_the_cases_lean_checks_for_article_0()
    {
        var cases = Regex.Matches(File.ReadAllText(Path.Combine(Repo.Root, "lean", "Article0.lean")),
            @"^example : verify \.weights \[(.*)\] \[(.*)\] (true|false) = (true|false) := by decide$", RegexOptions.Multiline);
        Assert.NotEmpty(cases);
        static bool[] Flags(string list) => [.. list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(bool.Parse)];
        Assert.All(cases, c => Assert.Equal(bool.Parse(c.Groups[4].Value),
            Verifier.Approve(Flags(c.Groups[1].Value), Flags(c.Groups[2].Value), bool.Parse(c.Groups[3].Value))));
    }

    [Fact]
    public void Approves_nothing_while_lean_does_not_check_article_0()
    {
        Assert.Null(Verifier.Proved(Path.Combine(AppContext.BaseDirectory, "lean")));
        var broken = Directory.CreateTempSubdirectory("nst-lean-").FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "lean", "lean-toolchain"), Path.Combine(broken, "lean-toolchain"));
        try
        {
            File.WriteAllText(Path.Combine(broken, "Article0.lean"), "theorem weakened : 1 = 2 := by sorry\n");
            Assert.NotNull(Verifier.Proved(broken));
        }
        finally { Directory.Delete(broken, recursive: true); }
    }

    [Fact]
    public void Counts_an_unreachable_semantic_judge_as_no_fit() =>
        Assert.Null(new Jev("http://127.0.0.1:9/", "model", "key").Fits([("p", ["k"])]).Fit);
}
