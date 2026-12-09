using Xunit;

namespace Nst.Tests;

/// <summary>Knowledge is written in Markdown and baked into the JSON a run reads; the baked file never drifts from what was written.</summary>
public sealed class BakedTests : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void The_baked_file_is_what_baking_the_written_knowledge_gives()
    {
        var target = Path.Combine(root, "baked.json");
        using var output = new StringWriter();
        Assert.Equal(0, Baked.Bake(output, Path.Combine(Repo.Root, "knowledge", "knowledge.md"), target));
        Assert.Equal($"8 knowledge, 4 problems: {target}", output.ToString().Trim());
        Assert.Equal(File.ReadAllText(target), File.ReadAllText(Path.Combine(Repo.Root, "knowledge", "baked.json")).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Reads_each_piece_of_knowledge_and_each_problem_from_the_markdown()
    {
        var baked = Baked.Parse("# Knowledge\n\nAbout.\n\n## a\nKeywords: x, y\nRelated: b\n\nFirst line.\nSecond line.\n\n## b\n\nB text.\n\n# Problems\n\n- p -> a, b\n");
        Assert.Equal([("a", "First line. Second line.", "x|y", "b"), ("b", "B text.", "", "")],
            baked.Knowledge.Select(k => (k.Id, k.Text, string.Join('|', k.Keywords), string.Join('|', k.Related))));
        Assert.Equal([("p", "a|b")], baked.Problems.Select(p => (p.Text, string.Join('|', p.Relevant))));
    }

    [Theory]
    [InlineData("# Knowledge\n\n## a\nRelated: b\n\nA.\n", "unknown knowledge ids: b")]
    [InlineData("# Knowledge\n\n## a\n\nA.\n\n# Problems\n\n- p -> c\n", "unknown knowledge ids: c")]
    [InlineData("# Knowledge\n\n## a\n\nA.\n\n## a\n\nA again.\n", "knowledge a is written twice")]
    [InlineData("# Knowledge\n\n## a\n\nA.\n\n# Problems\n\n- p a\n", "a problem needs ' -> ' and the ids that solve it: - p a")]
    [InlineData("# Knowledge\n\n## a\n\nA.\n\n# Problems\n\n- p -> ,\n", "a problem needs ' -> ' and the ids that solve it: - p -> ,")]
    [InlineData("# Knowledge\n\n## a\n\nA.\n\n# Held-out problems\n\n- h -> ,\n", "a problem needs ' -> ' and the ids that solve it: - h -> ,")]
    public void Refuses_knowledge_that_cannot_be_baked_whole(string markdown, string why) =>
        Assert.Equal(why, Assert.Throws<FormatException>(() => Baked.Parse(markdown)).Message);
}
