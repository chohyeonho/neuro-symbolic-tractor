using System.ComponentModel;
using System.Diagnostics;

namespace Nst;

/// <summary>The one way nst runs another program and waits for it.</summary>
public static class Proc
{
    /// <summary>Runs exe with args in cwd (null: the current folder) and returns its exit code, standard output and standard error.
    /// A program that cannot start, or still runs after timeoutMs, is an InvalidOperationException that names it.</summary>
    public static (int Code, string Out, string Err) Run(string exe, IReadOnlyList<string> args, string? cwd, int timeoutMs = Timeout.Infinite)
    {
        Process? started;
        try { started = Process.Start(new ProcessStartInfo(exe, args) { WorkingDirectory = cwd ?? "", RedirectStandardOutput = true, RedirectStandardError = true }); }
        catch (Win32Exception x) { throw new InvalidOperationException($"cannot run {exe} ({x.Message})", x); }
        using var p = started ?? throw new InvalidOperationException($"{exe} did not start");
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { p.Kill(entireProcessTree: true); throw new InvalidOperationException($"{exe} {string.Join(' ', args)}: timed out"); }
        return (p.ExitCode, o.Result, e.Result);
    }
}
