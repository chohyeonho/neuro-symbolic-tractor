using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Herdr, the terminal layer nst drives through its CLI, at exe.</summary>
/// <remarks>A call succeeds only by herdr's exit code and its JSON result, never by what a terminal printed.
/// Every failure, including a missing exe, surfaces as an InvalidOperationException with the reason.</remarks>
public sealed class Herdr(string exe, int timeoutMs)
{
    static string Version => Settings.Value("HerdrVersion");
    static string Home => Path.Combine(Settings.Full(Settings.Value("HerdrHome")), Version);
    static string ExeName => OperatingSystem.IsWindows() ? "herdr.exe" : "herdr";
    static string PinnedExe => Path.Combine(Home, ExeName);

    /// <summary>The pinned release asset's SHA-256 and the exe's SHA-256 as installed, kept beside it, so that a damaged exe
    /// or a changed pin is found and installed again.</summary>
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

    /// <summary>The pinned Herdr, as the settings name it.</summary>
    public static Herdr Pinned() => new(PinnedExe, int.Parse(Settings.Value("HerdrTimeoutMs"), CultureInfo.InvariantCulture));

    /// <summary>Installs the pinned release for this machine, unless the install there still matches its stamp.</summary>
    [NstAction("herdr-install", "install the pinned Herdr release, refusing bytes whose SHA-256 is not the pinned one")]
    public static int Install(TextWriter output)
    {
        if (Asset is not { } asset || Settings.Find(asset) is not { } pinned)
        {
            output.WriteLine($"Herdr v{Version} has no pinned build for this machine ({RuntimeInformation.OSDescription}, {RuntimeInformation.OSArchitecture}), so nst does not install it.");
            return 1;
        }
        string? refusal;
        try
        {
            using var http = new HttpClient();
            refusal = Repair(Home, asset, pinned, () => http.GetByteArrayAsync($"{Settings.Value("HerdrReleases")}/v{Version}/{asset}").GetAwaiter().GetResult());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            refusal = $"could not install {asset}: {e.GetType().Name}: {e.Message}";
        }
        if (refusal is not null) { output.WriteLine(refusal); return 1; }
        output.WriteLine(PinnedExe);
        return 0;
    }

    /// <summary>Leaves an install of the pinned asset that is still intact alone; otherwise downloads the asset and places it,
    /// or returns why it refused.</summary>
    public static string? Repair(string dir, string asset, string pinned, Func<byte[]> download) =>
        Intact(dir, pinned) ? null : Place(download(), asset, pinned, dir);

    /// <summary>Unpacks a downloaded asset into dir, or returns why it refused: bytes whose SHA-256 is not pinned, or no herdr inside.</summary>
    public static string? Place(byte[] bytes, string asset, string pinned, string dir)
    {
        var sha = Sha(bytes);
        if (sha != pinned) return $"refused {asset}: its SHA-256 {sha} is not the pinned one";
        var partial = dir + ".partial";
        if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        Directory.CreateDirectory(partial);
        if (asset.EndsWith(".zip", StringComparison.Ordinal)) ZipFile.ExtractToDirectory(new MemoryStream(bytes), partial);
        else
        {
            var file = Path.Combine(partial, "herdr");
            File.WriteAllBytes(file, bytes);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        if (!File.Exists(Path.Combine(partial, ExeName)))
        {
            Directory.Delete(partial, recursive: true);
            return $"refused {asset}: it holds no {ExeName} at its root";
        }
        File.WriteAllText(Path.Combine(partial, Stamp), StampOf(pinned, Path.Combine(partial, ExeName)));
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.Move(partial, dir);
        return null;
    }

    /// <summary>Whether dir holds the exe Place put there from the asset pinned now, byte for byte.</summary>
    public static bool Intact(string dir, string pinned)
    {
        var (exe, stamp) = (Path.Combine(dir, ExeName), Path.Combine(dir, Stamp));
        return File.Exists(exe) && File.Exists(stamp) && File.ReadAllText(stamp) == StampOf(pinned, exe);
    }

    static string StampOf(string pinned, string exe) => $"{pinned}\n{Sha(File.ReadAllBytes(exe))}\n";

    static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>A herdr session nst opened: its own server, with one workspace whose root pane is Pane.</summary>
    public sealed record Session(string Name, string Pane);

    /// <summary>Starts a server for a fresh session and opens one workspace in cwd; on any failure the server is stopped.</summary>
    public Session Open(string cwd)
    {
        var name = "nst-" + Guid.NewGuid().ToString("N")[..12];
        using var server = Start(Server(name));
        try
        {
            var until = Environment.TickCount64 + timeoutMs;
            while (!Running(name))
            {
                if (Environment.TickCount64 > until) throw new InvalidOperationException($"herdr session {name} did not start");
                Thread.Sleep(100);
            }
            var created = Json(name, "workspace", "create", "--cwd", cwd, "--label", "nst", "--no-focus");
            return new(name, (string)created["result"]!["root_pane"]!["pane_id"]!);
        }
        catch
        {
            try { Close(new(name, "")); } catch (InvalidOperationException) { }
            if (!server.HasExited) server.Kill(entireProcessTree: true);
            throw;
        }
    }

    /// <summary>How to start the session's server so that it outlives this call without holding this process's output open.</summary>
    ProcessStartInfo Server(string name)
    {
        // On Windows a hidden shell-executed process gets no handles of ours. Elsewhere sh points the server's standard
        // streams at /dev/null and then becomes the server, so nothing writes into a pipe nobody reads.
        if (OperatingSystem.IsWindows())
            return new(exe, ["--session", name, "server"]) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true };
        return new("/bin/sh", ["-c", "exec \"$0\" \"$@\" </dev/null >/dev/null 2>&1", exe, "--session", name, "server"]);
    }

