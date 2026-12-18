using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>A skim-deploy run kept in nst's state, so a deploy longer than one tool call goes on in a detached nst process to its end
/// and the same call again reads it: each run has a record, its step, its end and its exit code, and a log of all it printed, both
/// named by the branch and the commit of origin/&lt;branch&gt; it tests, under the folder of the machine file's skim-deploy folder.</summary>
/// <remarks>The run holds its own lock file the whole time it runs, so a run counts as going exactly while that file is locked,
/// whatever its record says, and a run the machine cut off reads as ended before it finished. A call starts a run only under the
/// folder's start lock, and only when no run goes, so two calls at once never start two: the second finds the first going and
/// reads it. A finished record stays and is read again by every later call for the same commit; a new commit on the branch is a
/// record of its own, so it starts a new run.</remarks>
static class SkimDeployRun
{
    /// <summary>The variable that makes an nst process the run of the record it names instead of an action call.</summary>
    public const string Variable = "NST_SKIM_DEPLOY_RUN";

    /// <summary>How long a call waits for the start lock another call holds, and for a run it started to take its own lock.</summary>
    static readonly TimeSpan LockWait = TimeSpan.FromSeconds(30);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public sealed record Record(string Branch, string Commit, string State, string Step, int Pid, DateTime Started, DateTime? Ended, int Code)
    {
        public bool Done => State == "done";
    }

