using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The agents' session: a Herdr session with a producer agent tab, and a consumer agent tab for each piece of work the producer opens one for.</summary>
/// <remarks>Each agent tab runs nst agent, with this machine's agent program as its engine; the owner attaches to the session and opens any tab himself.</remarks>
public sealed class AgentPanes(Herdr herdr)
{
    /// <summary>An open agents' session and the producer agent's pane.</summary>
    public sealed record Opened(Herdr.Session Session, string Producer);

    /// <summary>The producer's tab label, and the label a consumer tab takes when the producer names none.</summary>
    public const string ProducerTab = "producer", ConsumerTab = "consumer";

    /// <summary>The role nst agent takes for a consumer that only researches: a consumer in all but its engine, which is SonnetProgram.</summary>
    public const string ResearchRole = "research";

    /// <summary>The role nst agent takes for a producer's worker opened in a tab of its own, as a producer in Orca opens each: it gets the
    /// plain prompt an in-process worker gets, with Harness.ToolWork, that a tool repository's work is carried out by recommendation
    /// without asking 현호님 and nst keeps its decisions inner, no opening turn, and answers its one task; research-worker runs it on SonnetProgram.</summary>
    public const string WorkerRole = "worker", ResearchWorkerRole = "research-worker";

    /// <summary>The role nst agent takes for a repository's consumer main in Orca: it stays up for that repository, takes every order the
    /// producer main hands it, splits each among consumer workers it opens in worktree tabs of their own, and reports each order's result
    /// up to the producer main.</summary>
    public const string ConsumerMainRole = "consumer-main";

    /// <summary>The argument with which the producer says, as it opens a consumer or a worker, that it only researches.</summary>
    public const string ResearchFlag = "--research";

    /// <summary>The chat tab's label: nst up opens it beside the session's first tab, running nst chat.</summary>
    public const string ChatTab = "chat";

    /// <summary>The longest tab label nst consumer takes.</summary>
    public const int LabelMax = 64;

    /// <summary>Opens the session of cwd and starts program, one argument per element, in its one tab, the producer's.</summary>
    /// <remarks>Returns once Herdr has queued the line; the session stays open. On any failure the session is closed.</remarks>
    public Opened Up(IReadOnlyList<string> program, string cwd)
    {
        var session = herdr.Open(cwd, SessionName(cwd));
        try
        {
            herdr.NameTab(session, ProducerTab);
            var opened = herdr.PaneFolder(session, session.Pane);
            if (!SameFolder(opened, cwd))
                throw new InvalidOperationException($"agents' session closed: the producer's shell stands in {opened}, not {cwd}; the shell's profile changes the folder");
            herdr.Run(session, session.Pane, Line(herdr.PaneShell(session, session.Pane), program, cwd));
            return new(session, session.Pane);
        }
        catch (Exception e) { if (herdr.Abandon(session, e) is { } left) throw left; throw; }
    }

