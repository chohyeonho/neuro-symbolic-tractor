using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Nst;

/// <summary>Turns text into unit vectors with a small embedding model on ONNX Runtime, on the GPU through DirectML when it opens.</summary>
/// <remarks>An embedding model maps text to a searchable vector; it generates nothing, so nst still runs no local generative model.
/// The model is multilingual-e5-small (XLM-R tokens, mean pooling, "query: " and "passage: " prefixes), pinned by SHA-256.</remarks>
public sealed class Embedder : IDisposable
{
    const int MaxTokens = 512;
    const long Pad = 1;

    static string Home => Settings.Full(Settings.Value("EmbedHome"));
    static string Model => Path.Combine(Home, "model_quantized.onnx");
    static string Vocabulary => Path.Combine(Home, "sentencepiece.bpe.model");

    readonly InferenceSession session;
    readonly SentencePieceTokenizer tokenizer;

    /// <summary>dml when the model runs on the GPU, cpu otherwise.</summary>
    public string Device { get; }

    /// <summary>Installs the pinned model and its tokenizer, unless they are already there.</summary>
    [NstAction("model-install", "install the pinned embedding model and its tokenizer, refusing bytes whose SHA-256 is not the pinned one")]
    public static int Install(TextWriter output)
    {
        var refusal = Pin.Fetch(Settings.Value("EmbedModel"), Settings.Value("EmbedModelSha256"), Model)
            ?? Pin.Fetch(Settings.Value("EmbedTokenizer"), Settings.Value("EmbedTokenizerSha256"), Vocabulary);
        output.WriteLine(refusal ?? Home);
        return refusal is null ? 0 : 1;
    }

    public Embedder()
    {
        using (var vocabulary = File.OpenRead(Vocabulary)) tokenizer = SentencePieceTokenizer.Create(vocabulary, true, true);
        SessionOptions Options() => new() { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        try
        {
            using var gpu = Options();
            gpu.EnableMemoryPattern = false;
            gpu.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            gpu.AppendExecutionProvider_DML(0);
            session = new InferenceSession(Model, gpu);
            Device = "dml";
        }
        catch (Exception e) when (e is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException or NotSupportedException)
        {
            using var cpu = Options();
            session = new InferenceSession(Model, cpu);
            Device = "cpu";
        }
    }

    /// <summary>One unit vector per text. A query and the passages it should find are embedded with query set and unset.</summary>
    public float[][] Embed(IReadOnlyList<string> texts, bool query)
    {
        if (texts.Count == 0) return [];
        // The sentencepiece ids shifted to the XLM-R ids the model was trained on.
        static long ModelId(int id) => id switch { 0 => 3, 1 => 0, 2 => 2, _ => id + 1 };
        var ids = texts.Select(t => tokenizer.EncodeToIds((query ? "query: " : "passage: ") + t, true, true, MaxTokens, out _, out _).Select(ModelId).ToArray()).ToArray();
        var length = ids.Max(i => i.Length);
        var input = new long[texts.Count * length];
        var mask = new long[input.Length];
        Array.Fill(input, Pad);
        for (var b = 0; b < ids.Length; b++)
        {
            Array.Copy(ids[b], 0, input, b * length, ids[b].Length);
            Array.Fill(mask, 1L, b * length, ids[b].Length);
        }
        int[] shape = [texts.Count, length];
        var inputs = session.InputMetadata.Keys.Select(name => NamedOnnxValue.CreateFromTensor(name,
            new DenseTensor<long>(name switch { "input_ids" => input, "attention_mask" => mask, _ => new long[input.Length] }, shape))).ToList();
        using var results = session.Run(inputs);
        var hidden = results.First().AsTensor<float>();
        var width = hidden.Dimensions[^1];
        var flat = hidden.ToArray();
        return ids.Select((row, b) =>
        {
            var v = new float[width];
            for (var t = 0; t < row.Length; t++)
                for (var d = 0; d < width; d++) v[d] += flat[(b * length + t) * width + d];
            var norm = MathF.Sqrt(v.Sum(x => x * x));
            return norm == 0 ? v : v.Select(x => x / norm).ToArray();
        }).ToArray();
    }

    public void Dispose() => session.Dispose();
}
