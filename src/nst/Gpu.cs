using System.Runtime.InteropServices;

namespace Nst;

/// <summary>Scores every row under every strategy in one parallel pass: on the GPU through the CUDA kernel in src/native when
/// this machine can run it, on the CPU otherwise.</summary>
/// <remarks>The build compiles the kernel only where nvcc is installed, and CUDA runs it only where it finds a GPU; anywhere
/// else the same scores come from the CPU, and Fallback says why. Once the kernel runs, a failed CUDA call fails the score.</remarks>
public sealed class Gpu
{
    /// <summary>The native library the build compiles src/native/score.cu into, next to nst.</summary>
    public const string Library = "nst_score";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ScoreCall(float[] features, int rows, int width, float[] weights, int strategies, float[] scores);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int DevicesCall();

    readonly ScoreCall? kernel;

    static readonly Lazy<Gpu> shared = new(() => new Gpu(Library));

    /// <summary>The scorer every run uses: the kernel next to nst, opened once.</summary>
    public static Gpu Shared => shared.Value;

    /// <summary>cuda when the kernel scores, cpu otherwise.</summary>
    public string Device => kernel is null ? "cpu" : "cuda";

    /// <summary>Why scoring runs on the CPU, or null when it runs on the GPU.</summary>
    public string? Fallback { get; }

    /// <summary>Opens the kernel in library, found as .NET finds a native library beside nst; scores on the CPU without it.</summary>
    public Gpu(string library)
    {
        if (!NativeLibrary.TryLoad(library, typeof(Gpu).Assembly, null, out var handle))
        {
            Fallback = $"the CUDA library {library} is not built for this machine";
            return;
        }
        var devices = Marshal.GetDelegateForFunctionPointer<DevicesCall>(NativeLibrary.GetExport(handle, "nst_devices"))();
        if (devices <= 0)
        {
            Fallback = devices == 0 ? "CUDA finds no GPU" : $"CUDA cannot reach a GPU (CUDA error {-devices})";
            return;
        }
        kernel = Marshal.GetDelegateForFunctionPointer<ScoreCall>(NativeLibrary.GetExport(handle, "nst_score"));
    }

    /// <summary>scores[s * rows + r] = dot(weights of strategy s, features of row r).</summary>
    /// <param name="features">rows of width floats each, row after row.</param>
    /// <param name="weights">strategies of width floats each, strategy after strategy.</param>
    public float[] Score(float[] features, float[] weights, int width)
    {
        if (width <= 0 || features.Length % width != 0 || weights.Length % width != 0)
            throw new ArgumentException($"features ({features.Length}) and weights ({weights.Length}) must be whole rows of {width}");
        int rows = features.Length / width, strategies = weights.Length / width;
        var scores = new float[checked(rows * strategies)];
        if (scores.Length == 0) return scores;
        if (kernel is null)
        {
            for (var s = 0; s < strategies; s++)
                for (var r = 0; r < rows; r++)
                {
                    var sum = 0f;
                    for (var k = 0; k < width; k++) sum += weights[s * width + k] * features[r * width + k];
                    scores[s * rows + r] = sum;
                }
            return scores;
        }
        var error = kernel(features, rows, width, weights, strategies, scores);
        return error == 0 ? scores : throw new InvalidOperationException($"the CUDA kernel failed with CUDA error {error}");
    }
}