    /// <summary>The folder of the records: skim-deploy in nst's state, beside the machine file.</summary>
    public static string Folder() => Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "skim-deploy");

    /// <summary>The name a record and its log share: the branch in letters a file name holds, then the commit's first twelve.</summary>
    public static string Key(string branch, string commit) =>
        string.Concat(branch.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' ? c : '_')) + "@" + commit[..Math.Min(12, commit.Length)];

    public static string RecordFile(string folder, string key) => Path.Combine(folder, key + ".json");
    public static string LogFile(string record) => Path.ChangeExtension(record, ".log");
    static string RunLock(string record) => Path.ChangeExtension(record, ".run");

    /// <summary>Reads the run of branch at commit, starting it with start when there is none and no other runs, and prints its output
    /// so far, or all of it once it ended, by deadline; returns the run's exit code once it ended, else 1. start is handed the record
    /// file and starts its run, true when it started; poll is how often the record is read while the run goes.</summary>
    public static int Call(TextWriter output, string folder, string branch, string commit, DateTime deadline, Func<string, bool> start, TimeSpan poll)
    {
        Directory.CreateDirectory(folder);
        var record = RecordFile(folder, Key(branch, commit));
        var source = $"origin/{branch} at {commit[..Math.Min(12, commit.Length)]}";
        using (var held = Hold(Path.Combine(folder, "start.lock"), LockWait))
        {
            if (held is null) { output.WriteLine($"skim-deploy: another skim-deploy call holds {Path.Combine(folder, "start.lock")} for over {LockWait.TotalSeconds:0} s, so this one started nothing; call it again"); return 1; }
            var now = Read(record);
            if (now is { Done: true }) return Finished(output, record, now, source);
            if (now is not null && Going(record)) output.WriteLine($"skim-deploy: the run of {source} started {now.Started.ToLocalTime():yyyy-MM-dd HH:mm:ss} (nst pid {now.Pid}) is going; reading it");
            else
            {
                if (Directory.GetFiles(folder, "*.json").Where(f => !f.Equals(record, StringComparison.OrdinalIgnoreCase)).Select(f => (File: f, Run: Read(f)))
                    .FirstOrDefault(o => o.Run is { Done: false } && Going(o.File)) is { Run: { } other })
                {
                    output.WriteLine($"skim-deploy: the run of origin/{other.Branch} at {other.Commit[..Math.Min(12, other.Commit.Length)]} started {other.Started.ToLocalTime():yyyy-MM-dd HH:mm:ss} is going, at: {other.Step}; it merges into the same checkout, so this call started nothing; call it again once that run ends");
                    return 1;
                }
                if (now is not null) output.WriteLine($"skim-deploy: the run of {source} started {now.Started.ToLocalTime():yyyy-MM-dd HH:mm:ss} stopped at {now.Step} before it finished, as its nst process is gone; it starts again");
                Write(record, new(branch, commit, "running", "starting", 0, DateTime.UtcNow, null, 0));
                File.WriteAllText(LogFile(record), "");
                if (!start(record) || !Taken(record))
                {
                    Write(record, Read(record)! with { State = "done", Step = "not started", Ended = DateTime.UtcNow, Code = 1 });
                    output.WriteLine($"skim-deploy: the run of {source} did not start in the background, so nothing was tested, merged or deployed");
                    return 1;
                }
                output.WriteLine($"skim-deploy: started the run of {source} in the background; its record is {record} and its log {LogFile(record)}");
            }
        }
        while (true)
        {
            var now = Read(record);
            if (now is { Done: true }) return Finished(output, record, now, source);
            if (!Going(record))
            {
                // The run may have written its end and let go of its lock between the two reads.
                if (Read(record) is { Done: true } ended) return Finished(output, record, ended, source);
                output.WriteLine($"skim-deploy: the run of {source} stopped at {now?.Step ?? "its start"} before it finished, as its nst process is gone; its output:");
                RepoActions.Print(output, Log(record), 3);
                output.WriteLine("skim-deploy: call skim-deploy again with the same branch to start it again");
                return 1;
            }
            if (DateTime.UtcNow + poll > deadline)
            {
                output.WriteLine($"skim-deploy: the run of {source} is still going, at: {now?.Step}; its output so far:");
                RepoActions.Print(output, Log(record), 3);
                output.WriteLine($"skim-deploy: it goes on in the background (nst pid {now?.Pid}); call skim-deploy {branch} again to read it");
                return 1;
            }
            Thread.Sleep(poll);
        }
    }

    static int Finished(TextWriter output, string record, Record run, string source)
    {
        output.WriteLine($"skim-deploy: the run of {source} ended {run.Ended?.ToLocalTime():yyyy-MM-dd HH:mm:ss} with {run.Code}, at: {run.Step}; its output:");
        RepoActions.Print(output, Log(record), 2);
        if (run.Code != 0) output.WriteLine($"skim-deploy: a new commit on origin/{run.Branch} starts a new run");
        return run.Code;
    }

    /// <summary>Whether the run of record holds its lock, so it goes now.</summary>
    public static bool Going(string record)
    {
        var file = RunLock(record);
        if (!File.Exists(file)) return false;
        try { using var _ = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>Waits until the run just started holds its lock, so a call that comes next sees it going.</summary>
    static bool Taken(string record)
    {
        var until = DateTime.UtcNow + LockWait;
        while (DateTime.UtcNow < until)
        {
            if (Going(record)) return true;
            if (Read(record) is { Done: true }) return true;
            Thread.Sleep(200);
        }
        return false;
    }

    /// <summary>The file at path opened for this process alone, waiting up to wait while another holds it; null when it stays held.</summary>
    public static FileStream? Hold(string path, TimeSpan wait)
    {
        var until = DateTime.UtcNow + wait;
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < until) { Thread.Sleep(200); }
            catch (IOException) { return null; }
        }
    }

    /// <summary>The record in file, or null when there is none or it is not a record nst wrote.</summary>
    public static Record? Read(string record)
    {
        for (var tries = 0; ; tries++)
            try
            {
                if (!File.Exists(record)) return null;
                if (Settings.Json(File.ReadAllText(record)) is not JsonObject o) return null;
                string Text(string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
                int Number(string name) => o[name] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
                DateTime? Time(string name) => DateTime.TryParse(Text(name), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
                return new(Text("branch"), Text("commit"), Text("state"), Text("step"), Number("pid"), Time("started") ?? DateTime.MinValue, Time("ended"), Number("code"));
            }
            catch (IOException) when (tries < 20) { Thread.Sleep(100); }
            catch (JsonException) when (tries < 20) { Thread.Sleep(100); }
            catch (JsonException) { return null; }
    }

    /// <summary>Writes the record whole through a file beside it, so a reader never reads half of it.</summary>
    public static void Write(string record, Record run)
    {
        var next = record + ".next";
        var o = new JsonObject
        {
            ["branch"] = run.Branch,
            ["commit"] = run.Commit,
            ["state"] = run.State,
            ["step"] = run.Step,
            ["pid"] = run.Pid,
            ["started"] = run.Started.ToString("O", CultureInfo.InvariantCulture),
            ["ended"] = run.Ended?.ToString("O", CultureInfo.InvariantCulture),
            ["code"] = run.Code,
        };
        File.WriteAllText(next, o.ToJsonString(Json));
        for (var tries = 0; ; tries++)
            try { File.Move(next, record, overwrite: true); return; }
            catch (IOException) when (tries < 20) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) when (tries < 20) { Thread.Sleep(100); }
    }

    /// <summary>The run's log as it stands, read while the run may still write it.</summary>
    static string Log(string record)
    {
        try
        {
            using var stream = new FileStream(LogFile(record), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(stream, Encoding.UTF8).ReadToEnd().TrimEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The run itself, in the nst process started for record: holds its lock, runs work with a writer into its log and a
    /// step to name what it does, and writes its end; work's exception ends the run with 1, naming it in the log.</summary>
    public static int Run(string record, Func<TextWriter, Action<string>, int> work)
    {
        using var held = Hold(RunLock(record), TimeSpan.Zero);
        if (held is null || Read(record) is not { Done: false } run) return 1;
        run = run with { Pid = Environment.ProcessId, Step = "started" };
        Write(record, run);
        int code;
        using (var stream = new FileStream(LogFile(record), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        using (var log = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true })
        {
            void Step(string step) { run = run with { Step = step }; Write(record, run); }
            try { code = work(log, Step); }
            catch (Exception e) { log.WriteLine($"skim-deploy: the run stopped at {run.Step}: {e.GetType().Name}: {e.Message}"); code = 1; }
        }
        Write(record, run with { State = "done", Ended = DateTime.UtcNow, Code = code });
        return code;
    }

    /// <summary>Starts this nst detached as the run of record, outside the session's job when Windows lets it, so it outlives the call
    /// and the harness's end of that call, on a hidden console its programs share; true when it started.</summary>
    public static bool Detached(string record)
    {
        var program = AgentPanes.NstProgram();
        var before = Environment.GetEnvironmentVariable(Variable);
        Environment.SetEnvironmentVariable(Variable, record);
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                var info = new ProcessStartInfo(program[0], program.Skip(1)) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using var p = Process.Start(info);
                return p is not null;
            }
            var line = string.Join(' ', program.Select(a => $"\"{a}\""));
            var folder = Path.GetDirectoryName(record)!;
            return Create(line, folder, BreakawayFromJob | NewConsole | NewProcessGroup) || Marshal.GetLastPInvokeError() == AccessDenied && Create(line, folder, NewConsole | NewProcessGroup);
        }
        finally { Environment.SetEnvironmentVariable(Variable, before); }
    }

    static bool Create(string line, string folder, uint flags)
    {
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Flags = UseShowWindow, ShowWindow = Hide };
        if (!CreateProcessW(null, new StringBuilder(line), IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, folder, ref startup, out var info)) return false;
        CloseHandle(info.Thread);
        CloseHandle(info.Process);
        return true;
    }

    const uint BreakawayFromJob = 0x01000000;
    const uint NewConsole = 0x00000010;
    const uint NewProcessGroup = 0x00000200;
    const int UseShowWindow = 0x00000001;
    const short Hide = 0;
    const int AccessDenied = 5;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved3, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
}
