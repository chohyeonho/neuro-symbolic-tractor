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
    /// <remarks>input, when given, is written to the program's standard input, which is then closed, as git patch-id reads a patch.</remarks>
    public static (int Code, string Out, string Err) Run(string exe, IReadOnlyList<string> args, string? cwd, int timeoutMs = Timeout.Infinite, Encoding? encoding = null, IReadOnlyDictionary<string, string?>? env = null, string? input = null)
    {
        Process? started;
        var start = new ProcessStartInfo(exe, args) { WorkingDirectory = cwd ?? "", RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input is not null, StandardOutputEncoding = encoding, StandardErrorEncoding = encoding };
        if (input is not null) start.StandardInputEncoding = encoding ?? new UTF8Encoding(false);
        foreach (var (name, value) in env ?? new Dictionary<string, string?>())
            if (value is null) start.Environment.Remove(name); else start.Environment[name] = value;
        try { started = Process.Start(start); }
        catch (Win32Exception x) { throw new InvalidOperationException($"cannot run {exe} ({x.Message})", x); }
        using var p = started ?? throw new InvalidOperationException($"{exe} did not start");
        var clock = Stopwatch.StartNew();
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        // The input is written while the output is read, so a program that answers as it reads never blocks on a full pipe.
        if (input is not null) { p.StandardInput.Write(input); p.StandardInput.Close(); }
        int Left() => timeoutMs == Timeout.Infinite ? Timeout.Infinite : (int)Math.Max(0, timeoutMs - clock.ElapsedMilliseconds);
        if (!p.WaitForExit(Left())) { p.Kill(entireProcessTree: true); throw new InvalidOperationException($"{exe} {string.Join(' ', args)}: timed out"); }
        // A program that exits right at the deadline still gets a moment for its pipes to drain.
        if (!Task.WaitAll([o, e], timeoutMs == Timeout.Infinite ? Timeout.Infinite : Math.Max(Left(), DrainMs))) throw new InvalidOperationException($"{exe} {string.Join(' ', args)}: exited, but its output was still open after {timeoutMs} ms");
        return (p.ExitCode, o.Result, e.Result);
    }
}
