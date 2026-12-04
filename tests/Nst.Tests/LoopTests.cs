using Xunit;

namespace Nst.Tests;

/// <summary>The loop keeps the current strategy unless verification approves a change.</summary>
public class LoopTests
{
    [Fact]
    public void Keeps_the_current_strategy_when_the_semantic_judge_cannot_answer()
    {
        Assert.Equal(0, Embedder.Install(TextWriter.Null));
        using var embedder = new Embedder();
        var store = new Store(Directory.CreateTempSubdirectory("nst-store-").FullName);
        var before = store.Strategy();
        var code = Loop.Improve(TextWriter.Null, ConsumerTests.World, ConsumerTests.Problems, store, embedder, new Jev("http://127.0.0.1:9/", "model", "key"));
        Assert.Equal((1, before), (code, store.Strategy()));
        Assert.All(store.Records(), r => Assert.False((bool)r["approved"]!));
    }
}
