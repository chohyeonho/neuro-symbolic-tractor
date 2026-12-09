using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The Consumer finds what a problem needs by keyword, by relation and by meaning, keeps only the best few, and needs
/// semantic weight for a problem that names none of the keywords it needs.</summary>
[Collection(nameof(InstalledModel))]
public sealed class ConsumerTests(InstalledModel model) : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>Embeds each text as the vector given for it, and any other text as a zero vector.</summary>
    sealed class Vectors(Dictionary<string, float[]> vectors) : ITextEmbedder
    {
        public float[][] Embed(IReadOnlyList<string> texts, bool query) => [.. texts.Select(t => vectors.GetValueOrDefault(t, [0f, 0f]))];
    }

    static readonly Knowledge[] Pieces =
    [
        new("english", "English text.", ["english", "log", "status", "error"], ["comments"]),
        new("comments", "Comment text.", ["comment", "summary"], []),
        new("tests", "Test text.", ["test"], []),
    ];

    static Consumer Over(Dictionary<string, float[]> vectors, int limit = int.MaxValue) => new(Pieces, new Vectors(vectors), Gpu.Shared, limit);

    /// <summary>Feature f of each piece for one problem, in the order of Pieces.</summary>
    static float[] Feature(Consumer consumer, string problem, int f) =>
        [.. consumer.Features([new(problem, [])]).Where((_, at) => at % Strategy.Width == f)];

    [Fact]
    public void Scores_a_keyword_as_the_share_of_a_pieces_keywords_the_problem_names() =>
        Assert.Equal([0.5f, 0, 1], Feature(Over([]), "The Status of an ERROR and a test", 1));

    [Fact]
    public void A_period_that_ends_the_sentence_is_not_part_of_the_last_word() =>
        Assert.Equal([0.25f, 0, 0], Feature(Over([]), "Write the status.", 1));

    [Fact]
    public void Scores_a_relation_as_the_best_keyword_score_of_the_knowledge_related_either_way() =>
        Assert.Equal([1, 0.25f, 0], Feature(Over([]), "a summary of the comment and the log", 2));

    [Fact]
    public void Scores_meaning_as_the_cosine_of_the_problem_and_each_piece()
    {
        var consumer = Over(new() { ["English text."] = [1, 0], ["Comment text."] = [0.6f, 0.8f], ["Test text."] = [0, 1], ["p"] = [0.8f, 0.6f], ["q"] = [0, 1] });
        var semantic = consumer.Features([new("p", []), new("q", [])]).Where((_, at) => at % Strategy.Width == 0);
        Assert.Equal([0.8f, 0.96f, 0.6f, 0, 0.8f, 1], semantic, new FloatTolerance(0.0001f));
    }

    [Fact]
    public void Retrieves_at_most_the_limit_and_only_what_scores_above_zero()
    {
        var consumer = Over([], limit: 1);
        var keywords = consumer.Features([new("a test", []), new("an error test with a summary", [])]);
        Assert.Equal([[["tests"], ["tests"]], [[], ["english"]]],
            consumer.Retrieve(keywords, [new(0, 1, 0), new(0, -1, 1)]).Select(s => s.Select(p => p.ToList()).ToList()).ToList());
    }

    [Fact]
    public void Ranks_every_piece_by_score_with_its_features_and_retrieves_the_same_ids_by_problem_and_strategy()
    {
        var consumer = Over([], limit: 2);
        var problem = new Problem("The Status of an ERROR and a test", []);
        var ranked = consumer.Rank(problem, new(0, 1, 0));
        Assert.Equal(["tests", "english", "comments"], ranked.Select(r => r.Id));
        Assert.Equal([1f, 0.5f, 0f], ranked.Select(r => r.Keyword));
        Assert.Equal([1f, 0.5f, 0f], ranked.Select(r => r.Score));
        Assert.Equal([["tests", "english"]], consumer.Retrieve([problem], [new(0, 1, 0)])[0]);
        Assert.Equal(["Test text.", "English text."], consumer.Retrieve([problem], [new(0, 1, 0)])[0][0].Select(consumer.Text));
        Assert.Throws<KeyNotFoundException>(() => consumer.Text("nobody wrote this"));
    }

    [Fact]
    public void Retrieves_by_keyword_but_needs_semantic_weight_for_a_problem_that_names_none_of_its_keywords()
    {
        using var embedder = new Embedder(model.Home);
        var (knowledge, problems) = Baked.Load(Path.Combine(Repo.Root, "knowledge", "baked.json"));
        var consumer = new Consumer(knowledge, embedder, Gpu.Shared, Settings.Positive("RetrievalLimit"));
        var solved = consumer.Solved(problems, [new Store(root).Strategy(), new(0.6f, 0.3f, 0.1f)]);
        Assert.Equal([[true, false, false, false], [true, true, true, true]], solved);
    }

    [Fact]
    public void Retrieve_prints_what_the_stored_strategy_retrieves()
    {
        var store = new Store(Path.Combine(root, "store"));
        store.Record(new(0.6f, 0.3f, 0.1f), approved: true, new JsonObject());
        using var embedder = new Embedder(model.Home);
        using var output = new StringWriter();
        Assert.Equal(0, Consumer.RetrieveWith(output, Path.Combine(Repo.Root, "knowledge", "baked.json"), "what language should the warning a compiler shows be in", store, embedder));
        Assert.Equal("english", output.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)[0]);
    }

    sealed class FloatTolerance(float tolerance) : IEqualityComparer<float>
    {
        public bool Equals(float a, float b) => MathF.Abs(a - b) <= tolerance;
        public int GetHashCode(float value) => 0;
    }
}
