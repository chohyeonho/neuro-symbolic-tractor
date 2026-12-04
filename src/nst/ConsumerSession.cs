using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Where a consumer works: a Herdr session the harness opens, with this machine's session program sent to its pane.</summary>
public sealed class ConsumerSession(Herdr herdr)
{
    /// <summary>Opens a Herdr session in cwd and sends program, one argument per element, to its pane; the session stays open.</summary>
    /// <remarks>Returns once Herdr has queued the line; whether the program started shows in the pane, not here.</remarks>
    public (Herdr.Session Session, string Line) Start(IReadOnlyList<string> program, string cwd)
    {
        var session = herdr.Open(cwd);
        try
        {
            var line = Line(herdr.PaneShell(session), program);
            herdr.Run(session, line);
            return (session, line);
        }
        catch { herdr.Close(session); throw; }
    }

    /// <summary>The command line that runs program in shell with every argument arriving unchanged.</summary>
    /// <remarks>Windows PowerShell drops an empty argument and changes one holding a double quote or ending in a backslash
    /// when it passes it to a program, and cmd expands % and reads quotes its own way, so those are refused, as is a shell
    /// whose quoting nst does not know.</remarks>
    public static string Line(string shell, IReadOnlyList<string> program)
    {
        for (var i = 0; i < program.Count; i++)
        {
            var a = program[i];
            var changed = shell switch
            {
                "powershell" or "pwsh" => a.Length == 0 || a.Contains('"') || a.EndsWith('\\'),
                "cmd" => a.Contains('"') || a.Contains('%') || a.EndsWith('\\'),
                _ => false,
            };
            if (changed)
                throw new InvalidOperationException($"{shell} would not pass SessionProgram element {i} ({a}) unchanged: an empty element, a double quote, a trailing backslash or, in cmd, a %.");
        }
        return shell switch
        {
            "powershell" or "pwsh" => "& " + string.Join(' ', program.Select(a => "'" + a.Replace("'", "''") + "'")),
            "cmd" => string.Join(' ', program.Select(a => "\"" + a + "\"")),
            // fish reads \\ and \' inside single quotes; the POSIX shells read nothing there but the closing quote.
            "fish" => string.Join(' ', program.Select(a => "'" + a.Replace("\\", "\\\\").Replace("'", "\\'") + "'")),
            "sh" or "bash" or "zsh" or "dash" or "ksh" or "mksh" or "ash" or "yash" => string.Join(' ', program.Select(a => "'" + a.Replace("'", "'\\''") + "'")),
            _ => throw new InvalidOperationException($"nst does not know how {shell}, the pane's shell, quotes arguments, so it sends no SessionProgram."),
        };
    }

    [NstAction("consumer", "open a Herdr session here, send this machine's SessionProgram to its pane, and print the session as JSON")]
    public static int Launch(TextWriter output)
    {
        try
        {
            if (!Settings.Machine().TryGetValue("SessionProgram", out var program) || program.Count == 0)
            {
                output.WriteLine($"nst needs SessionProgram in this machine's file ({Settings.Value("MachineFile")}).");
                return 1;
            }
            var (session, line) = new ConsumerSession(Herdr.Pinned()).Start(program, Environment.CurrentDirectory);
            output.WriteLine(new JsonObject { ["session"] = session.Name, ["pane"] = session.Pane, ["sent"] = line }.ToJsonString());
            return 0;
        }
        catch (Exception e)
        {
            output.WriteLine($"nst consumer failed ({e.GetType().Name}): {e.Message}");
            return 1;
        }
    }
}