    /// <summary>A consumer tab labeled label in the running session name, in folder, running program; returns its pane and the folder Herdr reports for it.</summary>
    /// <remarks>What can be refused is refused before the tab opens; a later failure closes the tab, so its label stays free.</remarks>
    public (string Pane, string Folder) Consumer(IReadOnlyList<string> program, string name, string folder, string label)
    {
        if (!Directory.Exists(folder)) throw new InvalidOperationException($"no consumer tab opened: {folder} is not a folder");
        NoControlCharacter(program);
        // The cap keeps the label, and with it the JSON reply, short.
        if (label.Length is 0 or > LabelMax || label.Any(char.IsControl) || label.StartsWith('-'))
            throw new InvalidOperationException($"no consumer tab opened: a tab label is 1 to {LabelMax} characters, holds no control character and does not start with a dash");
        // nst up takes the tab under this label for the producer's, even after the producer's own tab closed.
        if (label == ProducerTab)
            throw new InvalidOperationException($"no consumer tab opened: {ProducerTab} is the producer tab's label; give another name");
        if (label == ChatTab)
            throw new InvalidOperationException($"no consumer tab opened: {ChatTab} is the chat tab's label; give another name");
        var (session, tab, pane) = Held(name, () =>
        {
            if (!herdr.Running(name)) throw new InvalidOperationException($"no consumer tab opened: the agents' session {name} is not running; run nst up first");
            var tabs = herdr.Tabs(name);
            if (tabs.Count == 0) throw new InvalidOperationException($"no consumer tab opened: the agents' session {name} has no tab to open one beside; run nst up, which opens its producer tab");
            if (tabs.Any(t => t.Label == label)) throw new InvalidOperationException($"no consumer tab opened: the session already has a tab labeled {label}; give another name");
            var session = new Herdr.Session(name, "", "", tabs[0].Workspace);
            try { var (tab, pane) = herdr.NewTab(session, label, folder); return (session, tab, pane); }
            catch (Exception e) { throw Closed(session, label, null, e); }
        });
        return (pane, Start(session, label, tab, pane, program, folder));
    }

    /// <summary>Starts program in pane, the one pane of the tab labeled label that nst just opened, once its shell stands in folder; returns that folder.</summary>
    /// <remarks>On a failure the tab is closed, so its label stays free.</remarks>
    string Start(Herdr.Session session, string label, string tab, string pane, IReadOnlyList<string> program, string folder)
    {
        try
        {
            var opened = herdr.PaneFolder(session, pane);
            if (!SameFolder(opened, folder))
                throw new InvalidOperationException($"{label} tab closed: its shell stands in {opened}, not {folder}; the shell's profile changes the folder");
            herdr.Run(session, pane, Line(herdr.PaneShell(session, pane), program, folder));
            return opened;
        }
        catch (Exception e) { throw Closed(session, label, tab, e); }
    }

    /// <summary>Opens the producer's tab again in the running session name, whose tabs lack it, and starts program there in cwd.</summary>
    /// <remarks>The tab opens beside the session's first tab or, in a session with no tab left, in a workspace of its own; a failure closes it.</remarks>
    Opened Reopen(IReadOnlyList<string> program, string cwd, string name, IReadOnlyList<(string Tab, string Label, string Workspace)> tabs)
    {
        NoControlCharacter(program);
        Herdr.Session session;
        if (tabs.Count == 0)
        {
            session = herdr.Workspace(name, cwd);
            try { herdr.NameTab(session, ProducerTab); }
            catch (Exception e) { throw Closed(session, ProducerTab, session.Tab, e); }
        }
        else
        {
            var beside = new Herdr.Session(name, "", "", tabs[0].Workspace);
            try { var (tab, pane) = herdr.NewTab(beside, ProducerTab, cwd); session = beside with { Pane = pane, Tab = tab }; }
            catch (Exception e) { throw Closed(beside, ProducerTab, null, e); }
        }
        Start(session, ProducerTab, session.Tab, session.Pane, program, cwd);
        return new(session, session.Pane);
    }

    /// <summary>Opens the chat tab in the running session name, beside its first tab, in cwd, and starts program there, unless a tab
    /// already has its label; returns whether it opened one. With input, the tab splits: program above, input below.</summary>
    /// <remarks>A failure closes the tab, so the next nst up opens it again.</remarks>
    public bool Chat(IReadOnlyList<string> program, string name, string cwd, IReadOnlyList<string>? input = null) => Held(name, () =>
    {
        var tabs = herdr.Tabs(name);
        if (tabs.Count == 0 || tabs.Any(t => t.Label == ChatTab)) return false;
        var session = new Herdr.Session(name, "", "", tabs[0].Workspace);
        string tab, pane, below = "";
        try
        {
            (tab, pane) = herdr.NewTab(session, ChatTab, cwd);
            // With an input program the tab splits as the owner's window does: the conversation above, the input box below.
            if (input is not null) below = herdr.Split(session, pane, ChatShare, cwd);
        }
        catch (Exception e) { throw Closed(session, ChatTab, null, e); }
        Start(session, ChatTab, tab, pane, program, cwd);
        if (input is not null) Start(session, ChatTab, tab, below, input, cwd);
        return true;
    });

