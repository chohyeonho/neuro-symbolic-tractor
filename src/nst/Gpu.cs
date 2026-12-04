using System.Runtime.InteropServices;

namespace Nst;

/// <summary>The GPU side of nst: the CUDA kernel in src/native, reached through one P/Invoke call.</summary>
public static class Gpu
{
    [DllImport("nst_score", CallingConvention = CallingConvention.Cdecl)]
    static extern int nst_score(float[] features, int rows, int width, float[] weights, int strategies, float[] scores);

    /// <summary>Scores every row under every strategy in one parallel pass: scores[s * rows + r] = dot(weights of s, features of r).</summary>
    /// <param name="features">rows of width floats each, row after row.</param>
    /// <param name="weights">strategies of width floats each, strategy after strategy.</param>
    public static float[] Score(float[] features, float[] weights, int width)
    {
        if (width <= 0 || features.Length % width != 0 || weights.Length % width != 0)
            throw new ArgumentException($"features ({features.Length}) and weights ({weights.Length}) must be whole rows of {width}");
        int rows = features.Length / width, strategies = weights.Length / width;
        var scores = new float[rows * strategies];
        if (scores.Length == 0) return scores;
        var error = nst_score(features, rows, width, weights, strategies, scores);
        return error == 0 ? scores : throw new InvalidOperationException($"the CUDA kernel failed with CUDA error {error}");
    }
}
