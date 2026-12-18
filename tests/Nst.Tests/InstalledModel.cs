using Xunit;

namespace Nst.Tests;

/// <summary>The pinned embedding model for the tests: installed once per run into a shared temp folder, never into the
/// user's home, and downloaded only when that folder does not hold the pinned bytes.</summary>
public sealed class InstalledModel
{
    readonly Lazy<string> home;

    public InstalledModel() => home = new(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "nst-tests", "multilingual-e5-small");
        using var output = new StringWriter();
        var timeout = TimeSpan.FromMilliseconds(Settings.Positive("DownloadTimeoutMs"));
        return Embedder.InstallIn(output, dir, url => Pin.Download(url, timeout)) == 0 ? dir : throw new InvalidOperationException(output.ToString());
    });

    public string Home => home.Value;
}

/// <summary>The test classes that share one InstalledModel, so a run installs the model once.</summary>
[CollectionDefinition(nameof(InstalledModel))]
public sealed class InstalledModelCollection : ICollectionFixture<InstalledModel>;
