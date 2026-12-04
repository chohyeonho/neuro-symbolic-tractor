namespace Nst;

/// <summary>The independent semantic judge of verification: whether the knowledge retrieved for each problem fits it.</summary>
public interface IJudge
{
    /// <summary>The probability that each problem's retrieved knowledge answers it, or why the judge could not answer.</summary>
    (double[]? Fit, string? Error) Fits(IReadOnlyList<(string Problem, string[] Retrieved)> cases);
}
