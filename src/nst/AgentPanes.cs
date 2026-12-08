using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The agents' session: a Herdr session with a producer agent tab and a consumer agent tab.</summary>
/// <remarks>Each tab runs this machine's agent program; the owner attaches to the session and opens either tab himself.</remarks>
public sealed class AgentPanes(Herdr herdr)
{
    /// <summary>An open agents' session and the pane of each agent.</summary>
    public sealed record Opened(Herdr.Session Session, string Producer, string Consumer);

    /// <summary>The tab labels, in the order the tabs stand.</summary>
    public const string ProducerTab = "producer", ConsumerTab = "consumer";

    /// <summary>Opens a session in cwd and starts program, one argument per element, in a producer tab and a consumer tab.</summary>
    /// <remarks>Returns once Herdr has queued both lines; the session stays open. On any failure the session is closed.</remarks>
    public Opened Up(IReadOnlyList<string> program, string cwd)
    {
        var session = herdr.Open(cwd, SessionName(cwd));
        try
        {
            herdr.NameTab(session, ProducerTab);
            var consumer = herdr.NewTab(session, ConsumerTab, cwd);
            foreach (var pane in new[] { session.Pane, consumer }) herdr.Run(session, pane, Line(herdr.PaneShell(session, pane), program));
            return new(session, session.Pane, consumer);
        }
        catch { herdr.Abandon(session); throw; }
    }

    /// <summary>The session name of a folder, the same on every run, so a later nst up in that folder finds the session.</summary>
    public static string SessionName(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (OperatingSystem.IsWindows()) full = full.ToLowerInvariant();
        return "nst-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..12];
    }

    /// <summary>The folder's session: the running one if there is one, else one Up opens; Opened is null when it was running.</summary>
    public (string Session, Opened? Opened) Reuse(IReadOnlyList<string> program, string cwd)
    {
        var name = SessionName(cwd);
        return herdr.Running(name) ? (name, null) : (name, Up(program, cwd));
    }

    /// <summary>The command line that runs program in shell with every argument arriving unchanged, or a refusal naming why it cannot.</summary>
    public static string Line(string shell, IReadOnlyList<string> program)
    {
        for (var i = 0; i < program.Count; i++)
        {
            var a = program[i];
            // A line break or an escape typed into a terminal acts instead of arriving.
            if (a.Any(char.IsControl))
                throw new InvalidOperationException($"AgentProgram element {i} holds a control character (U+{(int)a.First(char.IsControl):X4}), which a terminal acts on instead of passing.");
            // cmd expands ! too when delayed expansion is on, and nst cannot see whether it is.
            var changed = shell switch
            {
                "powershell" or "pwsh" => a.Length == 0 || a.Contains('"') || a.EndsWith('\\'),
                "cmd" => a.Contains('"') || a.Contains('%') || a.Contains('!') || a.EndsWith('\\'),
                _ => false,
            };
            if (changed)
                throw new InvalidOperationException($"{shell} would not pass AgentProgram element {i} ({a}) unchanged: an empty element, a double quote, a trailing backslash or, in cmd, a % or !.");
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
            _ => throw new InvalidOperationException($"nst does not know how {shell}, the pane's shell, quotes arguments, so it sends no AgentProgram."),
        };
    }

    /// <summary>The settings that stop Git Bash and MSYS2 rewriting arguments, as a POSIX prefix to one command.</summary>
    public const string NoPathConversion = "MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' ";

    /// <summary>The single quotes PowerShell reads: the ASCII one and U+2018 to U+201B.</summary>
    static readonly char[] PowerShellQuotes = ['\'', '‘', '’', '‚', '‛'];

    /// <summary>An argument for inside PowerShell single quotes, each of its single quotes doubled.</summary>
    static string PowerShellQuoted(string a) =>
        string.Concat(a.Select(c => PowerShellQuotes.Contains(c) ? new string(c, 2) : c.ToString()));

    /// <summary>Whether nst runs in a terminal it can hand to Herdr to attach.</summary>
    static bool InTerminal => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    [NstAction("up", "open this folder's nst session in Herdr with a producer agent tab and a consumer agent tab, or find it running, and attach")]
    public static int Launch(TextWriter output)
    {
        if (!Settings.Machine().TryGetValue("AgentProgram", out var program) || program.Count == 0)
        {
            output.WriteLine($"nst needs AgentProgram, the agent program and its arguments, in this machine's file ({Settings.Value("MachineFile")}).");
            return 1;
        }
        var herdr = Herdr.Pinned();
        var (name, opened) = new AgentPanes(herdr).Reuse(program, Environment.CurrentDirectory);
        // Without a terminal to attach, the caller gets the session and the line that attaches to it.
        if (InTerminal) return herdr.Attach(name);
        output.WriteLine(new JsonObject
        {
            ["session"] = name,
            ["opened"] = opened is not null,
            ["attach"] = new JsonArray(herdr.Exe, "session", "attach", name),
        }.ToJsonString());
        return 0;
    }
}
