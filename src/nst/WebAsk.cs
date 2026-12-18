using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;

namespace Nst;

/// <summary>web-ask: a question on the web (챗검). By default it is left to skim's codex relay (챗검 중계, relay.ps1), which nst starts
/// when it does not run, as he decided on 2026-12-19: a 챗검 goes through skim to codex unless he says otherwise. Only a call that
/// says brave goes to ChatGPT through the local chrome-macro bridge, chrome-macro.exe, whose chatgpt ask runs it in a
/// chatgpt.com tab of the owner's Brave through the chrome-macro extension; nst calls the bridge as an outside program, as it calls gh
/// or orca. The answer comes back as a file, and its full path to the session that asked, as tell sends a result document.</summary>
/// <remarks>chrome-macro chatgpt ask &lt;questionFile&gt; &lt;answerFile&gt; waits for an idle chatgpt.com tab, up to 30 minutes, then
/// writes the answer file, its .html and a PDF and ends; on failure it writes a .fail.txt beside the answer instead. A second run
/// hands its commands to the chrome-macro that holds 127.0.0.1:47613. The ask runs detached; a detached nst waits for its files.
/// The bridge takes no model or thinking level: its ask message carries only the question and its attachments, and the extension's
/// chatgpt content script (extension/modes/chatgpt/content.js of each build) picks the model radio and the thinking step itself,
/// GPT-6.2 Sol at High, refusing to send when it cannot, so nst passes none.</remarks>
public static class WebAsk
{
    /// <summary>The first argument that makes an nst process the waiter of one web-ask instead of an action call.</summary>
    public const string WaitFlag = "--web-ask-wait";

    /// <summary>The bridge program's file name, as its builds name it.</summary>
    const string Exe = "chrome-macro.exe";

