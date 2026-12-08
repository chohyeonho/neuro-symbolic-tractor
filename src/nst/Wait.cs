using System.Runtime.ExceptionServices;

namespace Nst;

/// <summary>Polls a condition until it holds or time runs out.</summary>
public static class Wait
{
    /// <summary>The least time an ask is given, even at the deadline.</summary>
    public const int MinAskMs = 500;

    /// <summary>Whether done held within timeoutMs, asked every stepMs and once more at the end.</summary>
    /// <remarks>Each ask is handed the time left, never under MinAskMs. A failed ask is asked again;
    /// the last failure is thrown when time runs out.</remarks>
    public static bool Until(Func<int, bool> done, int timeoutMs, int stepMs = 100)
    {
        var (held, failed) = Poll(done, timeoutMs, stepMs);
        if (!held && failed is not null) ExceptionDispatchInfo.Throw(failed);
        return held;
    }

    /// <summary>Whether done held within timeoutMs, for an ask that takes no time limit.</summary>
    public static bool Until(Func<bool> done, int timeoutMs, int stepMs = 100) => Until(_ => done(), timeoutMs, stepMs);

    /// <summary>Waits as Until does; when done never held, throws what did not happen with the last failure.</summary>
    public static void For(Func<int, bool> done, int timeoutMs, string what, int stepMs = 100)
    {
        var (held, failed) = Poll(done, timeoutMs, stepMs);
        if (held) return;
        throw new InvalidOperationException($"{what} within {timeoutMs} ms" + (failed is null ? "" : $"; last failure: {failed.Message}"), failed);
    }

    static (bool Held, InvalidOperationException? Failed) Poll(Func<int, bool> done, int timeoutMs, int stepMs)
    {
        var until = Environment.TickCount64 + timeoutMs;
        InvalidOperationException? failed = null;
        while (true)
        {
            var left = until - Environment.TickCount64;
            try { if (done((int)Math.Max(left, MinAskMs))) return (true, null); }
            catch (InvalidOperationException e) { failed = e; }
            if (left <= 0) return (false, failed);
            Thread.Sleep((int)Math.Clamp(until - Environment.TickCount64, 0, stepMs));
        }
    }
}
