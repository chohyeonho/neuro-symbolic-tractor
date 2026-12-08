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
        var (_, shown, _) = Proc.Run(exe, [], null, 30000);
        Assert.Contains("nst up", shown);
    }

    [Fact]
    public void Finds_the_folder_on_the_path_when_the_entry_holds_a_variable()
    {
        Environment.SetEnvironmentVariable("NST_TEST_ROOT", root);
        Assert.True(NstInstall.OnPath($"C:\\other{Path.PathSeparator}%NST_TEST_ROOT%{Path.DirectorySeparatorChar}bin", Path.Combine(root, "bin")));
    }
}
