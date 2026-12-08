using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Herdr, the terminal layer nst drives through its CLI, at exe.</summary>
/// <remarks>A call succeeds only by herdr's exit code and its JSON result, never by what a terminal printed.
/// Every failure, including a missing exe, surfaces as an InvalidOperationException with the reason.</remarks>
public sealed class Herdr(string exe, int timeoutMs)
{
    static string Version => Settings.Value("HerdrVersion");
    static string InstallRoot => Settings.Full(Settings.Value("HerdrHome"));
    static string HomeIn(string root) => Path.Combine(root, Version);
    static string ExeName => OperatingSystem.IsWindows() ? "herdr.exe" : "herdr";

    /// <summary>The pinned release asset's SHA-256 and the SHA-256 of each file the asset placed, kept beside the exe, so that a
    /// damaged or missing file, such as the ConPTY host Herdr runs panes through on Windows, or a changed pin is found and installed again.</summary>
    const string Stamp = "herdr.sha256";

    /// <summary>The release asset built for this machine, or null for an architecture Herdr builds nothing for; its pinned
    /// SHA-256 is the setting of the same name.</summary>
    static string? Asset => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x86_64",
        Architecture.Arm64 => "aarch64",
        _ => null,
    } is { } arch
        ? $"herdr-{(OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux")}-{arch}{(OperatingSystem.IsWindows() ? ".zip" : "")}"
        : null;

    /// <summary>This machine's release asset and its pinned SHA-256, or null when nothing is pinned for it.</summary>
    static (string Asset, string Sha)? Release => Asset is { } asset && Settings.Find(asset) is { } pinned ? (asset, pinned) : null;

    static string NoPin => $"Herdr v{Version} has no pinned build for this machine ({RuntimeInformation.OSDescription}, {RuntimeInformation.OSArchitecture})";

    /// <summary>The pinned Herdr in the install folder the settings name.</summary>
    public static Herdr Pinned() => PinnedIn(InstallRoot);

    /// <summary>The pinned Herdr installed under root; a missing or changed install is refused, never run.</summary>
    public static Herdr PinnedIn(string root) => PinnedIn(root, Release);

    /// <summary>Herdr installed under root for the given release asset and pin; null is a machine nothing is pinned for.</summary>
    public static Herdr PinnedIn(string root, (string Asset, string Sha)? release)
    {
        var home = HomeIn(root);
        if (release is not { } pin) throw new InvalidOperationException(NoPin);
        if (!Intact(home, pin.Sha)) throw new InvalidOperationException($"Herdr at {home} is missing, not the pinned build or not executable; run nst herdr-install");
        return new(Path.Combine(home, ExeName), Settings.Positive("HerdrTimeoutMs"));
    }

    /// <summary>Installs the pinned release for this machine, unless the install there still matches its stamp.</summary>
    [NstAction("herdr-install", "install the pinned Herdr release, refusing bytes whose SHA-256 is not the pinned one")]
    public static int Install(TextWriter output) => InstallIn(output, InstallRoot);

    /// <summary>Installs the pinned release under root, in a folder named for its version, and prints the exe's path.</summary>
    public static int InstallIn(TextWriter output, string root)
    {
        if (Release is not { } pin) { output.WriteLine(NoPin + ", so nst does not install it."); return 1; }
        var home = HomeIn(root);
        var refusal = Repair(home, pin.Asset, pin.Sha, () => Download($"{Settings.Value("HerdrReleases")}/v{Version}/{pin.Asset}"));
        if (refusal is not null) { output.WriteLine(refusal); return 1; }
        output.WriteLine(Path.Combine(home, ExeName));
        return 0;
    }

    /// <summary>The bytes at url, or an InvalidOperationException naming the url when the download fails.</summary>
    public static byte[] Download(string url)
    {
        using var http = new HttpClient();
        try { return http.GetByteArrayAsync(url).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        { throw new InvalidOperationException($"downloading {url} failed: {e.Message}", e); }
    }

    /// <summary>Leaves an install of the pinned asset that is still intact alone; otherwise downloads the asset and places it,
    /// or returns why it refused.</summary>
    /// <remarks>An exe whose bytes still match but which lost its execute bit gets the bit back without a download.</remarks>
    public static string? Repair(string dir, string asset, string pinned, Func<byte[]> download)
    {
        if (!OperatingSystem.IsWindows() && Matches(dir, pinned))
        {
            var exe = Path.Combine(dir, ExeName);
            File.SetUnixFileMode(exe, File.GetUnixFileMode(exe) | UnixFileMode.UserExecute);
        }
        return Intact(dir, pinned) ? null : Place(download(), asset, pinned, dir);
    }

    /// <summary>Unpacks a downloaded asset into dir, or returns why it refused: bytes whose SHA-256 is not pinned, no herdr inside,
    /// an install in use, or a disk that refuses the files. The asset is unpacked beside dir and swapped in whole, so dir is never left half replaced.</summary>
    public static string? Place(byte[] bytes, string asset, string pinned, string dir)
    {
        var sha = Sha(bytes);
        if (sha != pinned) return $"refused {asset}: its SHA-256 {sha} is not the pinned one";
        var partial = $"{dir}.partial-{Guid.NewGuid():N}"; // one per run, so two installs never share it
        try
        {
            Directory.CreateDirectory(partial);
            if (asset.EndsWith(".zip", StringComparison.Ordinal)) { using var zip = new MemoryStream(bytes); ZipFile.ExtractToDirectory(zip, partial); }
            else
            {
                var file = Path.Combine(partial, "herdr");
                File.WriteAllBytes(file, bytes);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            if (!File.Exists(Path.Combine(partial, ExeName))) return $"refused {asset}: it holds no {ExeName} at its root";
            WriteStamp(partial, pinned);
            return Swap(partial, dir, asset);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return $"refused {asset}: it could not be placed in {dir} ({e.Message})";
        }
        finally { Remove(partial); }
    }

    /// <summary>Moves the old install aside, moves partial in, then removes the old one; an install in use is left as it was.</summary>
    static string? Swap(string partial, string dir, string asset)
    {
        var old = $"{dir}.old-{Guid.NewGuid():N}";
        if (Directory.Exists(dir))
        {
            try { Directory.Move(dir, old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return $"refused {asset}: {dir} is in use ({e.Message}); stop the Herdr sessions running from it and install again";
            }
        }
        try { Directory.Move(partial, dir); }
        catch (IOException) when (Directory.Exists(dir))
        {
            Remove(old);
            return $"refused {asset}: another install placed {dir} meanwhile; install again to check it";
        }
        catch when (Directory.Exists(old)) { Directory.Move(old, dir); throw; }
        Remove(old);
        return null;
    }

    /// <summary>Deletes a folder nst made aside, if it is there; one a process still holds is left for a later run.</summary>
    static void Remove(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Whether dir holds every file Place put there from the asset pinned now, byte for byte, and, outside Windows, an exe executable by its owner.</summary>
    public static bool Intact(string dir, string pinned) =>
        Matches(dir, pinned) && (OperatingSystem.IsWindows() || File.GetUnixFileMode(Path.Combine(dir, ExeName)).HasFlag(UnixFileMode.UserExecute));

    /// <summary>Whether dir holds every file Place put there from the asset pinned now, byte for byte, the exe among them.</summary>
    /// <remarks>Files added later, such as a server's log beside the exe, are not the asset's and do not count.</remarks>
    static bool Matches(string dir, string pinned)
    {
        // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine -- dir comes from the local HerdrHome setting or a caller-made temp folder, never from network or request input
        var stamp = Path.Combine(dir, Stamp);
        if (!File.Exists(stamp)) return false;
        var lines = File.ReadAllText(stamp).Split('\n');
        // The pin, then one "sha path" line per file, the last one ended by a line end too.
        if (lines.Length < 3 || lines[0] != pinned || lines[^1] != "") return false;
        var files = lines[1..^1].Select(l => l.Split(' ', 2)).ToList();
        return files.All(f => f.Length == 2) && files.Any(f => f[1] == ExeName)
            // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine -- each path is one nst wrote into its own stamp
            && files.All(f => File.Exists(Path.Combine(dir, f[1])) && Sha(File.ReadAllBytes(Path.Combine(dir, f[1]))) == f[0]);
    }

    /// <summary>Stamps the files now under dir as the install of the asset pinned: the pin, then the SHA-256 and the path of each
    /// file, its folders joined by '/', in ordinal order of path.</summary>
    public static void WriteStamp(string dir, string pinned) =>
        // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine -- dir comes from the local HerdrHome setting or a caller-made temp folder, never from network or request input
        File.WriteAllText(Path.Combine(dir, Stamp), pinned + "\n" + string.Concat(
            Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/'))
                .Where(f => f != Stamp)
                .Order(StringComparer.Ordinal)
                // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine -- each f is a file found under dir itself, made relative to it
                .Select(f => $"{Sha(File.ReadAllBytes(Path.Combine(dir, f)))} {f}\n")));

    static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>A herdr session nst opened: its own server, with one workspace whose first tab holds the root pane Pane.</summary>
    public sealed record Session(string Name, string Pane, string Tab = "", string Workspace = "");

    /// <summary>The herdr exe this drives, for the line that attaches to a session.</summary>
    public string Exe => exe;

    /// <summary>Starts a server for a fresh session and opens one workspace in cwd; on any failure the server is stopped.</summary>
    public Session Open(string cwd) => Open(cwd, "nst-" + Guid.NewGuid().ToString("N")[..12]);

    /// <summary>Opens a session named name as Open(cwd) does, first deleting a stopped session left under that name.</summary>
    /// <remarks>A running session of that name is refused, so this call never starts a second server for it nor closes it.</remarks>
    public Session Open(string cwd, string name)
    {
        switch (Listed(name))
        {
            case true: throw new InvalidOperationException($"herdr session {name} is already running; nst opens no second server for it");
            case false: Json(name, "session", "delete", name, "--json"); break;
        }
        var log = ServerLog(name);
        using var server = Start(Server(name, log));
        try
        {
            // A server that exited will never list the session, so the wait ends there instead of at the timeout.
            var exited = false;
            Wait.For(ms => (exited = server.HasExited) || Running(name, ms), timeoutMs, $"herdr session {name} did not start");
            if (exited) throw new InvalidOperationException($"herdr session {name} did not start: its server exited with code {server.ExitCode}{Said(log)}");
            return Workspace(name, cwd);
        }
        catch (Exception e)
        {
            var left = Abandon(new(name, ""), e);
            // Killing the server this call started stops the session even when herdr would not.
            if (!server.HasExited) { server.Kill(entireProcessTree: true); left = null; }
            if (left is not null) throw left;
            throw;
        }
    }

    /// <summary>Opens a workspace in cwd in the running session name, as the session whose root pane is that workspace's one pane.</summary>
    /// <remarks>A server keeps running after its last tab closes, and a workspace opened then brings it a tab again.</remarks>
    public Session Workspace(string name, string cwd)
    {
        var created = Json(name, "workspace", "create", "--cwd", cwd, "--label", "nst", "--no-focus");
        string Root(string field) => Field<string>(created, "workspace create", "result", "root_pane", field);
        return new(name, Root("pane_id"), Root("tab_id"), Root("workspace_id"));
    }

    /// <summary>How to start the session's server so that it outlives this call without holding this process's output open;
    /// outside Windows its standard error goes to log.</summary>
    ProcessStartInfo Server(string name, string? log)
    {
        // On Windows a hidden shell-executed process gets no handles of ours. Elsewhere sh points the server's standard
        // streams at /dev/null and its log file and then becomes the server, so nothing writes into a pipe nobody reads.
        if (log is null)
            return new(exe, ["--session", name, "server"]) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true };
        return new("/bin/sh", ["-c", "log=$1; shift; exec \"$0\" \"$@\" </dev/null >/dev/null 2>\"$log\"", exe, log, "--session", name, "server"]);
    }

    /// <summary>The file a session's server writes its standard error to, beside the herdr exe in a folder only nst writes;
    /// null on Windows, where the server starts with none of nst's handles.</summary>
    string? ServerLog(string name) => OperatingSystem.IsWindows() ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exe))!, $"{name}.server.log");

    /// <summary>The end of what the server wrote to log and where the rest is, or nothing when it wrote nothing that can be read.</summary>
    static string Said(string? log)
    {
        if (log is null) return "";
        try
        {
            using var file = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            var said = reader.ReadToEnd().Trim();
            return said.Length == 0 ? "" : $"; it said: {(said.Length > SaidMax ? "..." + said[^SaidMax..] : said)} (all of it is in {log})";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The most of a server's own words an error quotes, so the error stays short.</summary>
    const int SaidMax = 1000;

    /// <summary>The name of the shell running in the session's pane, lower case without .exe, such as powershell or bash.</summary>
    /// <remarks>A fresh pane may still run its profile's programs in the foreground, so this waits up to the timeout for the
    /// shell itself to be there.</remarks>
    public string PaneShell(Session session) => PaneShell(session, session.Pane);

    /// <summary>The name of the shell running in one of the session's panes, as PaneShell(session) gives it for the root pane.</summary>
    public string PaneShell(Session session, string pane)
    {
        JsonNode? shell = null;
        Wait.For(ms => (shell = ForegroundShell(session, pane, ms)) is not null, timeoutMs, $"herdr pane {pane} reported no shell in the foreground");
        // A login shell names itself with a leading dash, as -bash.
        return Path.GetFileNameWithoutExtension(Field<string>(shell, "pane process-info", "argv0").Replace('\\', '/')).TrimStart('-').ToLowerInvariant();
    }

    /// <summary>The folder the shell in one of the session's panes stands in, once that shell is in the foreground.</summary>
    public string PaneFolder(Session session, string pane)
    {
        JsonNode? shell = null;
        Wait.For(ms => (shell = ForegroundShell(session, pane, ms)) is not null, timeoutMs, $"herdr pane {pane} reported no shell in the foreground");
        return Path.TrimEndingDirectorySeparator(Field<string>(shell, "pane process-info", "cwd"));
    }

    /// <summary>The id, label and workspace of each tab of the running session name, in the order they stand.</summary>
    public IReadOnlyList<(string Tab, string Label, string Workspace)> Tabs(string name) =>
        Field<JsonArray>(Json(name, "tab", "list"), "tab list", "result", "tabs")
            .Select(t => (Field<string>(t, "tab list", "tab_id"), Field<string>(t, "tab list", "label"), Field<string>(t, "tab list", "workspace_id"))).ToList();

    /// <summary>The pane's shell among its foreground processes, or null while it is not there.</summary>
    /// <remarks>On Windows, Herdr reports the shell in the foreground even while a program it started runs, so there the shell
    /// counts as at its prompt only once it runs no program but a console host; a failure names the programs still running.</remarks>
    JsonNode? ForegroundShell(Session session, string pane, int ms)
    {
        var info = Field<JsonObject>(Json(ms, session.Name, "pane", "process-info", "--pane", pane), "pane process-info", "result", "process_info");
        static long? Id(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var id) ? id : null;
        var shellPid = Id(info["shell_pid"]);
        var shell = (info["foreground_processes"] as JsonArray)?.FirstOrDefault(p => p is JsonObject && shellPid is not null && Id(p["pid"]) == shellPid);
        if (shell is not null && OperatingSystem.IsWindows() && ShellChildren.Of(shellPid!.Value) is { Count: > 0 } running)
            throw new InvalidOperationException($"herdr pane {pane}: its shell still runs {string.Join(", ", running)}");
        return shell;
    }

    /// <summary>Labels the session's first tab.</summary>
    public void NameTab(Session session, string label) =>
        Field<JsonObject>(Json(session.Name, "tab", "rename", session.Tab, label), "tab rename", "result", "tab");

    /// <summary>Opens a tab labeled label in cwd, in the session's workspace without taking focus, and returns it and its root pane.</summary>
    /// <remarks>A label starting with a dash is refused, since Herdr would read it as an option.</remarks>
    public (string Tab, string Pane) NewTab(Session session, string label, string cwd)
    {
        if (label.StartsWith('-')) throw new InvalidOperationException($"herdr tab create refuses the label {label}: a label starting with a dash reads as an option");
        var created = Json(session.Name, "tab", "create", "--workspace", session.Workspace, "--cwd", cwd, "--label", label, "--no-focus");
        return (Field<string>(created, "tab create", "result", "root_pane", "tab_id"), Field<string>(created, "tab create", "result", "root_pane", "pane_id"));
    }

    /// <summary>The pane and tab of each agent Herdr recognizes in the running session name.</summary>
    public IReadOnlyList<(string Pane, string Tab)> Agents(string name) =>
        Field<JsonArray>(Json(name, "agent", "list"), "agent list", "result", "agents")
            .Select(a => (Field<string>(a, "agent list", "pane_id"), Field<string>(a, "agent list", "tab_id"))).ToList();

    /// <summary>The ids of the processes in the foreground of one pane of the running session name.</summary>
    public IReadOnlyList<long> Foreground(string name, string pane) =>
        ((Field<JsonObject>(Json(name, "pane", "process-info", "--pane", pane), "pane process-info", "result", "process_info")["foreground_processes"] as JsonArray) ?? [])
            .Select(p => Field<long>(p, "pane process-info", "pid")).ToList();

    /// <summary>Submits text, followed by Enter, as one prompt to the agent in one pane of the running session name.</summary>
    /// <remarks>Herdr answers once the prompt is written; that the agent took it shows only in the agent's own record.</remarks>
    public void Prompt(string name, string pane, string text) => Json(name, "agent", "prompt", pane, text);

    /// <summary>Closes one of the session's tabs.</summary>
    public void CloseTab(Session session, string tab) => Json(session.Name, "tab", "close", tab);

    /// <summary>Submits a command line to the session's root pane, as typed and followed by Enter.</summary>
    /// <remarks>Herdr answers once the line is queued; that the program then started is not known from this call.</remarks>
    public void Run(Session session, string command) => Run(session, session.Pane, command);

    /// <summary>Submits a command line to one of the session's panes, as Run(session, command) does to the root pane.</summary>
    public void Run(Session session, string pane, string command) => Call(session.Name, "pane", "run", pane, command);

    /// <summary>What the session's root pane shows now, its recent rows unwrapped.</summary>
    public string Read(Session session) => Read(session, session.Pane);

    /// <summary>What one of the session's panes shows now, its recent rows unwrapped.</summary>
    public string Read(Session session, string pane) => Call(session.Name, "pane", "read", pane, "--source", "recent-unwrapped").Out;

    /// <summary>Stops the session's server and forgets the session.</summary>
    /// <remarks>The session is deleted even when it did not stop; the first failure is the one thrown.</remarks>
    public void Close(Session session)
    {
        InvalidOperationException? first = null;
        try
        {
            if (!Field<bool>(Json(session.Name, "session", "stop", session.Name, "--json"), "session stop", "stopped"))
                first = new($"herdr session {session.Name} did not stop");
        }
        catch (InvalidOperationException e) { first = e; }
        try { Json(session.Name, "session", "delete", session.Name, "--json"); }
        catch (InvalidOperationException) when (first is not null) { }
        if (first is not null) throw first;
    }

    /// <summary>Closes a session after failure; returns null when it closed, else failure naming the session left running and how to stop it.</summary>
    /// <remarks>A session left running would be found by the next nst up, which then attaches to it instead of starting a producer.
    /// The session and the stop command come before the failure, which may quote a long argument, so a cap on an error's length never cuts them.</remarks>
    public Exception? Abandon(Session session, Exception failure)
    {
        try { Close(session); return null; }
        catch (InvalidOperationException e)
        {
            return new InvalidOperationException($"the herdr session {session.Name} may still be running: stop it with {exe} --session {session.Name} session stop {session.Name} before trying again; it failed with: {failure.Message}; and did not close: {e.Message}", failure);
        }
    }

    /// <summary>Whether herdr lists the session name as running.</summary>
    public bool Running(string name) => Running(name, timeoutMs);

    /// <summary>Whether herdr lists the session name as running, asking for at most ms.</summary>
    bool Running(string name, int ms) => Listed(name, ms) is true;

    /// <summary>Whether herdr lists the session name as running (true) or stopped (false), or null when it lists no such session.</summary>
    bool? Listed(string name, int? ms = null) =>
        Field<JsonArray>(Json(ms ?? timeoutMs, name, "session", "list", "--json"), "session list", "sessions")
            .Where(s => Field<string>(s, "session list", "name") == name).Select(s => (bool?)Field<bool>(s, "session list", "running")).FirstOrDefault();

    /// <summary>Attaches this terminal to the session until the owner detaches, and returns herdr's exit code.</summary>
    public int Attach(string name)
    {
        using var attached = Start(new ProcessStartInfo(exe, ["session", "attach", name]) { UseShellExecute = false });
        attached.WaitForExit();
        return attached.ExitCode;
    }

    /// <summary>The value at path in a herdr answer, or an InvalidOperationException naming the call and the missing field.</summary>
    static T Field<T>(JsonNode? node, string call, params string[] path)
    {
        foreach (var key in path) node = node is JsonObject o ? o[key] : null;
        try
        {
            if (node is T t) return t;
            if (node is JsonValue v && v.TryGetValue<T>(out var value)) return value;
        }
        catch (InvalidOperationException) { }
        throw new InvalidOperationException($"herdr {call} answered without {typeof(T).Name} {string.Join('.', path)}");
    }

    /// <summary>Opens a session, prints what its pane shows, and closes it.</summary>
    [NstAction("herdr-session", "open a Herdr session, print what its pane shows, and close it")]
    public static int Probe(TextWriter output)
    {
        var herdr = Pinned();
        var session = herdr.Open(Environment.CurrentDirectory);
        try { output.Write(herdr.Read(session)); }
        catch (Exception e) { if (herdr.Abandon(session, e) is { } left) throw left; throw; }
        herdr.Close(session);
        return 0;
    }

    /// <summary>A herdr call that answers JSON; an error object, an exit code other than 0 or no JSON fails it.</summary>
    JsonNode Json(string session, params string[] args) => Json(timeoutMs, session, args);

    /// <summary>A herdr call that answers JSON within ms.</summary>
    JsonNode Json(int ms, string session, params string[] args)
    {
        var (o, e) = Call(ms, session, args);
        JsonNode? json;
        try { json = Settings.Json(o); }
        catch (JsonException) { json = null; }
        return json is not JsonObject answer || answer["error"] is not null ? throw Failed(args, Joined(o, e)) : json;
    }

    /// <summary>A failed herdr call: its two command words and what herdr said, then every argument, so a long argument such as a
    /// folder or a command line never pushes herdr's reason past a cap on an error's length.</summary>
    static InvalidOperationException Failed(string[] args, string said) =>
        new($"herdr {string.Join(' ', args.Take(2))}: {(said.Length > 0 ? said : "no answer")}; called as herdr {string.Join(' ', args)}");

    /// <summary>The non-empty outputs of a call, apart.</summary>
    static string Joined(params string[] outputs) => string.Join("; ", outputs.Select(t => t.Trim()).Where(t => t.Length > 0));

    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    (string Out, string Err) Call(string session, params string[] args) => Call(timeoutMs, session, args);

    (string Out, string Err) Call(int ms, string session, params string[] args)
    {
        // Herdr writes UTF-8 whatever the console's code page, so a folder or label outside ASCII reads back as it was.
        var (code, o, e) = Proc.Run(exe, ["--session", session, .. args], null, ms, Utf8);
        return code == 0 ? (o, e) : throw Failed(args, $"exit {code} {Joined(e, o)}".Trim());
    }

    /// <summary>Starts the session's server, naming a missing or unrunnable herdr as the reason.</summary>
    Process Start(ProcessStartInfo start)
    {
        try { return Process.Start(start) ?? throw new InvalidOperationException($"herdr at {exe} did not start"); }
        catch (Win32Exception e) { throw new InvalidOperationException($"cannot run herdr at {exe} ({e.Message}); run nst herdr-install", e); }
    }
}
