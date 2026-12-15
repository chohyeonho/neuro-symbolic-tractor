using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Nst;

/// <summary>The one way nst runs another program and waits for it.</summary>
public static class Proc
{
    /// <summary>How long an exited program's output may still take to arrive once the deadline is spent.</summary>
    const int DrainMs = 1000;

    /// <summary>Runs exe with args in cwd (null: the current folder) and returns its exit code, standard output and standard error, read in encoding (null: the console's).
    /// A program that cannot start, or whose run and output take longer than timeoutMs, is an InvalidOperationException that names it.</summary>
    /// <remarks>A program can exit while a child it left behind still holds its output open, so the reads share the deadline.</remarks>
    /// <remarks>env, when given, sets each named variable for the program, or takes it away when its value is null.</remarks>
    public static (int Code, string Out, string Err) Run(string exe, IReadOnlyList<string> args, string? cwd, int timeoutMs = Timeout.Infinite, Encoding? encoding = null, IReadOnlyDictionary<string, string?>? env = null)
    {
        Process? started;
        var start = new ProcessStartInfo(exe, args) { WorkingDirectory = cwd ?? "", RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = encoding, StandardErrorEncoding = encoding };
        foreach (var (name, value) in env ?? new Dictionary<string, string?>())
            if (value is null) start.Environment.Remove(name); else start.Environment[name] = value;
        try { started = Process.Start(start); }
        catch (Win32Exception x) { throw new InvalidOperationException($"cannot run {exe} ({x.Message})", x); }
        using var p = started ?? throw new InvalidOperationException($"{exe} did not start");
        var clock = Stopwatch.StartNew();
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        int Left() => timeoutMs == Timeout.Infinite ? Timeout.Infinite : (int)Math.Max(0, timeoutMs - clock.ElapsedMilliseconds);
        if (!p.WaitForExit(Left())) { p.Kill(entireProcessTree: true); throw new InvalidOperationException($"{exe} {string.Join(' ', args)}: timed out"); }
        // A program that exits right at the deadline still gets a moment for its pipes to drain.
        if (!Task.WaitAll([o, e], timeoutMs == Timeout.Infinite ? Timeout.Infinite : Math.Max(Left(), DrainMs))) throw new InvalidOperationException($"{exe} {string.Join(' ', args)}: exited, but its output was still open after {timeoutMs} ms");
        return (p.ExitCode, o.Result, e.Result);
    }
}