    /// <summary>The share of the chat tab's height the conversation takes when an input pane sits below it.</summary>
    public const double ChatShare = 0.8;

    /// <summary>The program that runs this nst with args: run as dotnet nst.dll, dotnet with that dll; otherwise this nst executable.</summary>
    public static IReadOnlyList<string> NstProgram(params string[] args)
    {
        var exe = Environment.ProcessPath!;
        return Path.GetFileNameWithoutExtension(exe) == "dotnet" ? [exe, typeof(AgentPanes).Assembly.Location, .. args] : [exe, .. args];
    }

    /// <summary>Closes the tab of a consumer call that failed with failure, found by its id or else by its label, and returns failure, naming how to close the tab when it did not close.</summary>
    /// <remarks>The tab and the close command come before the failure, which may quote a long argument, so a cap on an error's length never cuts them.</remarks>
    internal Exception Closed(Herdr.Session session, string label, string? tab, Exception failure)
    {
        try
        {
            foreach (var id in tab is not null ? [tab] : herdr.Tabs(session.Name).Where(t => t.Label == label).Select(t => t.Tab).ToList())
                herdr.CloseTab(session, id);
            return failure;
        }
        catch (InvalidOperationException e)
        {
            return new InvalidOperationException($"the tab labeled {label} may still be open: close it with {herdr.Exe} --session {session.Name} tab close <tab id> before trying again; it failed with: {failure.Message}; and did not close: {e.Message}", failure);
        }
    }

