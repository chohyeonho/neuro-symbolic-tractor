using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Nst;

/// <summary>Turns text into unit vectors with multilingual-e5-small on ONNX Runtime: on the GPU through DirectML when it opens,
/// on the CPU otherwise. It generates nothing, so nst still runs no local generative model.</summary>
/// <remarks>XLM-R tokens, mean pooling, and "query: " and "passage: " prefixes; both files are pinned by SHA-256.</remarks>
public sealed class Embedder : ITextEmbedder, IDisposable
{
    const int MaxTokens = 512;
    const long Pad = 1;

    /// <summary>The model and tokenizer files the settings pin, installed under home.</summary>
    public static Pin.Pinned[] Files(string home) =>
    [
        new(Settings.Value("EmbedModel"), Settings.Value("EmbedModelSha256"), Path.Combine(home, "model_quantized.onnx")),
        new(Settings.Value("EmbedTokenizer"), Settings.Value("EmbedTokenizerSha256"), Path.Combine(home, "sentencepiece.bpe.model")),
    ];

    /// <summary>The folder the settings install the model into.</summary>
    public static string Home => Settings.Full(Settings.Value("EmbedHome"));

    readonly InferenceSession session;
    readonly SentencePieceTokenizer tokenizer;

    /// <summary>dml when the model runs on the GPU, cpu otherwise.</summary>
    public string Device { get; }

    /// <summary>Why the model runs on the CPU, or null when it runs on the GPU.</summary>
    public string? Fallback { get; }

    [NstAction("model-install", "install the pinned embedding model and its tokenizer, refusing bytes whose SHA-256 is not the pinned one", 8)]
    public static int Install(TextWriter output)
    {
        var timeout = TimeSpan.FromMilliseconds(Settings.Positive("DownloadTimeoutMs"));
        return InstallIn(output, Home, url => Pin.Download(url, timeout));
    }

    /// <summary>Installs the pinned model and its tokenizer under home, unless they are there already, and prints home.</summary>
    public static int InstallIn(TextWriter output, string home, Func<string, byte[]> download)
    {
        var refusal = Pin.Fetch(Files(home), download);
        output.WriteLine(refusal ?? home);
        return refusal is null ? 0 : 1;
    }

    /// <summary>The installed model in the folder the settings name.</summary>
    public Embedder() : this(Home) { }

    /// <summary>Opens the model installed under home, on the DirectML device of that number when it opens; a missing or changed
    /// install is refused, never run.</summary>
    public Embedder(string home, int directMlDevice = 0)
    {
        var files = Files(home);
        if (files.FirstOrDefault(f => !Pin.Holds(f.Path, f.Sha)) is { } missing)
            throw new InvalidOperationException($"{missing.Path} is missing or not the pinned file; run nst model-install");
        var (model, vocabulary) = (files[0].Path, files[1].Path);
        using (var stream = File.OpenRead(vocabulary)) tokenizer = SentencePieceTokenizer.Create(stream, true, true);
        static SessionOptions Options() => new() { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL };
        try
        {
            using var gpu = Options();
            // DirectML runs neither memory patterns nor parallel execution.
            gpu.EnableMemoryPattern = false;
            gpu.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            gpu.AppendExecutionProvider_DML(directMlDevice);
            session = new InferenceSession(model, gpu);
            Device = "dml";
        }
        catch (Exception e) when (e is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException or NotSupportedException)
        {
            using var cpu = Options();
            session = new InferenceSession(model, cpu);
            Device = "cpu";
            Fallback = $"DirectML device {directMlDevice} did not open: {e.Message}";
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
        // Mean pooling over the tokens of each text, then unit length, so a dot product of two vectors is their cosine.
        return ids.Select((row, b) =>
        {
            var v = new float[width];
            for (var t = 0; t < row.Length; t++)
                for (var d = 0; d < width; d++) v[d] += flat[(b * length + t) * width + d];
            var norm = MathF.Sqrt(v.Sum(x => x * x));
            return norm <= 0 ? v : v.Select(x => x / norm).ToArray();
        }).ToArray();
    }

    public void Dispose() => session.Dispose();
}
