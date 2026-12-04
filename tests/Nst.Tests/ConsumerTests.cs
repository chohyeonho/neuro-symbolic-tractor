using Xunit;

namespace Nst.Tests;

/// <summary>The Consumer finds what a problem needs by keyword, and needs semantic weight for a situation it has not seen.</summary>
public class ConsumerTests
{
    /// <summary>The knowledge and problems baked from knowledge/knowledge.md.</summary>
    public static Baked Baked => Baked.Load(Path.Combine(Repo.Root, "knowledge", "baked.json"));

    [Fact]
    public void Retrieves_by_keyword_but_needs_semantic_weight_for_a_situation_it_has_not_seen()
    {
        Assert.Equal(0, Embedder.Install(TextWriter.Null));
        using var embedder = new Embedder();
        var (knowledge, problems, _) = Baked;
        var solved = new Consumer(knowledge, embedder).Solved(problems, [new(0, 1, 0), new(0.6f, 0.3f, 0.1f)]);
        Assert.Equal([[true, false, false, false], [true, true, true, true]], solved);
    }
}
