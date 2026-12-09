using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The store keeps Article 0 as lean/Article0.lean proves it: a step that skipped approval or set an approving part is
/// refused, and the refusal prints the principle line the rule keeps, word for word.</summary>
public sealed class Article0Tests : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string Dir => Path.Combine(root, "store");

    const string Line = "Put out a first draft and do the rest in parallel; wait only for review of hard-to-undo steps.";

    /// <summary>Appends a history line by hand, as a write that went around Store.Record would.</summary>
    void Append(JsonNode candidate, bool approved, JsonObject evidence)
    {
        Directory.CreateDirectory(Dir);
        File.AppendAllText(Path.Combine(Dir, "history.jsonl"),
            new JsonObject { ["at"] = "2026-12-09T08:00:00.0000000+00:00", ["candidate"] = candidate, ["approved"] = approved, ["evidence"] = evidence }.ToJsonString() + "\n");
    }

    static JsonObject Weights(params float[] w) => new() { ["Weights"] = new JsonArray([.. w.Select(x => JsonValue.Create(x))]) };

    [Fact]
    public void Keeps_the_line_of_the_third_first_principle_word_for_word() => Assert.Equal(Line, Article0.Line);

    [Theory]
    [InlineData(Part.Strategy, false)]
    [InlineData(Part.Weights, false)]
    [InlineData(Part.Relations, false)]
    [InlineData(Part.Criteria, true)]
    [InlineData(Part.Verifier, true)]
    [InlineData(Part.Authority, true)]
    public void Allows_only_an_approved_step_on_a_part_that_does_not_approve_as_lean_proves(Part part, bool approves)
    {
        Assert.Equal(approves, Article0.Approves(part));
        Assert.False(Article0.Allowed(part, approved: false));
        Assert.Equal(!approves, Article0.Allowed(part, approved: true));
    }

    [Fact]
    public void Refuses_to_record_an_approval_the_verifier_did_not_pass_and_writes_nothing()
    {
        var store = new Store(Dir);
        var refused = Assert.Throws<InvalidOperationException>(() => store.Record(new(0.6f, 0.3f, 0.1f), approved: true,
            new JsonObject { ["lean"] = "checked", ["failed"] = new JsonArray("jev") }));
        Assert.StartsWith(Line, refused.Message);
        Assert.Contains("bypass_never_allowed", refused.Message);
        Assert.Empty(store.Records());
        Assert.Equal(Settings.Value("InitialStrategy"), store.Strategy().ToString());
    }

    [Fact]
    public void Refuses_a_strategy_written_with_no_approved_line_behind_it()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "strategy.json"), Weights(1, 0, 0).ToJsonString());
        var refused = Assert.Throws<InvalidOperationException>(() => new Store(Dir).Strategy());
        Assert.StartsWith(Line, refused.Message);
        Assert.Contains("no verifier pass on record", refused.Message);
    }

    [Fact]
    public void Refuses_an_approved_line_whose_evidence_shows_a_failed_gate_or_no_lean_check()
    {
        Append(Weights(0.6f, 0.3f, 0.1f), approved: true, new JsonObject { ["lean"] = "Lean did not check Article 0", ["failed"] = new JsonArray("lean") });
        var refused = Assert.Throws<InvalidOperationException>(() => new Store(Dir).Strategy());
        Assert.Equal($"{Line} nst refuses: the approved history line at 2026-12-09T08:00:00.0000000+00:00 sets the weights with no verifier pass on record, "
            + "a bypass, which is never allowed (bypass_never_allowed in lean/Article0.lean).", refused.Message);
    }

    [Theory]
    [InlineData("JevFitFloor")]
    [InlineData("Article0Sha256")]
    [InlineData("Approver")]
    public void Refuses_an_approved_line_that_sets_anything_but_the_weights_as_a_part_that_approves(string key)
    {
        var candidate = Weights(0.6f, 0.3f, 0.1f);
        candidate[key] = 0;
        Append(candidate, approved: true, StoreTests.Passed());
        var refused = Assert.Throws<InvalidOperationException>(() => new Store(Dir).Strategy());
        Assert.StartsWith(Line, refused.Message);
        Assert.Contains($"sets Weights, {key}, a part that approves improvement", refused.Message);
        Assert.Contains("approving_part_never_allowed", refused.Message);
    }

    [Fact]
    public void Uses_a_strategy_every_approved_line_of_which_passed_the_verifier()
    {
        var store = new Store(Dir);
        store.Record(new(0.5f, 0.5f, 0), approved: false, new JsonObject { ["lean"] = "checked", ["failed"] = new JsonArray("more") });
        store.Record(new(0.6f, 0.3f, 0.1f), approved: true, StoreTests.Passed());
        store.Record(new(0.7f, 0.2f, 0.1f), approved: true, StoreTests.Passed());
        Assert.Equal(new Strategy(0.7f, 0.2f, 0.1f), new Store(Dir).Strategy());
    }
}
