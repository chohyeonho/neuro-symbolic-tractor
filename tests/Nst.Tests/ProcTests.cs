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
}