    /// <summary>Runs act while holding the machine-wide mutex of the session name, so two nst calls for one session never interleave.</summary>
    static T Held<T>(string name, Func<T> act)
    {
        // The Global prefix makes the name one per machine: unprefixed, it is one per Windows session or Linux login, so two logins would both hold it.
        using var one = new Mutex(false, @"Global\" + name);
        // A holder that died leaves the mutex abandoned, and the wait then owns it.
        try { one.WaitOne(); }
        catch (AbandonedMutexException) { }
        try { return act(); }
        finally { one.ReleaseMutex(); }
    }

    /// <summary>Whether two paths name the same folder, ignoring case where Windows does.</summary>
    static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The session name of a folder, the same on every run, so a later nst up in that folder finds the session.</summary>
    public static string SessionName(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (OperatingSystem.IsWindows()) full = full.ToLowerInvariant();
        return "nst-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..12];
    }

    /// <summary>The folder's session: the running one if there is one, its producer tab opened again when the owner closed it or when
    /// producing says it runs no nst agent, else one Up opens; Opened is null when it was running with its producer tab.</summary>
    /// <remarks>producing gets the session and the producer tab; without it, any producer tab counts as running the producer.</remarks>
    /// <remarks>Another nst up for the same folder on this machine waits until this one is done, so only one opens the session or its producer tab.</remarks>
    public (string Session, Opened? Opened) Reuse(IReadOnlyList<string> program, string cwd, Func<string, string, bool>? producing = null)
    {
        var name = SessionName(cwd);
        return Held<(string, Opened?)>(name, () =>
        {
            if (!herdr.Running(name)) return (name, Up(program, cwd));
            var tabs = herdr.Tabs(name);
            if (tabs.FirstOrDefault(t => t.Label == ProducerTab) is { Tab: { Length: > 0 } tab })
            {
                if (producing is null || producing(name, tab)) return (name, null);
                // The tab runs something other than nst agent, such as a plain engine started there by hand, so chat has no producer
                // to bind to: the tab is closed and opened again running nst agent, which resumes the recorded main or starts one.
                herdr.CloseTab(new(name, ""), tab);
                tabs = herdr.Tabs(name);
            }
            return (name, Reopen(program, cwd, name, tabs));
        });
    }

    /// <summary>Whether a program in tab of the running session name wrote an nst agent's session record, read by session.</summary>
    public bool RunsAgent(string name, string tab, Func<long, string?> session) => AgentIn(name, tab, session) is not null;

    /// <summary>The id of the nst agent session a program in tab of the running session name runs, read by session; null when none does.</summary>
    /// <remarks>On Windows Herdr lists only the shell or the engine in the foreground, so the programs below and above those are read too.</remarks>
    public string? AgentIn(string name, string tab, Func<long, string?> session)
    {
        var foreground = herdr.Panes(name).Where(p => p.Tab == tab).SelectMany(p => herdr.Foreground(name, p.Pane)).ToList();
        if (foreground.Select(session).FirstOrDefault(id => id is not null) is { } id) return id;
        return OperatingSystem.IsWindows() ? Around(foreground, session) : null;
    }

    /// <summary>The session id the first program below or above the foreground pids wrote, read from one snapshot of every process.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static string? Around(IReadOnlyList<long> foreground, Func<long, string?> session)
    {
        var snapshot = ShellChildren.Snapshot();
        return foreground.SelectMany(p => ShellChildren.Below(snapshot, p, ShellChildren.Born).Concat(ShellChildren.Above(snapshot, p, ShellChildren.Born)))
            .Select(session).FirstOrDefault(id => id is not null);
    }

    /// <summary>A consumer tab nst up stopped with its session, to open again: its label, its folder and the nst agent session it ran,
    /// or no session when it ran none.</summary>
    public sealed record Stopped(string Label, string Folder, string? Session);

    /// <summary>Stops the running session name, after reading each consumer tab's label, folder and nst agent session, which it returns
    /// so they can be opened again resuming those sessions.</summary>
    /// <remarks>The producer needs no reading: nst agent producer resumes the recorded main by itself.</remarks>
    public IReadOnlyList<Stopped> Stop(string name, Func<long, string?> session) => Held(name, () =>
    {
        var panes = herdr.Panes(name);
        var consumers = herdr.Tabs(name).Where(t => t.Label is not (ProducerTab or ChatTab) && panes.Any(p => p.Tab == t.Tab))
            .Select(t => new Stopped(t.Label, herdr.Cwd(name, panes.First(p => p.Tab == t.Tab).Pane), AgentIn(name, t.Tab, session)))
            .ToList();
        herdr.Close(new(name, ""));
        return (IReadOnlyList<Stopped>)consumers;
    });

    /// <summary>Refuses a program with a control character, which a terminal acts on instead of passing, whatever the shell.</summary>
    static void NoControlCharacter(IReadOnlyList<string> program)
    {
        for (var i = 0; i < program.Count; i++)
            if (program[i].Any(char.IsControl))
                throw new InvalidOperationException($"AgentProgram element {i} holds a control character (U+{(int)program[i].First(char.IsControl):X4}), which a terminal acts on instead of passing.");
    }

    /// <summary>The command line that, in shell, first moves to folder (when given) and then runs program with every argument arriving unchanged, or a refusal naming why it cannot.</summary>
    /// <remarks>A shell's location can differ from its process folder, as after a PowerShell profile's Set-Location, so the line moves there itself and starts nothing when the move fails.</remarks>
    public static string Line(string shell, IReadOnlyList<string> program, string? folder = null)
    {
        NoControlCharacter(program);
        if (folder is not null && (folder.Any(char.IsControl) || shell == "cmd" && (folder.Contains('"') || folder.Contains('%') || folder.Contains('!'))))
            throw new InvalidOperationException($"{shell} would not move to the folder unchanged: it holds a control character or, in cmd, a double quote, % or !: {folder}");
        for (var i = 0; i < program.Count; i++)
        {
            var a = program[i];
            // cmd expands ! too when delayed expansion is on, and nst cannot see whether it is.
            var changed = shell switch
            {
                "powershell" or "pwsh" => a.Length == 0 || a.Contains('"') || a.EndsWith('\\') || a == "--%",
                "cmd" => a.Contains('"') || a.Contains('%') || a.Contains('!') || a.EndsWith('\\'),
                _ => false,
            };
            if (changed)
                throw new InvalidOperationException($"{shell} would not pass AgentProgram element {i} unchanged: an empty element, a double quote, a trailing backslash, in PowerShell the stop-parsing token --% even quoted, or, in cmd, a % or !: ({a})");
            // A batch launcher, such as an npm shim, gets its arguments through cmd, which reads % ^ & | < > ! in them even when the shell quoted them.
            if (shell != "cmd" && a.IndexOfAny(BatchMangled) is var at and >= 0 && Batch(program[0], folder))
                throw new InvalidOperationException($"{shell} would not pass AgentProgram element {i} unchanged: cmd reads {a[at]} in the arguments of a batch file, and {program[0]} is one: ({a})");
        }
        // fish reads \\ and \' inside single quotes; the POSIX shells read nothing there but the closing quote.
        string Fish(string a) => "'" + a.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
        string Posix(string a) => "'" + a.Replace("'", "'\\''") + "'";
        // An nst agent session that restarts itself to give its memory back ends with AgentRestart.RestartCode, and the line runs it
        // again while it does, in the same terminal, so its tab and title stay; cmd has no loop on one line, so there it runs once.
        var code = AgentRestart.RestartCode;
        var loops = Loops(program);
        string Ps(string run) => loops ? $"do {{ {run} }} while ($LASTEXITCODE -eq {code})" : run;
        string Sh(string run) => loops ? $"while :; do {run}; [ $? -eq {code} ] || break; done" : run;
        string Fi(string run) => loops ? $"while true; {run}; test $status -eq {code}; or break; end" : run;
        var line = shell switch
        {
            "powershell" or "pwsh" => (folder is null ? "" : $"Set-Location -LiteralPath '{PowerShellQuoted(folder)}' -ErrorAction Stop; ")
                + Ps("& " + string.Join(' ', program.Select((a, i) => i > 0 ? PowerShellArgument(a) : "'" + PowerShellQuoted(a) + "'"))),
            "cmd" => (folder is null ? "" : $"cd /d \"{folder}\" && ") + string.Join(' ', program.Select(a => "\"" + a + "\"")),
            "fish" => (folder is null ? "" : $"cd {Fish(folder)} && ") + Fi(string.Join(' ', program.Select(Fish))),
            // Git Bash and MSYS2 rewrite path-like arguments such as --prefix=/opt for Windows programs unless told not to.
            // A plain program name stands unquoted, so the shell expands it as an alias, as PowerShell's & does quoted;
            // after the prefix's assignments it is never read as a reserved word such as if.
            "sh" or "bash" or "zsh" or "dash" or "ksh" or "mksh" or "ash" or "yash" =>
                (folder is null ? "" : $"cd -- {Posix(folder)} && ") + Sh(NoPathConversion
                + string.Join(' ', program.Select((a, i) => i == 0 && PlainName.IsMatch(a) ? a : Posix(a)))),
            _ => throw new InvalidOperationException($"nst does not know how {shell}, the pane's shell, quotes arguments, so it sends no AgentProgram."),
        };
        if (shell == "cmd" && line.Length > CmdLineMax)
            throw new InvalidOperationException($"cmd runs no line longer than {CmdLineMax} characters, and AgentProgram makes one of {line.Length}.");
        return line;
    }

    /// <summary>Whether program is this nst running an agent session, as NstProgram gives it, whose line loops on a restart.</summary>
    static bool Loops(IReadOnlyList<string> program)
    {
        if (program.Count < 2) return false;
        var name = Path.GetFileNameWithoutExtension(program[0]);
        var at = name.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? 2 : name.Equals("nst", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
        return at > 0 && program.Count > at + 1 && program[at] == "agent" && program[at + 1] != AgentRestart.RecallRole;
    }

    /// <summary>Whether program runs as a Windows batch file: named .cmd or .bat, or, without an extension, first found by PATHEXT as one, on PATH for a bare name or at its path, from folder when relative.</summary>
    static bool Batch(string program, string? folder)
    {
        static bool IsBatch(string ext) => ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) || ext.Equals(".bat", StringComparison.OrdinalIgnoreCase);
        if (Path.HasExtension(program)) return IsBatch(Path.GetExtension(program));
        if (!OperatingSystem.IsWindows()) return false;
        var exts = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<string> places = program.Contains('/') || program.Contains('\\')
            ? [Path.IsPathRooted(program) ? program : Path.Join(folder ?? Environment.CurrentDirectory, program)]
            : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(dir => Path.Join(dir.Trim('"'), program));
        foreach (var place in places)
            foreach (var ext in exts)
                if (File.Exists(place + ext)) return IsBatch(ext);
        return false;
    }

    /// <summary>The characters cmd expands, escapes or splits on in a batch file's arguments that came in without its own quotes.</summary>
    static readonly char[] BatchMangled = ['%', '^', '&', '|', '<', '>', '!'];

    /// <summary>The longest line cmd runs.</summary>
    const int CmdLineMax = 8191;

    /// <summary>The settings that stop Git Bash and MSYS2 rewriting arguments, as a POSIX prefix to one command.</summary>
    public const string NoPathConversion = "MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' ";

    /// <summary>The single quotes PowerShell reads: the ASCII one and U+2018 to U+201B.</summary>
    static readonly char[] PowerShellQuotes = ['\'', '‘', '’', '‚', '‛'];

    /// <summary>A parameter such as -Verbose, --help or -Mode:fast: PowerShell binds it to a script's parameter only when its
    /// name stands unquoted. PowerShell reads an en, em or horizontal-bar dash as a dash and any letter as part of a name.</summary>
    static readonly System.Text.RegularExpressions.Regex Parameter =
        new(@"^(?<name>[-–—―]{1,2}\p{L}[\p{L}\p{Nd}_-]*)(?::(?<value>.*))?$", System.Text.RegularExpressions.RegexOptions.Singleline);

    /// <summary>One argument of a PowerShell line: a parameter's name unquoted, with its value after the colon quoted, and anything else quoted whole.</summary>
    /// <remarks>A program that is no PowerShell command gets -Mode:'fast mode' as the one argument -Mode:fast mode, as it gets '-Mode:fast mode'.</remarks>
    static string PowerShellArgument(string a)
    {
        var m = Parameter.Match(a);
        if (!m.Success) return "'" + PowerShellQuoted(a) + "'";
        var name = m.Groups["name"].Value;
        return m.Groups["value"].Success ? $"{name}:'{PowerShellQuoted(m.Groups["value"].Value)}'" : name;
    }

    /// <summary>A program name a POSIX shell reads as itself unquoted: no character it expands, splits on or reads as an option.</summary>
    static readonly System.Text.RegularExpressions.Regex PlainName = new(@"^[A-Za-z0-9_./+][A-Za-z0-9_./+-]*$");

    /// <summary>An argument for inside PowerShell single quotes, each of its single quotes doubled.</summary>
    static string PowerShellQuoted(string a) =>
        string.Concat(a.Select(c => PowerShellQuotes.Contains(c) ? new string(c, 2) : c.ToString()));

    /// <summary>Whether nst runs in a terminal it can hand to Herdr to attach.</summary>
    static bool InTerminal => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    /// <summary>The owner's home repository, the one folder every agent starts in and reaches other projects from: the machine
    /// file's Home, else cwd.</summary>
    public static string Home(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string cwd)
    {
        if (!machine.TryGetValue(MachineSetup.HomeKey, out var folder)) return cwd;
        if (folder.Count != 1) throw new InvalidOperationException($"Home in this machine's file holds {folder.Count} paths; it takes one, the home repository agents start in.");
        if (!folder[0].StartsWith('~') && !Path.IsPathFullyQualified(folder[0]))
            throw new InvalidOperationException($"Home {folder[0]} in this machine's file is relative; give the full path, since nst runs from any folder.");
        var full = Settings.Full(folder[0]);
        return Directory.Exists(full) ? full : throw new InvalidOperationException($"Home {full} in this machine's file is not a folder.");
    }

    /// <summary>The machine file's AgentProgram, or null after saying it is missing.</summary>
    static IReadOnlyList<string>? AgentProgram(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, TextWriter output)
    {
        if (machine.TryGetValue("AgentProgram", out var program) && program.Count > 0) return program;
        output.WriteLine(NoAgentProgram);
        return null;
    }

    static string NoAgentProgram => $"nst needs AgentProgram, the agent program and its arguments, in this machine's file ({Settings.Value("MachineFile")}).";

    /// <summary>The program every agent tab runs: nst agent, nst being the harness that owns the loop and the only tools, and
    /// AgentProgram its engine with no tool of its own.</summary>
    /// <remarks>Without AgentProgram it refuses with an InvalidOperationException, since the session would have no engine. A research
    /// consumer runs nst agent research, which picks SonnetProgram itself, so the tab line says the kind and never the model.</remarks>
    public static IReadOnlyList<string> AgentLaunch(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, bool consumer = false, bool research = false)
    {
        if (MachineSetup.Engine(machine, sonnet: false) is null) throw new InvalidOperationException(NoAgentProgram);
        // A consumer's turn ends only once its answer reached the producer's input.
        var role = research ? ResearchRole : consumer ? ConsumerTab : ProducerTab;
        // A consumer runs the installed nst, not the one that opens its tab, so it holds the actions of the last install even when
        // the chat window running the handoff started before it; with none installed, it runs this nst.
        return (consumer || research) && NstInstall.Installed() is { } installed ? [installed, "agent", role] : NstProgram("agent", role);
    }

    /// <summary>Whether a research argument says research: true for ResearchFlag, false when left out; any other text is refused.</summary>
    public static bool Researches(string research) => research switch
    {
        "" => false,
        ResearchFlag => true,
        _ => throw new InvalidOperationException($"research is {ResearchFlag} when the work only researches, or left out; not {research}"),
    };

    [NstAction("up", "open the agents' nst session in Herdr with the producer agent's tab and the chat tab, in the machine file's Home or else this folder, or find it running, and attach", 8)]
    public static int Launch(TextWriter output)
    {
        // On a first run the machine file gets what nst knows, and the owner the lines for what only he knows.
        var file = Settings.Full(Settings.Value("MachineFile"));
        using var setup = new StringWriter();
        if (!MachineSetup.Complete(file, setup)) { output.Write(setup.ToString()); return 1; }
        // Without a terminal the reply stays one JSON line, so what was written goes into it.
        var wrote = setup.ToString().Trim();
        var machine = Settings.Machine();
        if (AgentProgram(machine, output) is null) return 1;
        var program = AgentLaunch(machine);
        var herdr = Herdr.Pinned();
        var folder = Home(machine, Environment.CurrentDirectory);
        var panes = new AgentPanes(herdr);
        var stamp = MachineSetup.StampOf(file, SessionName(folder));
        var running = herdr.Running(SessionName(folder));
        var files = AgentFiles.Of(machine);
        // Each pane read the machine file when it started, so a session started with another one is stopped here and opened again
        // below, the producer resuming the recorded main and each consumer its own session, so no line is lost and no hand is asked.
        var restarted = running && MachineSetup.Older(file, stamp);
        var stopped = restarted ? panes.Stop(SessionName(folder), files.Session) : [];
        if (!running || restarted) MachineSetup.Record(file, stamp);
        // A producer tab that runs no nst agent, such as a plain engine started by hand, is replaced by the recorded main.
        var (name, opened) = panes.Reuse(program, folder, (session, tab) => panes.RunsAgent(session, tab, files.Session));
        var reopened = new List<string>();
        foreach (var tab in stopped)
        {
            if (tab.Session is null) { reopened.Add($"nst: the {tab.Label} tab ran no nst agent, so it was not opened again"); continue; }
            // A consumer of a research order comes back on the engine it had.
            try { panes.Consumer(NstProgram("agent", Handoff.Role(OrderJournal.Of(name), tab.Session), tab.Session), name, tab.Folder, tab.Label); }
            catch (InvalidOperationException e) { reopened.Add($"nst: the {tab.Label} tab was not opened again: {e.Message}"); }
        }
        // With no chat tab, no handoff runs: an order left from before this nst up waits for the producer to look at it, unless its
        // consumer tab still runs, instead of being handed out again by the handoff the new chat tab starts.
        var left = herdr.Tabs(name).Any(t => t.Label == ChatTab) ? []
            : Handoff.Leave(new OrderJournal(OrderJournal.Of(name)), label => herdr.Tabs(name).Any(t => t.Label == label));
        panes.Chat(NstProgram("chat"), name, folder, NstProgram("chat-input"));
        // Without a terminal to attach, the caller gets the session and the line that attaches to it.
        if (InTerminal)
        {
            if (wrote.Length > 0) output.WriteLine(wrote);
            if (restarted) output.WriteLine($"nst: the agents' session was started with another machine file, so nst started it again: the producer{string.Concat(stopped.Where(t => t.Session is not null).Select(t => ", " + t.Label))}, each resuming its earlier session");
            foreach (var line in reopened) output.WriteLine(line);
            if (left.Count > 0) output.WriteLine($"nst: orders {string.Join(", ", left)} were left from before this nst up; they wait for the producer, which lists them with orders-left");
            output.Flush();
            return herdr.Attach(name);
        }
        var reply = new JsonObject
        {
            ["session"] = name,
            ["opened"] = opened is not null,
            ["attach"] = new JsonArray(herdr.Exe, "session", "attach", name),
        };
        if (wrote.Length > 0) reply["wrote"] = wrote;
        if (restarted) reply["restarted"] = new JsonArray([.. stopped.Select(t => (JsonNode)t.Label).Prepend(ProducerTab)]);
        if (reopened.Count > 0) reply["notReopened"] = new JsonArray([.. reopened.Select(l => (JsonNode)l)]);
        if (left.Count > 0) reply["left"] = new JsonArray([.. left.Select(id => (JsonNode)id)]);
        Reply.Write(output, reply);
        return 0;
    }

    [NstAction("consumer", "open a consumer agent tab in the running agents' session, in folder, labeled name, running nst agent, and print the tab, its pane and its folder as JSON; research, as --research, when the consumer only researches, so it runs SonnetProgram", 3)]
    public static int OpenConsumer(TextWriter output, string folder, string name = ConsumerTab, string research = "")
    {
        var machine = Settings.Machine();
        if (AgentProgram(machine, output) is null) return 1;
        var program = AgentLaunch(machine, consumer: true, research: Researches(research));
        var session = SessionName(Home(machine, Environment.CurrentDirectory));
        var (pane, opened) = new AgentPanes(Herdr.Pinned()).Consumer(program, session, Path.GetFullPath(folder), name);
        Reply.Write(output, new JsonObject { ["session"] = session, ["tab"] = name, ["pane"] = pane, ["folder"] = opened });
        return 0;
    }
}
