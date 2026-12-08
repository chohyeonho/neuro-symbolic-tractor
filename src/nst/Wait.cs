namespace Nst;

/// <summary>Polls a condition until it holds or time runs out.</summary>
public static class Wait
{
    /// <summary>Whether done held within timeoutMs, asked every stepMs and once more at the end.</summary>
    public static bool Until(Func<bool> done, int timeoutMs, int stepMs = 100)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (!done())
        {
            if (Environment.TickCount64 >= until) return done();
            Thread.Sleep(stepMs);
        }
        return true;
    }
}
