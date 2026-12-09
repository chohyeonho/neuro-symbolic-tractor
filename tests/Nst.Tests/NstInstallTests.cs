using Xunit;

namespace Nst.Tests;

/// <summary>nst install leaves one nst exe in its folder and that folder on the PATH once.</summary>
public sealed class NstInstallTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-install-").FullName;

    public void Dispose() => HerdrTests.Delete(root);

    [Fact]
    public void Installs_one_nst_exe_that_runs_and_puts_its_folder_on_the_path_once()
    {
        var bin = Path.Combine(root, "bin");
        var path = Path.Combine(root, "other");
        var install = new NstInstall(bin, () => path, p => path = p);
        for (var run = 0; run < 2; run++)
        {
            using var output = new StringWriter();
            Assert.True(install.Into(output, Settings.Value("NstProject")) == 0, output.ToString());
        }
        var exe = Assert.Single(Directory.GetFiles(bin));
        Assert.Equal([Path.Combine(root, "other"), bin], path.Split(Path.PathSeparator));
        var (_, shown, _) = Proc.Run(exe, ["help"], null, 30000);
        Assert.Contains("nst up", shown);
    }

    [Fact]
    public void The_installed_nst_deletes_the_old_exe_an_install_it_ran_left_beside_it()
    {
        var bin = Path.Combine(root, "bin");
        var path = Path.Combine(root, "other");
        using (var output = new StringWriter())
            Assert.True(new NstInstall(bin, () => path, p => path = p).Into(output, Settings.Value("NstProject")) == 0, output.ToString());
        var exe = Assert.Single(Directory.GetFiles(bin));
        // What an install run by this exe leaves: its own image, renamed aside and still mapped when the install ended.
        File.Copy(exe, $"{exe}.old-{Guid.NewGuid():N}");
        Proc.Run(exe, [], null, 30000);
        Assert.Equal([exe], Directory.GetFiles(bin));
    }

    [Fact]
    public void Keeps_the_old_nst_when_the_path_cannot_be_written()
    {
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var exe = Path.Combine(bin, OperatingSystem.IsWindows() ? "nst.exe" : "nst");
        File.WriteAllText(exe, "old");
        using var output = new StringWriter();
        var install = new NstInstall(bin, () => Path.Combine(root, "other"), _ => throw new UnauthorizedAccessException("denied"));
        Assert.Equal(1, install.Into(output, Settings.Value("NstProject")));
        Assert.Contains("denied", output.ToString());
        Assert.Equal("old", File.ReadAllText(Assert.Single(Directory.GetFiles(bin))));
    }

    [Fact]
    public void Keeps_the_old_nst_when_the_new_one_starts_before_the_path_cannot_be_written()
    {
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var exe = Path.Combine(bin, OperatingSystem.IsWindows() ? "nst.exe" : "nst");
        File.WriteAllText(exe, "old");
        using var output = new StringWriter();
        // The new nst starts, and sweeps its folder, between taking the old one's place and the PATH write.
        var install = new NstInstall(bin, () => Path.Combine(root, "other"), _ =>
        {
            Proc.Run(exe, [], null, 30000);
            throw new UnauthorizedAccessException("denied");
        });
        Assert.Equal(1, install.Into(output, Settings.Value("NstProject")));
        Assert.Contains("denied", output.ToString());
        Assert.Equal("old", File.ReadAllText(Assert.Single(Directory.GetFiles(bin))));
    }

    [Fact]
    public void Keeps_the_old_nst_when_another_install_runs_before_the_path_cannot_be_written()
    {
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var exe = Path.Combine(bin, OperatingSystem.IsWindows() ? "nst.exe" : "nst");
        File.WriteAllText(exe, "old");
        using var output = new StringWriter();
        using var other = new StringWriter();
        var path = Path.Combine(root, "other");
        var second = -1;
        // A second install into the same folder runs while the first holds the old nst aside.
        var install = new NstInstall(bin, () => path, _ =>
        {
            second = new NstInstall(bin, () => path, p => path = p).Into(other, Settings.Value("NstProject"));
            throw new UnauthorizedAccessException("denied");
        });
        Assert.Equal(1, install.Into(output, Settings.Value("NstProject")));
        Assert.True(second == 1, other.ToString());
        Assert.Contains("another nst install", other.ToString());
        Assert.Equal("old", File.ReadAllText(Assert.Single(Directory.GetFiles(bin))));
    }

    [Fact]
    public void Keeps_the_old_nst_when_the_new_one_still_runs_as_the_path_cannot_be_written()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows refuses to delete an exe that is running");
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var exe = Path.Combine(bin, "nst.exe");
        File.WriteAllText(exe, "old");
        using var output = new StringWriter();
        var image = IntPtr.Zero;
        try
        {
            // The new exe mapped as an image, as a running nst maps it: Windows lets it be renamed but not deleted.
            var install = new NstInstall(bin, () => Path.Combine(root, "other"), _ =>
            {
                image = LoadLibraryExW(exe, IntPtr.Zero, LoadAsImageResource);
                Assert.NotEqual(IntPtr.Zero, image);
                throw new UnauthorizedAccessException("denied");
            });
            Assert.Equal(1, install.Into(output, Settings.Value("NstProject")));
            Assert.Equal("old", File.ReadAllText(exe));
        }
        finally
        {
            if (image != IntPtr.Zero) FreeLibrary(image);
        }
        // Once the new nst has ended, the next start deletes it.
        NstInstall.Sweep(exe);
        Assert.Equal([exe], Directory.GetFiles(bin));
    }

    const uint LoadAsImageResource = 0x20;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool FreeLibrary(IntPtr module);

    [Fact]
    public void Leaves_only_the_old_nst_when_it_cannot_be_moved_aside()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows refuses to rename a file another process holds open");
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var exe = Path.Combine(bin, "nst.exe");
        File.WriteAllText(exe, "old");
        using var output = new StringWriter();
        using (new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(1, new NstInstall(bin, () => bin, _ => { }).Into(output, Settings.Value("NstProject")));
        Assert.Equal("old", File.ReadAllText(Assert.Single(Directory.GetFiles(bin))));
    }

    [Fact]
    public void Tells_a_posix_shell_profile_a_line_that_puts_the_folder_on_the_path()
    {
        var gitBash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe");
        var sh = OperatingSystem.IsWindows() ? gitBash : "/bin/sh";
        Assert.SkipUnless(File.Exists(sh), "this host has no POSIX shell");
        const string bin = "/home/it's me/$HOME/.nst/bin";
        var (code, shown, _) = Proc.Run(sh, ["-c", NstInstall.ExportLine(bin) + "; printf %s \"$PATH\""], null, 30000);
        Assert.Equal(0, code);
        Assert.StartsWith(bin + ":", shown);
    }

    [Fact]
    public void Finds_the_folder_on_the_path_when_the_entry_holds_a_variable()
    {
        Environment.SetEnvironmentVariable("NST_TEST_ROOT", root);
        Assert.True(NstInstall.OnPath($"C:\\other{Path.PathSeparator}%NST_TEST_ROOT%{Path.DirectorySeparatorChar}bin", Path.Combine(root, "bin")));
    }
}

