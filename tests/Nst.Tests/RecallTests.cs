using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>An explanation from a past episode comes back by itself when a new line of his has the same form, and with it the
/// episode that had the same cause; a line unlike them calls up none. The seeds and lines in data/hippocampus.json are his in
/// meaning only, written in English.</summary>
[Collection(nameof(InstalledModel))]
public sealed class RecallTests(InstalledModel model) : IDisposable
{
    /// <summary>This test's own hippocampus, in a fresh folder named by the time it was made, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory($"nst-hippocampus-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static readonly JsonNode Data = Settings.Json(File.ReadAllText(Path.Combine(Repo.Root, "tests", "Nst.Tests", "data", "hippocampus.json")))!;

    static Episode[] Seeds => Data["episodes"].Deserialize<Episode[]>(EpisodeStore.Options)!;

    static Turn TurnOf(string name) => Data["turns"]![name].Deserialize<Turn>(EpisodeStore.Options)!;

    EpisodeStore Holding(IEnumerable<Episode> episodes)
    {
        var store = new EpisodeStore(Path.Combine(root, "hippocampus"));
        foreach (var episode in episodes) store.Add(episode);
        return store;
    }

    string[] Recalled(EpisodeStore store, string turn) => Recalled(store, TurnOf(turn));

    string[] Recalled(EpisodeStore store, Turn turn)
    {
        using var embedder = new Embedder(model.Home);
        return [.. new Recall(store, embedder, Gpu.Shared, Settings.Positive("RecallLimit")).For(turn, new Store(root).Strategy()).Select(r => r.Episode.Id)];
    }

    [Theory]
    [InlineData("presumption")]
    [InlineData("intent")]
    public void Both_seeds_come_back_for_a_new_line_in_the_form_of_either(string turn) =>
        Assert.Equal(Seeds.Select(s => s.Id).Order(), Recalled(Holding(Seeds), turn).Order());

    [Fact]
    public void A_cue_that_ends_his_sentence_still_calls_up_its_episode()
    {
        // No feeling is stated, so only the cue anyway, followed by the period, can call the rushed seed up.
        var turn = TurnOf("presumption") with { HisLine = "And you will not do the review anyway.", MyFeeling = Feeling.None };
        Assert.Contains(Seeds[1].Id, Recalled(Holding(Seeds), turn));
    }

    [Fact]
    public void An_unrelated_line_returns_neither() =>
        Assert.Empty(Recalled(Holding(Seeds), "unrelated"));

    [Fact]
    public void Without_a_shared_cause_only_the_seed_whose_form_the_line_has_comes_back()
    {
        var (scolding, rushed) = (Seeds[0], Seeds[1]);
        Assert.Equal([rushed.Id], Recalled(Holding([scolding with { Cause = "Another cause." }, rushed]), "presumption"));
    }

    [Fact]
    public void Keeps_episodes_as_json_under_the_home_folder_and_reads_them_back_whole()
    {
        var home = Settings.Full("~");
        Assert.StartsWith(home, new EpisodeStore().Dir, StringComparison.OrdinalIgnoreCase);
        Assert.False(new EpisodeStore().Dir.StartsWith(Repo.Root, StringComparison.OrdinalIgnoreCase));
        var store = Holding(Seeds);
        Assert.Equal(Seeds.Select(s => s.Id), Directory.GetFiles(store.Dir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order());
        Assert.Equal(Seeds.Select(s => JsonSerializer.Serialize(s, EpisodeStore.Options)), store.All().Select(e => JsonSerializer.Serialize(e, EpisodeStore.Options)));
    }

    [Fact]
    public void Prints_each_recalled_episode_as_his_line_the_cause_and_what_to_do_instead()
    {
        using var embedder = new Embedder(model.Home);
        using var output = new StringWriter();
        var turn = TurnOf("presumption");
        Assert.Equal(0, Recall.PrintWith(output, turn.HisLine, turn.MyLastAct, turn.MyFeeling.ToString(), Holding(Seeds), new Store(root), embedder));
        var rushed = Seeds[1];
        Assert.Equal([$"{rushed.Id} ({rushed.Feeling})", $"  his line: {rushed.Situation.Words}", $"  cause: {rushed.Cause}", $"  instead: {rushed.ShouldHaveDone}"],
            output.ToString().ReplaceLineEndings("\n").Split('\n').Take(4));
    }

    /// <summary>A feeling is one of the five names exactly: a list of names, which would read as their sum, or a number is refused.</summary>
    [Theory]
    [InlineData("Shame, Gratitude")]
    [InlineData("3")]
    public void A_feeling_that_is_not_one_of_the_five_names_is_refused(string feeling)
    {
        using var embedder = new Embedder(model.Home);
        using var output = new StringWriter();
        Assert.Equal(1, Recall.PrintWith(output, "line", "act", feeling, Holding(Seeds), new Store(root), embedder));
        Assert.StartsWith($"feeling {feeling} is not one of None, Shame, Gratitude, Sadness, Anger", output.ToString(), StringComparison.Ordinal);
    }
}
