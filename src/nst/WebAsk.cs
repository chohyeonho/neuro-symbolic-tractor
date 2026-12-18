using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Nst;

/// <summary>web-ask: a question to ChatGPT through the chrome-macro extension of the owner's Brave browser, whose native messaging
/// host nst calls as an outside program, as it calls gh or orca; the answer comes back as a file, and its full path to the session
/// that asked, as tell sends a result document.</summary>
/// <remarks>The host is found as the browser finds it: a NativeMessagingHosts registry key whose default value is the manifest's path,
/// and the manifest's path field names the program. The ask returns at once; a detached nst waits for the answer file and tells it.</remarks>
public static class WebAsk
{
    /// <summary>The first argument that makes an nst process the waiter of one web-ask instead of an action call.</summary>
    public const string WaitFlag = "--web-ask-wait";

    /// <summary>The registry keys a host manifest is looked for under, Brave's first.</summary>
    static readonly (RegistryHive Hive, string Name, string Key)[] Keys =
    [
        (RegistryHive.CurrentUser, "HKCU", @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts"),
        (RegistryHive.LocalMachine, "HKLM", @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts"),
        (RegistryHive.CurrentUser, "HKCU", @"Software\Google\Chrome\NativeMessagingHosts"),
        (RegistryHive.LocalMachine, "HKLM", @"Software\Google\Chrome\NativeMessagingHosts"),
    ];

    /// <summary>How often the waiter looks at the answer file.</summary>
    static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);

    [NstAction("web-ask", "ask ChatGPT a question through the owner's Brave browser's chrome-macro extension and get its answer as a file, so a fact on the web is checked instead of dropped or filled with could not check: question is the question file, a full path, such as C:/Users/robor/Documents/GitHub/DJ/tmp/to_chatgpt/MMdd_HHmm_검색 <title>.md; answer is the answer file beside it, ending in _답.md, whose folder exists and which is not there yet; nst finds the chrome-macro native messaging host from its manifest in the registry, Brave's NativeMessagingHosts key first and then Chrome's, starts the host's chatgpt ask with the two files, detached, and returns at once with one line saying where the answer will be; once the answer file is written and stops growing, a detached nst sends its full path, as tell does, to the session that asked, the producer or the consumer tab it came from, as one line in its input, or a line that no answer came within WebAskWaitMs; refused in one line when the question file or the answer file's folder is missing or no host manifest is found, naming the registry keys tried", 3)]
    public static int Run(TextWriter output, string question, string answer)
    {
        string asked, answered;
        try { (asked, answered) = (Path.GetFullPath(question.Trim()), Path.GetFullPath(answer.Trim())); }
        catch (ArgumentException) { output.WriteLine($"nst: web-ask takes a question file and an answer file, two paths: {ChatWindow.Line(question)} | {ChatWindow.Line(answer)}"); return 1; }
        if (!File.Exists(asked)) { output.WriteLine($"nst: no question file {asked}"); return 1; }
        var folder = Path.GetDirectoryName(answered);
        if (folder is null || !Directory.Exists(folder)) { output.WriteLine($"nst: the answer file's folder {folder} does not exist"); return 1; }
        if (File.Exists(answered)) { output.WriteLine($"nst: the answer file {answered} is there already, so a new answer could not be told from it; name a new one"); return 1; }
        if (!OperatingSystem.IsWindows()) { output.WriteLine("nst: web-ask finds the chrome-macro host in the Windows registry, so it runs on Windows only"); return 1; }
        var (host, manifest) = Host();
        if (host is null) { output.WriteLine($"nst: no chrome-macro native messaging host manifest found: no subkey named with {string.Join(" or ", Names())} under {Tried()}"); return 1; }
        if (!File.Exists(host)) { output.WriteLine($"nst: the chrome-macro host {host} that the manifest {manifest} names is not there"); return 1; }
        string[] words = ["chatgpt", "ask", asked, answered];
        var command = Quoted(host) + " " + string.Join(' ', words.Select(Quoted));
        try
        {
            using var started = Process.Start(Detached(host, words, Path.GetDirectoryName(host)!));
            if (started is null) { output.WriteLine($"nst: the chrome-macro host did not start: {command}"); return 1; }
        }
        catch (System.ComponentModel.Win32Exception e) { output.WriteLine($"nst: the chrome-macro host did not start ({e.Message}): {command}"); return 1; }
        var asker = Asker();
        var told = "";
        if (asker is { } who)
            try
            {
                using var waiter = Process.Start(Detached(Environment.ProcessPath!, [WaitFlag, answered, who.Inbox], Environment.CurrentDirectory));
                told = waiter is null ? "; the nst that waits for it did not start, so read the answer file yourself" : $"; its full path comes to {who.Name} as a line once it is written";
            }
            catch (System.ComponentModel.Win32Exception e) { told = $"; the nst that waits for it did not start ({e.Message}), so read the answer file yourself"; }
        else told = "; no nst agent session runs above this call, so no one is told of it: read the answer file yourself";
        output.WriteLine($"web-ask: the question {asked} went to ChatGPT through {command}; the answer will be {answered}{told}");
        return 0;
    }

    /// <summary>The waiter of one web-ask, in the detached nst process web-ask starts: args are the wait flag, the answer file and the
    /// inbox of the session that asked; once the answer file is written and has not changed for WebAskSettleMs, its full path goes
    /// into that inbox, as tell sends a result document, or, past WebAskWaitMs, a line that no answer came.</summary>
    public static int Background(string[] args)
    {
        if (args.Length < 3) return 1;
        var (answer, inbox) = (args[1], args[2]);
        var limit = TimeSpan.FromMilliseconds(Settings.Positive("WebAskWaitMs"));
        var settle = TimeSpan.FromMilliseconds(Settings.Positive("WebAskSettleMs"));
        var until = DateTime.UtcNow + limit;
        (long Length, DateTime Written)? last = null;
        var since = DateTime.UtcNow;
        while (DateTime.UtcNow < until)
        {
            var now = Stamp(answer);
            if (now is null) last = null;
            else if (now != last) (last, since) = (now, DateTime.UtcNow);
            else if (DateTime.UtcNow - since >= settle) return Told(inbox, answer) ? 0 : 1;
            Thread.Sleep(Poll);
        }
        Told(inbox, $"nst: web-ask: no answer was written to {answer} within {limit.TotalMinutes:0} minutes; look at the chatgpt tab in Brave, or ask again");
        return 1;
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

    /// <summary>The words a host's registry subkey name holds, from WebAskHostNames.</summary>
    static string[] Names() => Settings.Value("WebAskHostNames").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    static string Tried() => string.Join(", ", Keys.Select(k => $@"{k.Name}\{k.Key}"));

    /// <summary>The host program of the first chrome-macro manifest under Keys and that manifest's path, Brave's keys first; the
    /// program a relative path field names is beside its manifest, as the browser reads it. Both null when none is found.</summary>
    [SupportedOSPlatform("windows")]
    static (string? Host, string? Manifest) Host()
    {
        var names = Names();
        foreach (var (hive, _, key) in Keys)
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var hosts = root.OpenSubKey(key);
            if (hosts is null) continue;
            foreach (var name in hosts.GetSubKeyNames())
            {
                if (!names.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;
                using var entry = hosts.OpenSubKey(name);
                if (entry?.GetValue("") is not string manifest || !File.Exists(manifest)) continue;
                try
                {
                    if (Settings.Json(File.ReadAllText(manifest)) is JsonObject o && o["path"] is JsonValue v && v.TryGetValue<string>(out var path) && path.Length > 0)
                        return (Path.IsPathFullyQualified(path) ? path : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(manifest)!, path)), manifest);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            }
        }
        return (null, null);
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
