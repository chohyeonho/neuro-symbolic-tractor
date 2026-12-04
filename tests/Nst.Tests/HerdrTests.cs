using System.IO.Compression;
using System.Security.Cryptography;
using Xunit;

namespace Nst.Tests;

/// <summary>Herdr is the terminal layer: nst installs only pinned bytes, and opens, reads and closes sessions a consumer works in.</summary>
public sealed class HerdrTests(InstalledHerdr installed) : IDisposable, IClassFixture<InstalledHerdr>
{
    /// <summary>This test's own folder, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string Temp() => Path.Combine(root, Guid.NewGuid().ToString("N"));

    static byte[] Zip(string entry, string text)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(archive.CreateEntry(entry).Open())) writer.Write(text);
        return zip.ToArray();
    }

    static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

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
        Assert.Contains("holds no", Herdr.Place(bytes, "herdr-windows-x86_64.zip", Sha(bytes), dir));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Replaces_an_installed_herdr_that_was_damaged_or_whose_pin_changed()
    {
        var exe = OperatingSystem.IsWindows() ? "herdr.exe" : "herdr";
        var asset = OperatingSystem.IsWindows() ? "herdr-windows-x86_64.zip" : "herdr-linux-x86_64";
        byte[] Asset(string text) => OperatingSystem.IsWindows() ? Zip(exe, text) : System.Text.Encoding.UTF8.GetBytes(text);
        var (first, second, dir) = (Asset("first"), Asset("second"), Temp());
        Assert.Null(Herdr.Repair(dir, asset, Sha(first), () => first));
        Assert.Null(Herdr.Repair(dir, asset, Sha(first), () => throw new InvalidOperationException("an intact install is downloaded again")));
        File.WriteAllText(Path.Combine(dir, exe), "");
        Assert.Null(Herdr.Repair(dir, asset, Sha(first), () => first));
        Assert.Equal("first", File.ReadAllText(Path.Combine(dir, exe)));
        Assert.Null(Herdr.Repair(dir, asset, Sha(second), () => second));
        Assert.Equal("second", File.ReadAllText(Path.Combine(dir, exe)));
    }

    [Fact]
    public void Refuses_to_replace_an_install_in_use_and_leaves_it_whole()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a folder whose exe is open from moving");
        var (first, second, dir) = (Zip("herdr.exe", "first"), Zip("herdr.exe", "second"), Temp());
        Assert.Null(Herdr.Place(first, "herdr-windows-x86_64.zip", Sha(first), dir));
        using (File.Open(Path.Combine(dir, "herdr.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Contains("in use", Herdr.Place(second, "herdr-windows-x86_64.zip", Sha(second), dir));
        Assert.True(Herdr.Intact(dir, Sha(first)));
        Assert.Equal([dir], Directory.GetDirectories(root));
    }

    [Fact]
    public void Names_a_missing_herdr_as_the_reason_a_session_cannot_open()
    {
        var missing = Path.Combine(Temp(), "herdr.exe");
        Assert.Contains(missing, Assert.Throws<InvalidOperationException>(() => new Herdr(missing, 1000).Open(root)).Message);
        Assert.Contains("herdr-install", Assert.Throws<InvalidOperationException>(() => Herdr.PinnedIn(Temp())).Message); // an install that is not intact is never run
    }

    [Fact]
    public void Opens_reads_and_closes_a_session_through_the_pinned_herdr()
    {
        var herdr = installed.Herdr;
        var session = herdr.Open(root);
        try
        {
            Assert.True(herdr.Running(session.Name));
            herdr.Read(session);
        }
        finally { herdr.Close(session); }
        Assert.False(herdr.Running(session.Name));
    }

    [Theory]
    [InlineData("powershell", "")]
    [InlineData("powershell", "say \"hi\"")]
    [InlineData("pwsh", "C:\\a b\\")]
    [InlineData("cmd", "%PATH%")]
    [InlineData("nu", "status")]
    public void Refuses_a_consumer_argument_the_pane_shell_would_not_pass_unchanged(string shell, string argument) =>
        Assert.Throws<InvalidOperationException>(() => ConsumerSession.Line(shell, ["git", argument]));

    [Fact]
    public void Quotes_a_consumer_argument_for_fish_with_its_own_escapes() =>
        Assert.Equal(@"'git' 'it\'s \\ here'", ConsumerSession.Line("fish", ["git", @"it's \ here"]));

    [Fact]
    public void Starts_a_consumer_program_in_its_pane_with_every_argument_whole()
    {
        var herdr = installed.Herdr;
        // git prints "nst.probe a b" only when "nst.probe=a b" arrived as one argument; the typed line never holds those words.
        var (session, _) = new ConsumerSession(herdr).Start(["git", "-c", "nst.probe=a b", "config", "--get-regexp", "nst.probe"], root);
        try
        {
            var until = Environment.TickCount64 + int.Parse(Settings.Value("HerdrTimeoutMs"));
            while (!herdr.Read(session).Contains("nst.probe a b") && Environment.TickCount64 < until) Thread.Sleep(200);
            Assert.Contains("nst.probe a b", herdr.Read(session));
            Assert.True(herdr.Running(session.Name));
        }
        finally { herdr.Close(session); }
    }
}

/// <summary>The pinned Herdr, installed once into a temp folder for the tests that run it, and deleted after them.</summary>
public sealed class InstalledHerdr : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-herdr-").FullName;
    readonly Lazy<Herdr> herdr;

    public InstalledHerdr() => herdr = new(() =>
        Herdr.InstallIn(TextWriter.Null, root) == 0 ? Herdr.PinnedIn(root) : throw new InvalidOperationException("the pinned Herdr did not install"));

    /// <summary>The installed Herdr, downloaded on first use.</summary>
    public Herdr Herdr => herdr.Value;

    public void Dispose() => Directory.Delete(root, recursive: true);
}
