using Xunit;

namespace Nst.Tests;

/// <summary>The CUDA kernel scores every row under every strategy exactly as a dot product would.</summary>
public class GpuTests
{
    [Fact]
    public void Scores_every_row_under_every_strategy_on_the_gpu_as_a_dot_product()
    {
        var random = new Random(7);
        const int width = 3, rows = 1000, strategies = 50;
        var features = Enumerable.Range(0, rows * width).Select(_ => random.NextSingle()).ToArray();
        var weights = Enumerable.Range(0, strategies * width).Select(_ => random.NextSingle()).ToArray();
        var scores = Gpu.Score(features, weights, width);
        for (var s = 0; s < strategies; s++)
            for (var r = 0; r < rows; r++)
                Assert.Equal(Enumerable.Range(0, width).Sum(k => weights[s * width + k] * features[r * width + k]), scores[s * rows + r], 0.0001f);
    }
}
