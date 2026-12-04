using Xunit;

namespace Nst.Tests;

/// <summary>The loop keeps the current strategy unless verification on held-out problems approves a change, and keeps an approved one for the next run.</summary>
public sealed class LoopTests : IDisposable
{
    /// <summary>This test's own store folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>A judge that finds every case fits, so that only Lean and the held-out regression gate decide.</summary>
    sealed class Agrees : IJudge
    {
        public (double[]? Fit, string? Error) Fits(IReadOnlyList<(string Problem, string[] Retrieved)> cases) => ([.. cases.Select(_ => 1.0)], null);
    }

    [Fact]
    public void Keeps_the_current_strategy_when_the_semantic_judge_cannot_answer()
    {
        Assert.Equal(0, Embedder.Install(TextWriter.Null));
        using var embedder = new Embedder();
        var store = new Store(root);
        var before = store.Strategy();
        var code = Loop.Improve(TextWriter.Null, ConsumerTests.Baked, store, embedder, new Jev("http://127.0.0.1:9/", "model", "key"));
        Assert.Equal((1, before), (code, store.Strategy()));
        Assert.All(store.Records(), r => Assert.False((bool)r["approved"]!));
    }

    [Fact]
    public void Approves_a_change_that_solves_more_held_out_problems_and_the_next_run_starts_from_it()
    {
        Assert.Equal(0, Embedder.Install(TextWriter.Null));
        using var embedder = new Embedder();
        var store = new Store(root);
        var baked = ConsumerTests.Baked;
        var before = store.Strategy();
        Assert.Equal(0, Loop.Improve(TextWriter.Null, baked, store, embedder, new Agrees()));
        var after = store.Strategy();
        Assert.True((bool)store.Records()[^1]["approved"]!);
        var held = new Consumer(baked.Knowledge, embedder).Solved(baked.HeldOut, [before, after]);
        Assert.True(held[1].Count(x => x) > held[0].Count(x => x));
    }
}
