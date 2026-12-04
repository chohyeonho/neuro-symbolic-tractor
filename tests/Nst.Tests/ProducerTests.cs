using System.Globalization;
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
        var (knowledge, problems, _) = ConsumerTests.Baked;
        var consumer = new Consumer(knowledge, embedder);
        var step = float.Parse(Settings.Value("ProducerGridStep"), CultureInfo.InvariantCulture);
        var best = new Producer(consumer, step).Propose(problems, new(0, 1, 0))[0];
        Assert.All(consumer.Solved(problems, [best])[0], Assert.True);
    }
}
