namespace Nst;

/// <summary>Checks one Lean file and returns Lean's exit code and everything it printed; a Lean that cannot run throws.</summary>
public interface ILeanRunner
{
    (int Code, string Output) Check(string file);
}

/// <summary>Runs the lean on PATH in the file's folder, so elan picks the toolchain the lean-toolchain there pins.</summary>
public sealed class LeanRunner : ILeanRunner
{
    /// <summary>A runner that stops Lean after timeoutMs.</summary>
    public LeanRunner(int timeoutMs) => throw new NotImplementedException();

    public (int Code, string Output) Check(string file) => throw new NotImplementedException();
}