    /// <summary>The name of the shell running in the session's pane, lower case without .exe, such as powershell or bash.</summary>
    public string PaneShell(Session session)
    {
        var info = Json(session.Name, "pane", "process-info", "--pane", session.Pane)["result"]!["process_info"]!;
        var shell = info["foreground_processes"]!.AsArray().FirstOrDefault(p => p!["pid"]?.GetValue<long>() == info["shell_pid"]?.GetValue<long>())
            ?? throw new InvalidOperationException($"herdr pane {session.Pane} reports no shell");
        // A login shell names itself with a leading dash, as -bash.
        return Path.GetFileNameWithoutExtension(((string)shell["argv0"]!).Replace('\\', '/')).TrimStart('-').ToLowerInvariant();
    }

    /// <summary>Submits a command line to the session's pane, as typed and followed by Enter.</summary>
    /// <remarks>Herdr answers once the line is queued; that the program then started is not known from this call.</remarks>
    public void Run(Session session, string command) => Call(session.Name, "pane", "run", session.Pane, command);

    /// <summary>What the session's pane shows now, its recent rows unwrapped.</summary>
    public string Read(Session session) => Call(session.Name, "pane", "read", session.Pane, "--source", "recent-unwrapped").Out;

    /// <summary>Stops the session's server and forgets the session.</summary>
    public void Close(Session session)
    {
        if (Json(session.Name, "session", "stop", session.Name, "--json")["stopped"]?.GetValue<bool>() != true)
            throw new InvalidOperationException($"herdr session {session.Name} did not stop");
        Json(session.Name, "session", "delete", session.Name, "--json");
    }

    public bool Running(string name) =>
        Json(name, "session", "list", "--json")["sessions"]!.AsArray().Any(s => (string?)s!["name"] == name && s["running"]!.GetValue<bool>());

    /// <summary>Opens a session, prints what its pane shows, and closes it.</summary>
    [NstAction("herdr-session", "open a Herdr session, print what its pane shows, and close it")]
    public static int Probe(TextWriter output)
    {
        try
        {
            var herdr = Pinned();
            var session = herdr.Open(Environment.CurrentDirectory);
            try { output.Write(herdr.Read(session)); }
            finally { herdr.Close(session); }
            return 0;
        }
        catch (InvalidOperationException e)
        {
            output.WriteLine(e.Message);
            return 1;
        }
    }

    /// <summary>A herdr call that answers JSON; an error object, an exit code other than 0 or no JSON fails it.</summary>
    JsonNode Json(string session, params string[] args)
    {
        var (o, e) = Call(session, args);
        JsonNode? json;
        try { json = JsonNode.Parse(o); }
        catch (JsonException) { json = null; }
        return json is null || json["error"] is not null
            ? throw new InvalidOperationException($"herdr {string.Join(' ', args)}: {o}{e}".Trim())
            : json;
    }

    (string Out, string Err) Call(string session, params string[] args)
    {
        using var p = Start(new ProcessStartInfo(exe, ["--session", session, .. args]) { RedirectStandardOutput = true, RedirectStandardError = true });
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { p.Kill(entireProcessTree: true); throw new InvalidOperationException($"herdr {string.Join(' ', args)}: timed out"); }
        return p.ExitCode == 0 ? (o.Result, e.Result) : throw new InvalidOperationException($"herdr {string.Join(' ', args)}: exit {p.ExitCode} {e.Result}{o.Result}".Trim());
    }

    /// <summary>Starts a process, naming a missing or unrunnable herdr as the reason.</summary>
    Process Start(ProcessStartInfo start)
    {
        try { return Process.Start(start) ?? throw new InvalidOperationException($"herdr at {exe} did not start"); }
        catch (Win32Exception e) { throw new InvalidOperationException($"cannot run herdr at {exe} ({e.Message}); run nst herdr-install", e); }
    }
}
