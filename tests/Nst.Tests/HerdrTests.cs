using Xunit;

namespace Nst.Tests;

/// <summary>Herdr is the terminal layer: nst installs only pinned bytes, and opens, reads and closes sessions a consumer works in.</summary>
public class HerdrTests
{
    [Fact]
    public void Refuses_an_asset_whose_sha256_is_not_the_pinned_one()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nst-" + Guid.NewGuid().ToString("N"));
        Assert.StartsWith("refused herdr-linux-x86_64", Herdr.Place([1, 2, 3], "herdr-linux-x86_64", new string('0', 64), dir));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Refuses_a_pinned_asset_that_holds_no_herdr()
    {
        using var zip = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            archive.CreateEntry("nested/herdr.exe");
        var bytes = zip.ToArray();
        var dir = Path.Combine(Path.GetTempPath(), "nst-" + Guid.NewGuid().ToString("N"));
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        Assert.Contains("holds no", Herdr.Place(bytes, "herdr-windows-x86_64.zip", sha, dir));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Names_a_missing_herdr_as_the_reason_a_session_cannot_open()
    {
        var missing = Path.Combine(Path.GetTempPath(), "nst-" + Guid.NewGuid().ToString("N"), "herdr.exe");
        Assert.Contains(missing, Assert.Throws<InvalidOperationException>(() => new Herdr(missing, 1000).Open(Path.GetTempPath())).Message);
    }

    [Fact]
    public void Opens_reads_and_closes_a_session_through_the_pinned_herdr()
    {
        Assert.Equal(0, Herdr.Install(TextWriter.Null));
        var herdr = Herdr.Pinned();
        var session = herdr.Open(Path.GetTempPath());
        Assert.True(herdr.Running(session.Name));
        herdr.Read(session);
        herdr.Close(session);
        Assert.False(herdr.Running(session.Name));
    }

    [Fact]
    public void Starts_a_consumer_program_in_a_session_that_stays_open_for_it()
    {
        Assert.Equal(0, Herdr.Install(TextWriter.Null));
        var herdr = Herdr.Pinned();
        var session = new ConsumerSession(herdr).Start("echo consumer", Path.GetTempPath());
        try { Assert.True(herdr.Running(session.Name)); }
        finally { herdr.Close(session); }
    }
}
