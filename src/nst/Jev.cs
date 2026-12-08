namespace Nst;

/// <summary>Carries one request body to Jev with its key and brings back the reply body; a failure to reach Jev throws.</summary>
public interface IJevTransport
{
    string Send(string request, string key);
}

/// <summary>One case Jev judges: a problem and the texts of the knowledge retrieved for it.</summary>
public sealed record JevCase(string Problem, string[] Retrieved);

/// <summary>Jev's answer: one probability per case in order, or why there is none.</summary>
public sealed record JevAnswer(double[]? Fit, string? Error);

/// <summary>Jev, the independent semantic judge: whether retrieved knowledge fits each problem.</summary>
/// <remarks>A reply body is never kept, printed or returned. See contracts/verification.md.</remarks>
public sealed class Jev
{
    /// <summary>A judge that sends through transport, names model, and reads its key from key on every call.</summary>
    public Jev(IJevTransport transport, string model, Func<string?> key) => throw new NotImplementedException();

    /// <summary>The key from the variable's value when it is not blank, else from the file when it is not blank, else null.</summary>
    public static string? Key(string? variable, string file) => throw new NotImplementedException();

    /// <summary>The probability Jev gives each case, or an error that holds no part of the reply.</summary>
    public JevAnswer Fits(IReadOnlyList<JevCase> cases) => throw new NotImplementedException();
}
