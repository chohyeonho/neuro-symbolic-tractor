using System.Text;

namespace Nst;

/// <summary>Reaches skim, the owner's private program, so a session whose only tool is nst can still read and answer his lines.</summary>
/// <remarks>skim stays private: the machine file's Skim key names where it is, and this repository holds only the pass-through. nst's own
/// guard judges every call against the shapes in Allow.skim before skim runs, so skim reaches nst no wider than that list.</remarks>
public static class Skim
{
    [NstAction("skim", "run skim, the private program the machine file's Skim key names, with call as its words, such as \"window lines\", when the call fits a shape in Allow.skim", 8)]
    public static int Run(TextWriter output, string call)
    {
        var machine = Settings.Machine();
        var guard = new Guard(machine, Settings.Value("MachineFile"), CommitHook.Installed);
        return RunWith(output, call, machine, guard, Environment.CurrentDirectory);
    }

    /// <summary>Runs skim with call's words in cwd when the guard lets "skim call" run, and prints what it prints; its exit code is the action's.</summary>
    /// <remarks>Refused: a call that is not one plain command, one no shape in Allow.skim fits, and any call when the machine file names no skim.</remarks>
    public static int RunWith(TextWriter output, string call, IReadOnlyDictionary<string, IReadOnlyList<string>> machine, Guard guard, string cwd)
    {
        var (commands, unread) = Shell.Read(call);
        // One command only: a call joined by ; or | would hand the guard more than the skim words this action runs.
        if (unread is null && commands.Count != 1)
            unread = $"{commands.Count} commands where nst skim takes the words of one";
        if (unread is not null)
        {
            output.WriteLine($"nst skim takes plain words, one command's worth, and this call holds {unread}, so it refuses it.");
            return 1;
        }
        var words = commands[0];
        // Some skim commands ignore --help and run, as skim deploy --help once installed an old build into every session.
        if (words.FirstOrDefault(w => w is "--help" or "-h") is { } help)
        {
            output.WriteLine($"nst skim never hands skim {help}: a skim command may ignore it and run. Read skim's source for its usage.");
            return 1;
        }
        if (guard.Reason("skim " + call, cwd) is { } refused)
        {
            output.WriteLine(refused);
            return 1;
        }
        if (!machine.TryGetValue("Skim", out var exe) || exe.Count != 1 || exe[0].Length == 0)
        {
            output.WriteLine($"nst skim needs this machine's file ({Settings.Value("MachineFile")}) to name skim: add \"Skim\": [\"<full path of skim's program>\"],");
            return 1;
        }
        // skim writes UTF-8 whatever the console's code page, so its Korean reads back whole.
        var (code, text, error) = Proc.Run(Settings.Full(exe[0]), words, cwd, encoding: new UTF8Encoding(false));
        Print(output, (text + error).ReplaceLineEndings("\n").TrimEnd('\n'), FileActions.MaxLines, FileActions.MaxChars);
        return code;
    }

    /// <summary>Prints text's lines within maxLines lines and maxChars characters; when they cut it, the last line says how many were left out.</summary>
    /// <remarks>skim prints his open lines most urgent first, so the lines kept are the ones that matter most.</remarks>
    public static void Print(TextWriter output, string text, int maxLines, int maxChars)
    {
        if (text.Length == 0) return;
        var lines = text.Split('\n');
        // The note on what was left out takes a line and its characters are kept back.
        const int NoteRoom = 120;
        var (kept, chars) = (0, 0);
        var fits = lines.Length <= maxLines && text.Length + lines.Length * output.NewLine.Length <= maxChars;
        while (kept < lines.Length && (fits || kept < maxLines - 1 && chars + lines[kept].Length + output.NewLine.Length <= maxChars - NoteRoom))
        {
            output.WriteLine(lines[kept]);
            chars += lines[kept].Length + output.NewLine.Length;
            kept++;
        }
        if (kept < lines.Length) output.WriteLine($"nst skim: {lines.Length - kept} more lines of skim's output left out by nst's output cap");
    }
}
