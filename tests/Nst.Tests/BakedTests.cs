using Xunit;

namespace Nst.Tests;

/// <summary>Knowledge is written in Markdown and baked into the JSON a run reads; the baked file never drifts from what was written.</summary>
public class BakedTests
{
    [Fact]
    public void The_baked_file_is_what_baking_the_written_knowledge_gives()
    {
        var written = Baked.Parse(File.ReadAllText(Path.Combine(Repo.Root, "knowledge", "knowledge.md")));
        Assert.Equal(written.Json(), File.ReadAllText(Path.Combine(Repo.Root, "knowledge", "baked.json")).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Refuses_a_problem_or_relation_that_names_unknown_knowledge() =>
        Assert.Throws<FormatException>(() => Baked.Parse("# Knowledge\n\n## a\nRelated: b\n\nText.\n\n# Problems\n\n- p -> c\n"));
}
