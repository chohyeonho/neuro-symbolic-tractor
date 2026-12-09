using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>An episode file the hippocampus cannot read fails as one InvalidOperationException naming that file, and an episode
/// with a part missing or empty is refused with the reason and not kept.</summary>
public sealed class EpisodeStoreTests : IDisposable
{
    /// <summary>This test's own hippocampus, in a fresh folder named by the time it was made, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory($"nst-episode-store-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void An_episode_file_that_is_not_json_fails_naming_the_file()
    {
        var file = Path.Combine(root, "1208-1935-broken.json");
        File.WriteAllText(file, "{ \"id\": \"1208-1935-broken\", \"at\": ");
        var e = Assert.Throws<InvalidOperationException>(() => new EpisodeStore(root).All());
        Assert.Contains(file, e.Message, StringComparison.Ordinal);
    }

    /// <summary>A file already in the store, written before the refusal or by hand, is refused on reading as it is on keeping.</summary>
    [Fact]
    public void An_episode_file_with_an_empty_word_in_its_form_fails_naming_the_file()
    {
        var episode = Seed();
        episode["situation"]!["form"] = JsonNode.Parse("[null]");
        var file = Path.Combine(root, "bad.json");
        File.WriteAllText(file, episode.ToJsonString());
        var e = Assert.Throws<InvalidOperationException>(() => new EpisodeStore(root).All());
        Assert.Contains(file, e.Message, StringComparison.Ordinal);
        Assert.Contains("empty word", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_episode_file_that_cannot_be_read_fails_naming_the_file()
    {
        var file = Path.Combine(root, "1208-2149-held.json");
        File.WriteAllText(file, "{}");
        using var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var e = Assert.Throws<InvalidOperationException>(() => new EpisodeStore(root).All());
        Assert.Contains(file, e.Message, StringComparison.Ordinal);
    }

    /// <summary>The first seed episode of data/hippocampus.json, as JSON to change.</summary>
    static JsonObject Seed() =>
        Settings.Json(File.ReadAllText(Path.Combine(Repo.Root, "tests", "Nst.Tests", "data", "hippocampus.json")))!["episodes"]![0]!.DeepClone().AsObject();

    /// <summary>What remember prints and returns for episode, and the files the hippocampus holds after it.</summary>
    (int Code, string Output, string[] Kept) Remember(JsonObject episode)
    {
        var file = Path.Combine(root, "episode.json");
        File.WriteAllText(file, episode.ToJsonString());
        var store = new EpisodeStore(Path.Combine(root, "hippocampus"));
        using var output = new StringWriter();
        var code = EpisodeStore.RememberIn(output, file, store);
        return (code, output.ToString(), Directory.Exists(store.Dir) ? Directory.GetFiles(store.Dir) : []);
    }

    [Theory]
    [InlineData("at")]
    [InlineData("feeling")]
    public void An_episode_without_its_time_or_feeling_is_refused_and_not_kept(string part)
    {
        var episode = Seed();
        episode.Remove(part);
        var (code, output, kept) = Remember(episode);
        Assert.Equal(1, code);
        Assert.Contains(part, output, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(kept);
    }

    [Theory]
    [InlineData("form", "[null]", "has an empty word in his line's form")]
    [InlineData("form", "[\"\"]", "has an empty word in his line's form")]
    [InlineData("related", "[null]", "has an empty related id")]
    [InlineData("related", "[\" \"]", "has an empty related id")]
    public void An_episode_with_an_empty_cue_or_related_id_is_refused_and_not_kept(string list, string items, string why)
    {
        var episode = Seed();
        (list == "form" ? episode["situation"]!.AsObject() : episode)[list] = JsonNode.Parse(items);
        var refusal = EpisodeStore.Refusal(episode.Deserialize<Episode>(EpisodeStore.Options));
        Assert.Equal($"episode 1208-2144-scolding {why}", refusal);
        var (code, output, kept) = Remember(episode);
        Assert.Equal((1, refusal + Environment.NewLine), (code, output));
        Assert.Empty(kept);
    }

    /// <summary>A feeling is one of the five names: a list of names or a number, which an enum reads as a sum of names, is refused
    /// rather than kept as a feeling nobody stated.</summary>
    [Theory]
    [InlineData("\"Shame, Gratitude\"")]
    [InlineData("\"3\"")]
    [InlineData("3")]
    public void An_episode_whose_feeling_is_a_list_of_names_or_a_number_is_refused_and_not_kept(string value)
    {
        var episode = Seed();
        episode["feeling"] = JsonNode.Parse(value);
        var file = Path.Combine(root, "episode.json");
        File.WriteAllText(file, episode.ToJsonString());
        var store = new EpisodeStore(Path.Combine(root, "store"));
        using var output = new StringWriter();
        Assert.Equal(1, EpisodeStore.RememberIn(output, file, store));
        Assert.Contains("feeling", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(store.All());
    }
}