/// <summary>Tests that change the process's current folder, run alone so no other test sees it moved.</summary>
[CollectionDefinition(nameof(CurrentFolder), DisableParallelization = true)]
public sealed class CurrentFolder;

/// <summary>nst install builds with nst's own SDK, wherever it is run from.</summary>
[Collection(nameof(CurrentFolder))]
public sealed class NstInstallFolderTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-install-").FullName;
    readonly string start = Environment.CurrentDirectory;

    public void Dispose()
    {
        Environment.CurrentDirectory = start;
        HerdrTests.Delete(root);
    }

    [Fact]
    public void Builds_with_nsts_own_sdk_when_run_from_a_folder_whose_global_json_pins_another()
    {
        var elsewhere = Directory.CreateDirectory(Path.Combine(root, "elsewhere")).FullName;
        File.WriteAllText(Path.Combine(elsewhere, "global.json"), "{ \"sdk\": { \"version\": \"8.0.100\", \"rollForward\": \"disable\" } }");
        Environment.CurrentDirectory = elsewhere;
        var path = Path.Combine(root, "other");
        using var output = new StringWriter();
        Assert.True(new NstInstall(Path.Combine(root, "bin"), () => path, p => path = p).Into(output, Path.GetFullPath(Settings.Value("NstProject"))) == 0, output.ToString());
    }
}
