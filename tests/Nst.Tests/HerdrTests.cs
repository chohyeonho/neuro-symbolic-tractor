using System.IO.Compression;
using System.Security.Cryptography;
using Xunit;

namespace Nst.Tests;

/// <summary>Herdr is the terminal layer: nst installs only pinned bytes, and opens, reads and closes sessions a consumer works in.</summary>
public class HerdrTests
{
    static string Temp() => Path.Combine(Path.GetTempPath(), "nst-" + Guid.NewGuid().ToString("N"));

    static byte[] Zip(string entry, string text)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(archive.CreateEntry(entry).Open())) writer.Write(text);
        return zip.ToArray();
    }

    [Fact]
    public void Refuses_an_asset_whose_sha256_is_not_the_pinned_one()
    {
        var dir = Temp();
        Assert.StartsWith("refused herdr-linux-x86_64", Herdr.Place([1, 2, 3], "herdr-linux-x86_64", new string('0', 64), dir));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Refuses_a_pinned_asset_that_holds_no_herdr()
    {
        var bytes = Zip("nested/herdr.exe", "x");
        var dir = Temp();
        Assert.Contains("holds no", Herdr.Place(bytes, "herdr-windows-x86_64.zip", Convert.ToHexStringLower(SHA256.HashData(bytes)), dir));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Finds_an_installed_herdr_that_was_damaged_so_install_replaces_it()
    {
        var exe = OperatingSystem.IsWindows() ? "herdr.exe" : "herdr";
        var asset = OperatingSystem.IsWindows() ? "herdr-windows-x86_64.zip" : "herdr-linux-x86_64";
        var bytes = OperatingSystem.IsWindows() ? Zip(exe, "pinned") : "pinned"u8.ToArray();
        var dir = Temp();
        Assert.Null(Herdr.Place(bytes, asset, Convert.ToHexStringLower(SHA256.HashData(bytes)), dir));
        Assert.True(Herdr.Intact(dir));
        File.WriteAllText(Path.Combine(dir, exe), "");
        Assert.False(Herdr.Intact(dir));
    }

    [Fact]
    public void Names_a_missing_herdr_as_the_reason_a_session_cannot_open()
    {
        var missing = Path.Combine(Temp(), "herdr.exe");
        Assert.Contains(missing, Assert.Throws<InvalidOperationException>(() => new Herdr(missing, 1000).Open(Path.GetTempPath())).Message);
    }

    [Fact]
    public void Opens_reads_and_closes_a_session_through_the_pinned_herdr()
    {
        Assert.Equal(0, Herdr.Install(TextWriter.Null));
        var herdr = Herdr.Pinned();
        var session = herdr.Open(Path.GetTempPath());
        try
        {
            Assert.True(herdr.Running(session.Name));
            herdr.Read(session);
        }
        finally { herdr.Close(session); }
        Assert.False(herdr.Running(session.Name));
    }

    [Fact]
    public void Starts_a_consumer_program_in_its_pane_with_every_argument_whole()
    {
        Assert.Equal(0, Herdr.Install(TextWriter.Null));
        var herdr = Herdr.Pinned();
        // git prints "git version" only when it ran with --version as one argument; the typed line never holds those words.
        var (session, _) = new ConsumerSession(herdr).Start(["git", "--version"], Path.GetTempPath());
        try
        {
            var until = Environment.TickCount64 + int.Parse(Settings.Value("HerdrTimeoutMs"));
            while (!herdr.Read(session).Contains("git version") && Environment.TickCount64 < until) Thread.Sleep(200);
            Assert.Contains("git version", herdr.Read(session));
            Assert.True(herdr.Running(session.Name));
        }
        finally { herdr.Close(session); }
    }
}
