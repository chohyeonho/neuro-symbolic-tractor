using Xunit;

namespace Nst.Tests;

/// <summary>Every row is scored under every strategy as a dot product would score it: by the CUDA kernel where this machine can
/// run it, by the CPU where it cannot.</summary>
public class GpuTests
{
    const int Width = 3, Rows = 1000, Strategies = 50;

    static void AssertDotProducts(Gpu gpu)
    {
        var random = new Random(7);
        var features = Enumerable.Range(0, Rows * Width).Select(_ => random.NextSingle()).ToArray();
        var weights = Enumerable.Range(0, Strategies * Width).Select(_ => random.NextSingle()).ToArray();
        var scores = gpu.Score(features, weights, Width);
        Assert.Equal(Rows * Strategies, scores.Length);
        for (var s = 0; s < Strategies; s++)
            for (var r = 0; r < Rows; r++)
                Assert.Equal(Enumerable.Range(0, Width).Sum(k => weights[s * Width + k] * features[r * Width + k]), scores[s * Rows + r], 0.0001f);
    }

    [Fact]
    public void Scores_every_row_under_every_strategy_on_the_gpu_as_a_dot_product()
    {
        if (Gpu.Shared.Fallback is { } why) Assert.Skip($"this machine scores on the CPU: {why}");
        Assert.Equal("cuda", Gpu.Shared.Device);
        AssertDotProducts(Gpu.Shared);
    }

    [Fact]
    public void Scores_a_sum_that_cancels_to_zero_on_the_gpu_exactly_as_on_the_cpu()
    {
        if (Gpu.Shared.Fallback is { } why) Assert.Skip($"this machine scores on the CPU: {why}");
        // Rounded to a float, 0.3f * 0.2f is 0.060000002f, so the sum is 0 when each product is rounded before it is added, as
        // on the CPU. A fused multiply-add keeps about 9e-10 of the exact product, a score above zero the Consumer would keep.
        float[] features = [0f, 1f, 0.2f], weights = [0f, -0.060000002f, 0.3f];
        var cpu = new Gpu("nst_score_missing").Score(features, weights, Width);
        Assert.Equal([0f], cpu);
        Assert.Equal(cpu, Gpu.Shared.Score(features, weights, Width));
    }

    [Fact]
    public void Scores_the_same_on_the_cpu_when_the_cuda_library_is_missing()
    {
        var gpu = new Gpu("nst_score_missing");
        Assert.Equal(("cpu", "the CUDA library nst_score_missing is not built for this machine"), (gpu.Device, gpu.Fallback));
        AssertDotProducts(gpu);
    }
}
