namespace Nst;

/// <summary>Polls a condition until it holds or time runs out.</summary>
public static class Wait
{
    /// <summary>Whether done held within timeoutMs, asked every stepMs and once more at the end.</summary>
    /// <remarks>An ask that fails with InvalidOperationException is asked again, as a server just started may not answer yet;
    /// only the last ask's failure is thrown.</remarks>
    public static bool Until(Func<bool> done, int timeoutMs, int stepMs = 100)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            var last = Environment.TickCount64 >= until;
            try
            {
                if (done()) return true;
                if (last) return false;
            }
            catch (InvalidOperationException) when (!last) { }
            Thread.Sleep(stepMs);
        }
    }
}
