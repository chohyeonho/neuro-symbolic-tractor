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
        catch { herdr.Abandon(session); throw; }
    }

    /// <summary>The command line that runs program in shell with every argument arriving unchanged, or a refusal naming why it cannot.</summary>
    public static string Line(string shell, IReadOnlyList<string> program)
    {
        for (var i = 0; i < program.Count; i++)
        {
            var a = program[i];
            // A line break or an escape typed into a terminal acts instead of arriving.
            if (a.Any(char.IsControl))
                throw new InvalidOperationException($"SessionProgram element {i} holds a control character (U+{(int)a.First(char.IsControl):X4}), which a terminal acts on instead of passing.");
            // cmd expands ! too when delayed expansion is on, and nst cannot see whether it is.
            var changed = shell switch
            {
                "powershell" or "pwsh" => a.Length == 0 || a.Contains('"') || a.EndsWith('\\'),
                "cmd" => a.Contains('"') || a.Contains('%') || a.Contains('!') || a.EndsWith('\\'),
                _ => false,
            };
            if (changed)
                throw new InvalidOperationException($"{shell} would not pass SessionProgram element {i} ({a}) unchanged: an empty element, a double quote, a trailing backslash or, in cmd, a % or !.");
        }
        return shell switch
        {
            "powershell" or "pwsh" => "& " + string.Join(' ', program.Select(a => "'" + PowerShellQuoted(a) + "'")),
            "cmd" => string.Join(' ', program.Select(a => "\"" + a + "\"")),
            // fish reads \\ and \' inside single quotes; the POSIX shells read nothing there but the closing quote.
            "fish" => string.Join(' ', program.Select(a => "'" + a.Replace("\\", "\\\\").Replace("'", "\\'") + "'")),
            // Git Bash and MSYS2 rewrite path-like arguments such as --prefix=/opt for Windows programs unless told not to.
            "sh" or "bash" or "zsh" or "dash" or "ksh" or "mksh" or "ash" or "yash" =>
                NoPathConversion + string.Join(' ', program.Select(a => "'" + a.Replace("'", "'\\''") + "'")),
            _ => throw new InvalidOperationException($"nst does not know how {shell}, the pane's shell, quotes arguments, so it sends no SessionProgram."),
        };
    }

    /// <summary>The settings that stop Git Bash and MSYS2 rewriting arguments, as a POSIX prefix to one command.</summary>
    public const string NoPathConversion = "MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' ";

    /// <summary>The single quotes PowerShell reads: the ASCII one and U+2018 to U+201B.</summary>
    static readonly char[] PowerShellQuotes = ['\'', '‘', '’', '‚', '‛'];

    /// <summary>An argument for inside PowerShell single quotes, each of its single quotes doubled.</summary>
    static string PowerShellQuoted(string a) =>
        string.Concat(a.Select(c => PowerShellQuotes.Contains(c) ? new string(c, 2) : c.ToString()));

    [NstAction("consumer", "open a Herdr session here, send this machine's SessionProgram to its pane, and print the session as JSON")]
    public static int Launch(TextWriter output)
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
}
