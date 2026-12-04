using Xunit;

namespace Nst.Tests;

/// <summary>The embedding model puts a query near the passage that answers it.</summary>
public class EmbedderTests
{
    [Fact]
    public void Embeds_a_query_closer_to_the_passage_that_answers_it_than_to_an_unrelated_one()
    {
        Assert.Equal(0, Embedder.Install(TextWriter.Null));
        using var embedder = new Embedder();
        var query = embedder.Embed(["the build failed because the compiler version is not supported"], query: true)[0];
        var passages = embedder.Embed(["nvcc refuses a host compiler newer than the toolsets it supports", "the cat sleeps in the sun"], query: false);
        float Cosine(float[] v) => v.Zip(query, (a, b) => a * b).Sum();
        Assert.True(Cosine(passages[0]) > Cosine(passages[1]));
    }
}
