using Xunit;

namespace Nst.Tests;

/// <summary>An episode file the hippocampus cannot read fails as one InvalidOperationException naming that file.</summary>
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

    [Fact]
    public void An_episode_file_that_cannot_be_read_fails_naming_the_file()
    {
        var file = Path.Combine(root, "1208-2149-held.json");
        File.WriteAllText(file, "{}");
        using var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var e = Assert.Throws<InvalidOperationException>(() => new EpisodeStore(root).All());
        Assert.Contains(file, e.Message, StringComparison.Ordinal);
    }
}
