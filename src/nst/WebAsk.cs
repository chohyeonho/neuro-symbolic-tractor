using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;

namespace Nst;

/// <summary>web-ask: a question to ChatGPT through the local chrome-macro bridge, chrome-macro.exe, whose chatgpt ask runs it in a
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

    [NstAction("web-ask", "ask ChatGPT a question through the local chrome-macro bridge's chatgpt ask, which runs it in a chatgpt.com tab of the owner's Brave, and get its answer as a file, so a fact on the web is checked instead of dropped or filled with could not check: question is the question file, a full path, such as C:/Users/robor/Documents/GitHub/DJ/tmp/to_chatgpt/MMdd_HHmm_검색 <title>.md; answer is the answer file beside it, ending in _답.md, whose folder exists and which is not there yet, nor a .fail.txt of it; nst finds chrome-macro.exe as the machine file's ChromeMacroProgram, else the one running, else the newest <build>\\bridge\\chrome-macro.exe under ChromeMacroBuilds, starts its chatgpt ask with the two files, detached and hidden, giving no model or thinking level, since chrome-macro takes none and its extension picks them itself before it sends, GPT-6.2 Sol at High and never Extra High in its builds since 2026-12-18, writing the .fail.txt and sending nothing when it cannot set them, so a model or level to change is changed in chrome-macro, not in nst, and returns at once with one line saying where the answer will be; once the answer file is written and stops growing, a detached nst sends its full path, as tell does, to the session that asked, the producer or the consumer tab it came from, as one line in its input; when chrome-macro writes a .fail.txt beside it instead, that line names the .fail.txt and says the ask failed; and when the ask ends with neither, or none comes within WebAskWaitMs, the line says no answer came; refused in one line when the question file or the answer file's folder is missing or no chrome-macro.exe is found, naming the places tried", 3)]
    public static int Run(TextWriter output, string question, string answer)
    {
        string asked, answered;
        try { (asked, answered) = (Path.GetFullPath(question.Trim()), Path.GetFullPath(answer.Trim())); }
        catch (ArgumentException) { output.WriteLine($"nst: web-ask takes a question file and an answer file, two paths: {ChatWindow.Line(question)} | {ChatWindow.Line(answer)}"); return 1; }
        if (!File.Exists(asked)) { output.WriteLine($"nst: no question file {asked}"); return 1; }
        var folder = Path.GetDirectoryName(answered);
        if (folder is null || !Directory.Exists(folder)) { output.WriteLine($"nst: the answer file's folder {folder} does not exist"); return 1; }
        if (File.Exists(answered)) { output.WriteLine($"nst: the answer file {answered} is there already, so a new answer could not be told from it; name a new one"); return 1; }
        if (Fails(answered).FirstOrDefault(File.Exists) is { } stale) { output.WriteLine($"nst: the failure file {stale} of an earlier ask is there already, so a new failure could not be told from it; name a new answer file"); return 1; }
        if (!OperatingSystem.IsWindows()) { output.WriteLine("nst: web-ask runs the Windows chrome-macro bridge, chrome-macro.exe, so it runs on Windows only"); return 1; }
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
                if (OrcaSeat.Live(session) is { } seat && seat.Pid == pid) return (OrcaSeat.Inbox(session), "the producer");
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
