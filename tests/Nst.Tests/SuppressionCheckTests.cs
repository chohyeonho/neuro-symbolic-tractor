using System.Diagnostics;
using Xunit;

namespace Nst.Tests;

/// <summary>
/// The pre-codex workflow runs .github/scripts/check-suppressions.sh before Semgrep; these run it with Git for Windows' sh
/// on a throwaway repository holding one C# line. This file is C# the check reads too, so the samples spell the skip keyword
/// as SKIP (lower case), LOUD (upper case) and SHORT (the short upper-case form), and the CodeQL one as CQL; Check writes the
/// real words.
/// </summary>
public class SuppressionCheckTests
{
    [Theory]
    // Semgrep obeys the first skip on a line, so the bare one here drops every rule while a well-formed one stands beside it.
    [InlineData("Foo(); // SKIP // SKIP: x -- y")]
    [InlineData("Foo(); // SKIP: x -- y // SKIP")]
    [InlineData("Foo(); // SHORT // SKIP: x -- y")]
    [InlineData("Foo(); // SKIP")]
    [InlineData("Foo(); // SKIP: x")]
    public void Refuses_a_line_with_any_semgrep_skip_that_lacks_a_rule_or_a_reason(string line)
    {
        var (code, output) = Check(line);
        Assert.NotEqual(0, code);
        Assert.Contains(Spell(line), output);
    }

    [Theory]
    [InlineData("Foo(); // SKIP: x -- y")]
    [InlineData("Foo(); // LOUD: x.y, z -- because")]
    [InlineData("Foo(); // SKIP: a -- b // SKIP: c -- d")]
    public void Passes_a_line_whose_every_semgrep_skip_names_a_rule_and_a_reason(string line)
    {
        var (code, output) = Check(line);
        Assert.True(code == 0, output);
    }

    [Theory]
    // A reason after a second marker must not vouch for a bare first one, nor a reason before it for a bare last one.
    [InlineData("Foo(); // CQL[cs/x] // CQL[cs/y] because")]
    [InlineData("Foo(); // CQL[cs/x] because // CQL[cs/y]")]
    [InlineData("Foo(); // CQL[cs/x]")]
    [InlineData("Foo(); // CQL[] because")]
    public void Refuses_a_line_with_any_codeql_marker_that_lacks_its_own_reason(string line)
    {
        var (code, output) = Check(line);
        Assert.NotEqual(0, code);
        Assert.Contains(Spell(line), output);
    }

    [Theory]
    [InlineData("Foo(); // CQL[cs/x] because")]
    [InlineData("Foo(); // CQL[cs/x] because // CQL[cs/y] also")]
    public void Passes_a_line_whose_every_codeql_marker_has_its_own_reason(string line)
    {
        var (code, output) = Check(line);
        Assert.True(code == 0, output);
    }

    [Fact]
    public void Passes_this_repository()
    {
        var (code, output) = Run(Repo.Root);
        Assert.True(code == 0, output);
    }

    static (int Code, string Output) Check(string line)
    {
        var dir = Directory.CreateTempSubdirectory("nst-suppressions-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "Sample.cs"), Spell(line) + "\n");
            Git(dir, "init", "-q");
            Git(dir, "add", "Sample.cs");
            return Run(dir);
        }
        finally { TryDelete(dir); }
    }

    static string Spell(string line)
    {
        const string Word = "nose" + "mgrep";
        return line.Replace("CQL", "c" + "odeql").Replace("SKIP", Word).Replace("LOUD", Word.ToUpperInvariant()).Replace("SHORT", Word[..5].ToUpperInvariant());
    }

    static void Git(string dir, params string[] args)
    {
        var (code, _, err) = Proc.Run("git", args, dir, 30000);
        Assert.True(code == 0, err);
    }

    static (int Code, string Output) Run(string dir)
    {
        // Git for Windows keeps sh, grep, awk and xargs in usr/bin, three folders above its exec path.
        var exec = Proc.Run("git", ["--exec-path"], null, 30000).Out.Trim();
        var bin = Path.GetFullPath(Path.Combine(exec, "..", "..", "..", "usr", "bin"));
        var script = Path.Combine(Repo.Root, ".github", "scripts", "check-suppressions.sh").Replace('\\', '/');
        var start = new ProcessStartInfo(Path.Combine(bin, "sh.exe"), [script])
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        using var sh = Process.Start(start)!;
        var err = sh.StandardError.ReadToEndAsync();
        var output = sh.StandardOutput.ReadToEnd();
        Assert.True(sh.WaitForExit(60000), "the check did not finish in 60 s");
        return (sh.ExitCode, output + err.Result);
    }

    static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
