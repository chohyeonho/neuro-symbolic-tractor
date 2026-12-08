using System.Text;

namespace Nst;

/// <summary>Checks one Lean file and returns Lean's exit code and everything it printed; a Lean that cannot run throws.</summary>
public interface ILeanRunner
{
    (int Code, string Output) Check(string file);
}

/// <summary>Runs the lean on PATH in the file's folder, so elan picks the toolchain the lean-toolchain there pins.</summary>
public sealed class LeanRunner : ILeanRunner
{
    readonly int timeoutMs;

    /// <summary>A runner that stops Lean after timeoutMs.</summary>
    public LeanRunner(int timeoutMs) =>
        this.timeoutMs = timeoutMs > 0 ? timeoutMs : throw new ArgumentOutOfRangeException(nameof(timeoutMs), "is not positive");

    /// <summary>Lean's exit code and its output and errors, read as UTF-8; a Lean that cannot start or runs too long throws.</summary>
    public (int Code, string Output) Check(string file)
    {
        var full = Path.GetFullPath(file);
        var (code, output, errors) = Proc.Run("lean", [full], Path.GetDirectoryName(full), timeoutMs, new UTF8Encoding(false));
        return (code, output + errors);
    }
}
