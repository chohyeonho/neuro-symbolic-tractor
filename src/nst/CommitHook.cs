using System.Text;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>nst's git commit-msg hook: git hands it the message it is about to store, and a message matching an AiCredit
/// pattern of the machine file stops the commit.</summary>
public sealed class CommitHook(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string machineFile)
{
    /// <summary>The line that marks a commit-msg hook as nst's own.</summary>
    const string Marker = "# nst commit-msg hook";

    /// <summary>Why message may not be stored, or null when it may.</summary>
    public string? Reason(string message)
    {
        if (!machine.TryGetValue("AiCredit", out var credit))
            return $"This machine's file ({machineFile}) has no AiCredit list, so nst refuses every commit.";
        return credit.Any(p => Regex.IsMatch(message, p, RegexOptions.IgnoreCase | RegexOptions.Multiline))
            ? "A commit does not carry an AI co-author trailer or credit line. Drop it and commit again." : null;
    }

    /// <remarks>Fails closed: a machine file it cannot read throws, and the action prints it and fails, which stops the commit.</remarks>
    [NstAction("commit-msg", "check the commit message file git hands its commit-msg hook for AI credit lines", 5)]
    public static int Check(TextWriter output, string file, string machineFile = "")
    {
        var path = machineFile.Length > 0 ? machineFile : Settings.Value("MachineFile");
        if (new CommitHook(Settings.Machine(Settings.Full(path)), path).Reason(File.ReadAllText(file)) is not { } reason) return 0;
        output.WriteLine(reason);
        return 1;
    }

    [NstAction("commit-hook", "install nst's commit-msg hook into the git repository of the current folder", 5)]
    public static int Install(TextWriter output)
    {
        if (Hooks(Environment.CurrentDirectory) is not { } hooks) { output.WriteLine("The current folder is not in a git repository."); return 1; }
        var refusal = Write(hooks, $"exec {NstCommand()} commit-msg \"$1\"");
        output.WriteLine(refusal ?? Path.Combine(hooks, "commit-msg"));
        return refusal is null ? 0 : 1;
    }

    /// <summary>The program, then its leading arguments, that runs this nst: run as dotnet nst.dll, dotnet and nst.dll; otherwise this nst executable.</summary>
    public static IReadOnlyList<string> NstProgram()
    {
        var exe = Environment.ProcessPath!.Replace('\\', '/');
        return Path.GetFileNameWithoutExtension(exe) == "dotnet" ? [exe, typeof(CommitHook).Assembly.Location.Replace('\\', '/')] : [exe];
    }

    /// <summary>The command, quoted for sh, that runs this nst: NstProgram with each part in double quotes.</summary>
    public static string NstCommand() => string.Join(' ', NstProgram().Select(part => $"\"{part}\""));

    /// <summary>Writes the hook into the hooks folder with line as its command, or returns why not: a hook that is not nst's.</summary>
    public static string? Write(string hooks, string line)
    {
        var file = Path.Combine(hooks, "commit-msg");
        // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine -- hooks is the folder git rev-parse names for a local repository, or a test's temp folder, never network or request input
        if (File.Exists(file) && !Ours(File.ReadAllText(file))) return $"{file} is another commit-msg hook; nst does not replace it.";
        Directory.CreateDirectory(hooks);
        // A commit may be running the hook, so it is written beside it and moved over it whole, never rewritten in place.
        var temp = file + "." + Path.GetRandomFileName();
        // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine -- hooks is the folder git rev-parse names for a local repository, or a test's temp folder, never network or request input
        File.WriteAllText(temp, $"#!/bin/sh\n{Marker}\n{line}\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine -- hooks is the folder git rev-parse names for a local repository, or a test's temp folder, never network or request input
            File.Move(temp, file, overwrite: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            File.Delete(temp);
            return $"nst could not replace {file} ({e.Message}); a running commit may hold it, and it is left as it was. Run nst commit-hook again.";
        }
    }

    /// <summary>Whether the git repository of folder has nst's commit-msg hook.</summary>
    public static bool Installed(string folder) =>
        Hooks(folder) is { } hooks && File.Exists(Path.Combine(hooks, "commit-msg")) && Ours(File.ReadAllText(Path.Combine(hooks, "commit-msg")));

    /// <summary>Whether a hook's text is nst's: its second line is exactly the marker, wherever else a foreign hook may quote it.</summary>
    static bool Ours(string text) => text.Split('\n') is [_, Marker, ..];

    /// <summary>The hooks folder git uses for the repository of folder, or null when folder is in none.</summary>
    static string? Hooks(string folder)
    {
        // git writes paths as UTF-8, whatever the console's code page.
        var (code, output, _) = Proc.Run("git", ["-C", folder, "rev-parse", "--git-path", "hooks"], null, encoding: new UTF8Encoding(false));
        return code == 0 && output.Trim().Length > 0 ? Path.GetFullPath(Path.Combine(folder, output.Trim())) : null;
    }
}
