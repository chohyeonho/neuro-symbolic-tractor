using Xunit;

namespace Nst.Tests;

/// <summary>The Producer finds weights that solve what the current strategy misses.</summary>
public class ProducerTests
{
    [Fact]
    public void Proposes_weights_that_solve_what_the_current_strategy_misses()
    {
        Assert.Equal(0, Embedder.Install(TextWriter.Null));
        using var embedder = new Embedder();
        var consumer = new Consumer(ConsumerTests.World, embedder);
        var best = Producer.Propose(consumer, ConsumerTests.Problems, new(0, 1, 0))[0];
        Assert.Equal([true, true], consumer.Solved(ConsumerTests.Problems, [best])[0]);
    }
}
