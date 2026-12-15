namespace Nst;

/// <summary>Names the private repository that tests locally instead of on GitHub CI, so pr-check knows a Dojuck PR.</summary>
public static class TestRecord
{
    /// <summary>The private repo whose merges need a local test record instead of a GitHub check run.</summary>
    public const string DojuckSlug = "trigri-official/Dojuck";

    /// <summary>Whether merges of the repo are gated on a local test record.</summary>
    public static bool Local(string slug) => string.Equals(slug, DojuckSlug, StringComparison.OrdinalIgnoreCase);
}
