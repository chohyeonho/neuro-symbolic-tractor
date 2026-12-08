using Xunit;

namespace Nst.Tests;

/// <summary>The embedding model puts a query near the passage that answers it, on the GPU through DirectML or on the CPU, and
/// only the pinned model is installed or opened.</summary>
[Collection(nameof(InstalledModel))]
public sealed class EmbedderTests(InstalledModel model) : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static void AssertNearerTheAnswer(Embedder embedder)
    {
        var query = embedder.Embed(["the build failed because the compiler version is not supported"], query: true)[0];
        var passages = embedder.Embed(["nvcc refuses a host compiler newer than the toolsets it supports", "the cat sleeps in the sun"], query: false);
        float Cosine(float[] v) => v.Zip(query, (a, b) => a * b).Sum();
        Assert.True(Cosine(passages[0]) > Cosine(passages[1]));
    }

    [Fact]
    public void Embeds_a_query_nearer_the_passage_that_answers_it_on_the_gpu()
    {
        using var embedder = new Embedder(model.Home);
        if (embedder.Fallback is { } why) Assert.Skip($"this machine embeds on the CPU: {why}");
        Assert.Equal("dml", embedder.Device);
        AssertNearerTheAnswer(embedder);
    }

    [Fact]
    public void Embeds_on_the_cpu_when_directml_does_not_open()
    {
        using var embedder = new Embedder(model.Home, directMlDevice: 99);
        Assert.Equal("cpu", embedder.Device);
        Assert.StartsWith("DirectML device 99 did not open", embedder.Fallback);
        AssertNearerTheAnswer(embedder);
    }

    [Fact]
    public void Model_install_refuses_bytes_that_are_not_pinned_and_leaves_no_model()
    {
        using var output = new StringWriter();
        Assert.Equal(1, Embedder.InstallIn(output, root, _ => [1, 2, 3]));
        Assert.StartsWith("refused model_quantized.onnx: its SHA-256", output.ToString());
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public void Refuses_to_open_a_model_that_is_not_the_pinned_file()
    {
        foreach (var file in Embedder.Files(model.Home)) File.Copy(file.Path, Path.Combine(root, Path.GetFileName(file.Path)));
        File.AppendAllText(Path.Combine(root, "sentencepiece.bpe.model"), "x");
        var refusal = Assert.Throws<InvalidOperationException>(() => new Embedder(root)).Message;
        Assert.EndsWith("sentencepiece.bpe.model is missing or not the pinned file; run nst model-install", refusal);
    }
}
