using System.Diagnostics;
using Xunit;

namespace Nst.Tests;

/// <summary>Proc.Run is the one way nst runs another program, so its timeout is the bound on every such wait.</summary>
public class ProcTests
{
    [Fact]
    public void Stops_waiting_at_the_timeout_for_output_a_left_behind_child_still_holds()
    {
        // The shell exits at once, leaving a child that holds its output open for five seconds.
        var (exe, args) = OperatingSystem.IsWindows()
            ? ("cmd", new[] { "/c", "start", "/b", "ping", "-n", "6", "127.0.0.1" })
            : ("/bin/sh", new[] { "-c", "sleep 5 &" });
        var clock = Stopwatch.StartNew();
        Assert.Contains("still open", Assert.Throws<InvalidOperationException>(() => Proc.Run(exe, args, null, 1000)).Message);
        Assert.True(clock.ElapsedMilliseconds < 4000, $"Proc.Run waited {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Reads_output_in_the_encoding_it_is_given()
    {
        // git prints a config value as the raw UTF-8 bytes of the file, so only a UTF-8 read gives the text back.
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "[nst]\n\tprobe = café-ü\n", new System.Text.UTF8Encoding(false));
            string[] args = ["config", "--file", file, "--get", "nst.probe"];
            Assert.Equal("café-ü", Proc.Run("git", args, null, 30000, new System.Text.UTF8Encoding(false)).Out.TrimEnd());
            Assert.NotEqual("café-ü", Proc.Run("git", args, null, 30000, System.Text.Encoding.Latin1).Out.TrimEnd());
        }
        finally { File.Delete(file); }
    }
}
