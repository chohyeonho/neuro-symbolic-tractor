using Xunit;

namespace Nst.Tests;

/// <summary>Every outside file nst installs comes in only with its pinned SHA-256, and a refusal leaves no file behind.</summary>
public sealed class PinTests : IDisposable
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static readonly byte[] Model = [1, 2, 3], Tokenizer = [4, 5, 6];

    Pin.Pinned[] Files(string tokenizerSha) =>
        [new("u/model", Pin.Sha(Model), Path.Combine(root, "m", "model")), new("u/tokenizer", tokenizerSha, Path.Combine(root, "m", "tokenizer"))];

    static byte[] Serve(string url) => url == "u/model" ? Model : Tokenizer;

    [Fact]
    public void Writes_no_file_of_a_set_when_one_of_them_is_not_the_pinned_bytes()
    {
        var refusal = Pin.Fetch(Files(new string('0', 64)), Serve);
        Assert.Equal($"refused tokenizer: its SHA-256 {Pin.Sha(Tokenizer)} is not the pinned one", refusal);
        Assert.False(Directory.Exists(Path.Combine(root, "m")));
    }

    [Fact]
    public void Keeps_a_file_that_holds_its_pinned_bytes_and_replaces_one_that_does_not()
    {
        var files = Files(Pin.Sha(Tokenizer));
        Assert.Null(Pin.Fetch(files, Serve));
        Assert.Null(Pin.Fetch(files, url => throw new InvalidOperationException($"{url} is downloaded again")));
        File.WriteAllBytes(files[1].Path, [9]);
        Assert.Null(Pin.Fetch(files, url => url == "u/tokenizer" ? Tokenizer : throw new InvalidOperationException($"{url} is downloaded again")));
        Assert.Equal(Tokenizer, File.ReadAllBytes(files[1].Path));
    }

    [Fact]
    public void Names_the_url_of_a_failed_download()
    {
        // A port just freed has nobody listening on it.
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var url = $"http://127.0.0.1:{port}/herdr";
        Assert.Contains(url, Assert.Throws<InvalidOperationException>(() => Pin.Download(url, TimeSpan.FromMinutes(1))).Message);
    }

    [Fact]
    public void Names_a_malformed_url() =>
        Assert.Contains("http://[bad/herdr", Assert.Throws<InvalidOperationException>(() => Pin.Download("http://[bad/herdr", TimeSpan.FromMinutes(1))).Message);
}
