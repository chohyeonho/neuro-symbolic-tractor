using Xunit;

namespace Nst.Tests;

/// <summary>The Verifier approves only what Article 0 allows, checks the Lean proof, and fails closed without the semantic judge.</summary>
public class VerifierTests
{
    [Theory]
    [InlineData(new[] { true, false }, new[] { true, true }, true, true)]
    [InlineData(new[] { true, false }, new[] { false, true }, true, false)]
    [InlineData(new[] { true, false }, new[] { true, false }, true, false)]
    [InlineData(new[] { true, false }, new[] { true, true }, false, false)]
    public void Approves_only_no_regression_strictly_more_solved_and_a_semantic_fit(bool[] before, bool[] after, bool fits, bool approved) =>
        Assert.Equal(approved, Verifier.Approve(before, after, fits));

    [Fact]
    public void Approves_nothing_while_lean_does_not_check_article_0()
    {
        Assert.Null(Verifier.Proved(Path.Combine(AppContext.BaseDirectory, "lean")));
        var broken = Directory.CreateTempSubdirectory("nst-lean-").FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "lean", "lean-toolchain"), Path.Combine(broken, "lean-toolchain"));
        File.WriteAllText(Path.Combine(broken, "Article0.lean"), "theorem weakened : 1 = 2 := by sorry\n");
        Assert.NotNull(Verifier.Proved(broken));
    }

    [Fact]
    public void Counts_an_unreachable_semantic_judge_as_no_fit() =>
        Assert.Null(new Jev("http://127.0.0.1:9/", "model", "key").Fits([("p", ["k"])]).Fit);
}