    /// <summary>How often the waiter looks at the answer file.</summary>
    static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);

    /// <summary>What Asker calls the producer of the agents' session.</summary>
    const string Producer = "the producer";

    /// <summary>The Orca tab title the 챗검 relay runs under, as skim set it up.</summary>
    internal const string RelayTab = "챗검 중계";

    /// <summary>The relay's script file name, as its powershell's command line names it.</summary>
    internal const string RelayScript = "relay.ps1";

    /// <summary>The machine file's key for the folder the 챗검 relay watches.</summary>
    internal const string RelayFolderKey = "WebAskRelayFolder";

    /// <summary>The folder relay.ps1 watches, its $dir, when the machine file names none.</summary>
    internal const string RelayFolderDefault = @"C:\Users\robor\Documents\GitHub\DJ\tmp\to_chatgpt";

    /// <summary>The start of a question's name the relay asks, as relay.ps1 matches it: MMdd_HHmm_.</summary>
    static readonly System.Text.RegularExpressions.Regex RelayName = new(@"^\d{4}_\d{4}_");

    /// <summary>Whether the 챗검 relay runs; a field, so a check can put a stand-in in its place.</summary>
    internal static Func<bool> RelayRunning = () => OperatingSystem.IsWindows() && RelayLive();

    /// <summary>Starts the 챗검 relay that watches the folder given, and returns null, or why it could not; a field, so a check can
    /// put a stand-in in its place and no real tab opens.</summary>
    internal static Func<string, string?> RelayStart = folder => OperatingSystem.IsWindows() ? RelayOpen(folder) : "the relay runs in an Orca tab on Windows only";

    /// <summary>The word that, as web-ask's third input, takes the chrome-macro (Brave) path; without it a question goes to the
    /// codex relay, as he decided on 2026-12-19: a 챗검 goes through skim to codex unless he says otherwise.</summary>
    internal const string BraveWord = "brave";

    /// <summary>The mutex one web-ask holds while it looks for the relay and starts it, so two calls never start two relays.</summary>
    const string RelayGate = @"Local\nst-web-ask-relay";

    /// <summary>How long a web-ask waits for another one's look and start before it goes on by itself.</summary>
    static readonly TimeSpan RelayGateWait = TimeSpan.FromSeconds(60);

    [NstAction("web-ask", "ask a question on the web (챗검) and get its answer as a file, so a fact on the web is checked instead of dropped or filled with could not check; it goes to skim's codex relay (챗검 중계) unless the call says brave, since a 챗검 goes to the codex relay unless 현호님 says otherwise: question is the question file, a full path, C:/Users/robor/Documents/GitHub/DJ/tmp/to_chatgpt/MMdd_HHmm_검색 <title>.md; answer is the answer file beside it, <question>_답.md, whose folder exists and which is not there yet, nor a .fail.txt of it; brave is left out, or given as brave only when 현호님 said to ask through Brave; without it the question must lie in the folder the relay watches, the machine file's WebAskRelayFolder, else C:/Users/robor/Documents/GitHub/DJ/tmp/to_chatgpt, named as the relay asks, MMdd_HHmm_ at its start, ending in .md and not in _답.md, with the answer named <question>_답.md beside it, and any other is refused in one line naming the folder and the names to fix it to, nothing sent and chrome-macro never called; when the relay runs, an Orca tab titled 챗검 중계 or a powershell whose command line names relay.ps1, the question is left to it, and when it does not run nst starts it first, that folder's relay.ps1 in a new Orca tab titled 챗검 중계, one web-ask at a time so no two start it, and then leaves the question to it, or, when it cannot start it, sends nothing and fails in one line saying why; the relay asks through codex with GPT-6.2 Sol, High, the line says 챗검 중계가 GPT-6.2 Sol High로 묻는다, and a detached nst hands the answer's path on, once it is written and stops growing, to the consumer tab that asked, while the producer, whom the relay tells itself, is not told again; with brave the question goes to ChatGPT through the local chrome-macro bridge's chatgpt ask instead, which runs it in a chatgpt.com tab of the owner's Brave: nst finds chrome-macro.exe as the machine file's ChromeMacroProgram, else the one running, else the newest <build>\\bridge\\chrome-macro.exe under ChromeMacroBuilds, starts its chatgpt ask with the two files, detached and hidden, giving no model or thinking level, since chrome-macro takes none and its extension picks them itself before it sends, GPT-6.2 Sol at High and never Extra High in its builds since 2026-12-18, writing the .fail.txt and sending nothing when it cannot set them, so a model or level to change is changed in chrome-macro, not in nst, and returns at once with one line saying where the answer will be; once the answer file is written and stops growing, a detached nst sends its full path, as tell does, to the session that asked, the producer or the consumer tab it came from, as one line in its input; when chrome-macro writes a .fail.txt beside it instead, that line names the .fail.txt and says the ask failed; and when the ask ends with neither, or none comes within WebAskWaitMs, the line says no answer came; and with brave a question the running relay would ask too, one in its folder under its naming, is refused, so it is asked once; refused in one line when the question file or the answer file's folder is missing, when brave is any other word, or when with brave no chrome-macro.exe is found, naming the places tried", 3)]
    public static int Run(TextWriter output, string question, string answer, string brave = "")
    {
        string asked, answered;
        try { (asked, answered) = (Path.GetFullPath(question.Trim()), Path.GetFullPath(answer.Trim())); }
        catch (ArgumentException) { output.WriteLine($"nst: web-ask takes a question file and an answer file, two paths: {ChatWindow.Line(question)} | {ChatWindow.Line(answer)}"); return 1; }
        if (!File.Exists(asked)) { output.WriteLine($"nst: no question file {asked}"); return 1; }
        var folder = Path.GetDirectoryName(answered);
        if (folder is null || !Directory.Exists(folder)) { output.WriteLine($"nst: the answer file's folder {folder} does not exist"); return 1; }
        if (File.Exists(answered)) { output.WriteLine($"nst: the answer file {answered} is there already, so a new answer could not be told from it; name a new one"); return 1; }
        if (Fails(answered).FirstOrDefault(File.Exists) is { } stale) { output.WriteLine($"nst: the failure file {stale} of an earlier ask is there already, so a new failure could not be told from it; name a new answer file"); return 1; }
        if (!OperatingSystem.IsWindows()) { output.WriteLine("nst: web-ask leaves a question to the 챗검 relay in an Orca tab, or with brave runs the Windows chrome-macro bridge, chrome-macro.exe, so it runs on Windows only"); return 1; }
        (bool Brave, bool Started, string? Refused) routed;
        using (var gate = new Mutex(false, RelayGate))
        {
            bool held;
            try { held = gate.WaitOne(RelayGateWait); }
            catch (AbandonedMutexException) { held = true; }
            try { routed = Route(asked, answered, brave, RelayFolder(), RelayRunning, RelayStart); }
            finally { if (held) gate.ReleaseMutex(); }
        }
        if (routed.Refused is { } refused) { output.WriteLine(refused); return 1; }
        if (!routed.Brave) return Relay(output, asked, answered, routed.Started);
        var (program, tried) = Program();
        if (program is null) { output.WriteLine($"nst: no chrome-macro.exe found: tried {tried}"); return 1; }
        string[] words = ["chatgpt", "ask", asked, answered];
        var command = Quoted(program) + " " + string.Join(' ', words.Select(Quoted));
        int pid;
        try
        {
            using var started = Process.Start(Detached(program, words, Path.GetDirectoryName(program)!));
            if (started is null) { output.WriteLine($"nst: chrome-macro did not start: {command}"); return 1; }
            pid = started.Id;
        }
        catch (System.ComponentModel.Win32Exception e) { output.WriteLine($"nst: chrome-macro did not start ({e.Message}): {command}"); return 1; }
        var asker = Asker();
        var told = "";
        if (asker is { } who)
            try
            {
                using var waiter = Process.Start(Detached(Environment.ProcessPath!, [WaitFlag, answered, who.Inbox, pid.ToString(System.Globalization.CultureInfo.InvariantCulture)], Environment.CurrentDirectory));
                told = waiter is null ? "; the nst that waits for it did not start, so read the answer file yourself" : $"; its full path comes to {who.Name} as a line once it is written, or its .fail.txt's when the ask fails";
            }
            catch (System.ComponentModel.Win32Exception e) { told = $"; the nst that waits for it did not start ({e.Message}), so read the answer file yourself"; }
        else told = "; no nst agent session runs above this call, so no one is told of it: read the answer file yourself";
        output.WriteLine($"web-ask: the question {asked} went to ChatGPT through {command}; the answer will be {answered}{told}");
        return 0;
    }

    /// <summary>The waiter of one web-ask, in the detached nst process web-ask starts: args are the wait flag, the answer file, the
    /// inbox of the session that asked and the pid of the chrome-macro ask; once the answer file, or a .fail.txt of it, is written and
    /// has not changed for WebAskSettleMs, its full path goes into that inbox, as tell sends a result document, the failure's with a
    /// line saying the ask failed; when the ask has ended with neither, or past WebAskWaitMs, a line that no answer came.</summary>
    public static int Background(string[] args)
    {
        if (args.Length < 3) return 1;
        var (answer, inbox) = (args[1], args[2]);
        int? pid = args.Length > 3 && int.TryParse(args[3], out var n) ? n : null;
        var limit = TimeSpan.FromMilliseconds(Settings.Positive("WebAskWaitMs"));
        var settle = TimeSpan.FromMilliseconds(Settings.Positive("WebAskSettleMs"));
        var until = DateTime.UtcNow + limit;
        var watched = new[] { answer }.Concat(Fails(answer)).ToArray();
        var last = new (long, DateTime)?[watched.Length];
        var since = new DateTime[watched.Length];
        DateTime? ended = null;
        while (DateTime.UtcNow < until)
        {
            for (var i = 0; i < watched.Length; i++)
            {
                var now = Stamp(watched[i]);
                if (now is null) last[i] = null;
                else if (now != last[i]) (last[i], since[i]) = (now, DateTime.UtcNow);
                else if (DateTime.UtcNow - since[i] >= settle)
                    return Told(inbox, i == 0 ? answer : $"nst: web-ask: the ask failed; chrome-macro wrote why in {watched[i]}") && i == 0 ? 0 : 1;
            }
            if (ended is null && pid is { } id && !Running(id)) ended = DateTime.UtcNow;
            if (ended is { } at && DateTime.UtcNow - at >= settle + settle && last.All(s => s is null))
            {
                Told(inbox, $"nst: web-ask: the chrome-macro ask ended with no answer in {answer} and no .fail.txt beside it; ask again");
                return 1;
            }
            Thread.Sleep(Poll);
        }
        Told(inbox, $"nst: web-ask: no answer was written to {answer} within {limit.TotalMinutes:0} minutes; look at the chatgpt tab in Brave, or ask again");
        return 1;
    }

    /// <summary>The folder the 챗검 relay watches: the machine file's WebAskRelayFolder when set, else relay.ps1's own $dir.</summary>
    internal static string RelayFolder() =>
        Settings.Machine().TryGetValue(RelayFolderKey, out var given) && given.FirstOrDefault(p => p.Trim().Length > 0) is { } set ? Settings.Full(set.Trim()) : RelayFolderDefault;

    /// <summary>Which way a web-ask goes, sending nothing itself: to the codex relay unless brave says brave. Without brave, a
    /// question the relay does not ask, by RelayUnfit, is refused; else it is left to the relay when running says it runs, and when
    /// it does not start is called with folder, the question left to the relay it started (Started) or the call refused with why it
    /// could not start. With brave it goes to chrome-macro (Brave), refused only when the running relay would ask it too. Refused is
    /// the one line to print, null when the call goes on; running and start are asked only when the rest holds.</summary>
    internal static (bool Brave, bool Started, string? Refused) Route(string asked, string answered, string brave, string folder, Func<bool> running, Func<string, string?> start)
    {
        var word = brave.Trim().TrimStart('-');
        var byBrave = word.Equals(BraveWord, StringComparison.OrdinalIgnoreCase);
        if (brave.Trim().Length > 0 && !byBrave)
            return (false, false, $"nst: web-ask sent nothing: its third input is {BraveWord} or nothing, not {ChatWindow.Line(brave.Trim())}; leave it out for the codex relay ({RelayTab}), and give {BraveWord} only when 현호님 said to ask through Brave");
        if (byBrave)
            return RelayOwn(asked, folder) && running()
                ? (false, false, $"nst: web-ask sent nothing: with {BraveWord} the question {asked} would be asked twice, since the running 챗검 relay asks every {RelayNameForm} question in {folder} itself; leave {BraveWord} out, or keep a question for Brave outside {folder}")
                : (true, false, null);
        if (RelayUnfit(asked, answered, folder) is { } unfit) return (false, false, unfit);
        if (running()) return (false, false, null);
        return start(folder) is { } why
            ? (false, false, $"nst: web-ask sent nothing: the 챗검 relay ({RelayTab}, {RelayScript}) does not run and nst could not start it: {ChatWindow.Line(why)}; chrome-macro is not called without {BraveWord}")
            : (false, true, null);
    }

    /// <summary>How the relay's question names are told in a line.</summary>
    const string RelayNameForm = "MMdd_HHmm_<title>.md";

    /// <summary>Whether the relay asks this question itself once it runs: it lies in folder, the one the relay watches, and its name
    /// starts as MMdd_HHmm_, ends in .md and not in _답.md, as relay.ps1 picks its questions.</summary>
    internal static bool RelayOwn(string asked, string folder)
    {
        static string Bare(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');
        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(asked)) is not { } at || !string.Equals(Bare(at), Bare(folder), StringComparison.OrdinalIgnoreCase)) return false;
            var name = Path.GetFileName(asked);
            return RelayName.IsMatch(name) && name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("_답.md", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>Null when the relay asks this question and writes this answer, else the one line that refuses it, naming the folder
    /// and the question and answer names to fix it to: the question is the relay's own, by RelayOwn, and the answer is the file the
    /// relay writes for it, the question's name with _답.md in place of .md, beside it.</summary>
    internal static string? RelayUnfit(string asked, string answered, string folder)
    {
        string stem;
        try { stem = Path.GetFileNameWithoutExtension(asked); }
        catch (ArgumentException) { stem = ""; }
        if (stem.EndsWith("_답", StringComparison.Ordinal)) stem = stem[..^2];
        if (!RelayName.IsMatch(stem)) stem = DateTime.Now.ToString("MMdd_HHmm", System.Globalization.CultureInfo.InvariantCulture) + "_" + (stem.Length > 0 ? stem : "검색 <title>");
        var (fixedQuestion, fixedAnswer) = (Path.Combine(folder, stem + ".md"), Path.Combine(folder, stem + "_답.md"));
        if (RelayOwn(asked, folder))
        {
            try { if (string.Equals(Path.GetFullPath(answered), Path.GetFullPath(fixedAnswer), StringComparison.OrdinalIgnoreCase)) return null; }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
            return $"nst: web-ask sent nothing: the codex relay ({RelayTab}) writes the answer of {asked} to {fixedAnswer}, not to {answered}; name the answer {fixedAnswer}";
        }
        return $"nst: web-ask sent nothing: without {BraveWord} a question goes to the codex relay ({RelayTab}), which asks only a question in {folder} named {RelayNameForm}, not ending in _답.md, and {asked} is not one; name the question {fixedQuestion} and the answer {fixedAnswer}, and give {BraveWord} as the third input only when 현호님 said to ask through Brave";
    }

    /// <summary>Starts the 챗검 relay: folder's relay.ps1 in a new Orca tab titled 챗검 중계, in the Orca workspace folder stands in;
    /// null once Orca named the tab's terminal, else why none started. The caller looked first that none runs.</summary>
    [SupportedOSPlatform("windows")]
    static string? RelayOpen(string folder)
    {
        var script = Path.Combine(folder, RelayScript);
        if (!File.Exists(script)) return $"no {script}";
        try
        {
            var orca = OrcaCli.Of(Settings.Machine());
            var place = OrcaPlaces.Of(orca, folder);
            var made = orca.Call("terminal", "create", "--worktree", "path:" + OrcaPlaces.Slash(place), "--title", RelayTab, "--command", $"& '{script.Replace("'", "''")}'", "--shell", "powershell.exe");
            var handle = made["terminal"] is System.Text.Json.Nodes.JsonObject t ? OrcaCli.Text(t, "handle") : "";
            if (handle.Length == 0) return $"orca terminal create named no terminal for the {RelayTab} tab";
            try { orca.Call("terminal", "rename", "--terminal", handle, "--title", RelayTab); }
            catch (InvalidOperationException) { }
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { return e.Message; }
    }

    /// <summary>Hands the question to the 챗검 relay, which asks it itself, started says nst started it just now: chrome-macro is not called; the waiter hands the answer's
    /// path on to a consumer tab that asked, and to the producer not, since the relay tells the producer itself.</summary>
    [SupportedOSPlatform("windows")]
    static int Relay(TextWriter output, string asked, string answered, bool started)
    {
        string told;
        var asker = Asker();
        if (asker is { Name: Producer }) told = "; the relay tells the producer of it itself, with nst tell, so nst hands it on no second time";
        else if (asker is { } who)
            try
            {
                using var waiter = Process.Start(Detached(Environment.ProcessPath!, [WaitFlag, answered, who.Inbox], Environment.CurrentDirectory));
                told = waiter is null ? "; the nst that waits for it did not start, so read the answer file yourself" : $"; its full path comes to {who.Name} as a line once it is written and stops growing";
            }
            catch (System.ComponentModel.Win32Exception e) { told = $"; the nst that waits for it did not start ({e.Message}), so read the answer file yourself"; }
        else told = "; no nst agent session runs above this call, so nst tells no one of it: the relay tells the producer, or read the answer file yourself";
        output.WriteLine($"web-ask: 챗검 중계가 GPT-6.2 Sol High로 묻는다: the 챗검 relay ({RelayTab}, {RelayScript}){(started ? ", which did not run and nst started just now in a new Orca tab," : "")} watches {Path.GetDirectoryName(asked)} and asks {asked} through codex itself, so chrome-macro is not called and the question is asked once; the answer will be {answered}{told}");
        return 0;
    }

    /// <summary>Whether the 챗검 relay runs: a powershell or pwsh whose command line names relay.ps1, else an Orca terminal titled
    /// 챗검 중계; either alone is enough.</summary>
    [SupportedOSPlatform("windows")]
    static bool RelayLive()
    {
        foreach (var name in new[] { "powershell", "pwsh" })
            foreach (var p in Process.GetProcessesByName(name))
                using (p)
                    if (UnityActions.CommandLine(p.Id).Contains(RelayScript, StringComparison.OrdinalIgnoreCase)) return true;
        try { return OrcaCli.Items(OrcaCli.Of(Settings.Machine()).Call("terminal", "list"), "terminals").Any(t => OrcaCli.Text(t, "title") == RelayTab); }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>The files chrome-macro may write beside an answer file when its ask fails: the answer's name with .fail.txt after
    /// it, and in place of its extension.</summary>
    static string[] Fails(string answer) => new[] { answer + ".fail.txt", Path.ChangeExtension(answer, ".fail.txt") }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Whether process id still runs.</summary>
    static bool Running(int id)
    {
        try { using var p = Process.GetProcessById(id); return !p.HasExited; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>The answer file's length and last write while it holds any text, else null.</summary>
    static (long, DateTime)? Stamp(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists && info.Length > 0 ? (info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Puts line into inbox, as one file the session takes as a line of its input.</summary>
    static bool Told(string inbox, string line)
    {
        try { OrcaSeat.Drop(inbox, line); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The inbox of the session that asked and what it is called: the producer's when the asking nst agent is the producer
    /// that holds the session's Orca seat, where tell reaches the producer, else that agent session's own inbox, which a consumer
    /// tab reads; null when no nst agent session runs above this process.</summary>
    [SupportedOSPlatform("windows")]
    static (string Inbox, string Name)? Asker()
    {
        try
        {
            var machine = Settings.Machine();
            var files = AgentFiles.Of(machine);
            var snapshot = ShellChildren.Snapshot();
            foreach (var pid in ShellChildren.Above(snapshot, Environment.ProcessId, ShellChildren.Born))
            {
                if (files.Session(pid) is not { } id) continue;
                var session = AgentPanes.SessionName(AgentPanes.Home(machine, Environment.CurrentDirectory));
                if (OrcaSeat.Live(session) is { } seat && seat.Pid == pid) return (OrcaSeat.Inbox(session), Producer);
                return (OrcaSeat.Inbox(files, id), $"the agent session {id} that asked");
            }
        }
        catch (InvalidOperationException) { }
        return null;
    }

    /// <summary>The chrome-macro.exe to run and the places tried: the machine file's ChromeMacroProgram when set, else the program of
    /// a chrome-macro.exe that runs, which holds the extension's link, else the newest &lt;build&gt;\bridge\chrome-macro.exe under
    /// ChromeMacroBuilds. Program is null when none is found.</summary>
    static (string? Program, string Tried) Program()
    {
        var tried = new List<string>();
        if (Settings.Machine().TryGetValue("ChromeMacroProgram", out var named) && named.FirstOrDefault(p => p.Trim().Length > 0) is { } set)
        {
            var path = Settings.Full(set.Trim());
            if (File.Exists(path)) return (path, "");
            tried.Add($"the machine file's ChromeMacroProgram {path}, which is not there");
        }
        else tried.Add("the machine file's ChromeMacroProgram, not set");
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe)))
            using (p)
                try { if (p.MainModule?.FileName is { } running && File.Exists(running)) return (running, ""); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        tried.Add($"a running {Exe}, none");
        var root = Settings.Full(Settings.Value("ChromeMacroBuilds"));
        var newest = Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Select(d => Path.Combine(d, "bridge", Exe)).Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        if (newest is not null) return (newest, "");
        tried.Add($@"{root}\*\bridge\{Exe}, none");
        return (null, string.Join("; ", tried));
    }

    /// <summary>program run with words, hidden, through the shell, so it holds none of this process's handles and the call that
    /// started it ends at once, its output pipes closing with this process.</summary>
    static ProcessStartInfo Detached(string program, IEnumerable<string> words, string folder) =>
        new(program, string.Join(' ', words.Select(Quoted))) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true, WorkingDirectory = folder };

    /// <summary>arg as one argument of a Windows command line: quoted when it holds a space or a quote, its backslashes doubled
    /// before a quote so they stay as written.</summary>
    static string Quoted(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"']) < 0) return arg;
        var text = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            text.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return text.Append('\\', slashes * 2).Append('"').ToString();
    }
}
