namespace Nst.Tests;

/// <summary>The pinned embedding model for the tests: installed once per machine into a shared temp folder, never into the
/// user's home, and downloaded only when that folder does not hold the pinned bytes.</summary>
static class Model
{
    static readonly Lazy<string> home = new(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "nst-tests", "multilingual-e5-small");
        var output = new StringWriter();
        return Embedder.InstallIn(output, dir, Pin.Download) == 0 ? dir : throw new InvalidOperationException(output.ToString());
    });

    public static string Home => home.Value;
}
