using Xunit;

namespace Nst.Tests;

/// <summary>The Consumer finds what a problem needs by keyword, and needs semantic weight for a situation it has not seen.</summary>
public class ConsumerTests
{
    /// <summary>A small world: knowledge first applied to status messages, and a new error message nothing names by keyword.</summary>
    public static readonly Knowledge[] World =
    [
        new("english", "Text that only machines read is written in English.", ["status", "message", "english"], ["log"]),
        new("log", "Log lines carry a timestamp and a level.", ["log", "timestamp"], []),
        new("cat", "The cat sleeps in the sun all afternoon.", ["cat", "sun"], []),
        new("tea", "Green tea is brewed with water below boiling.", ["tea", "water"], []),
    ];

    public static readonly Problem[] Problems =
    [
        new("write the status message for the build", ["english"]),
        new("what language should the error text the compiler prints be in", ["english"]),
    ];

    [Fact]
    public void Retrieves_by_keyword_but_needs_semantic_weight_for_a_situation_it_has_not_seen()
    {
        Assert.Equal(0, Embedder.Install(TextWriter.Null));
        using var embedder = new Embedder();
        var solved = new Consumer(World, embedder).Solved(Problems, [new(0, 1, 0), new(0.6f, 0.3f, 0.1f)]);
        Assert.Equal([[true, false], [true, true]], solved);
    }
}
