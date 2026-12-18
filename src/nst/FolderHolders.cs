using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The processes that hold a folder, so it cannot be deleted: one whose current folder lies in it, whose program lies in it, or
/// that has a file of it open. A current folder is a handle on the folder itself, which no file listing and no Restart Manager query
/// shows: consumer-worker-145540-2 of before-2026-jam stood empty for hours, as Unity.Licensing.Client, started by the hidden editor
/// that had the worktree open and serving every editor since, kept it as its current folder (order 186).</summary>
public static class FolderHolders
{
    /// <summary>A process holding a folder: its id, its program's name, its command line, and how it holds the folder.</summary>
    public sealed record Holder(int Pid, string Name, string CommandLine, string How, bool Ours);

    /// <summary>The programs nst or a consumer worker starts in a worktree, directly or through a hidden Unity editor: a process of these
    /// holding a finished worker's worktree is left over from that work, and ends.</summary>
    static readonly HashSet<string> Started = new(StringComparer.OrdinalIgnoreCase)
    {
        "Unity", "Unity.Licensing.Client", "UnityShaderCompiler", "UnityPackageManager", "UnityCrashHandler64", "bee_backend",
        "dotnet", "node", "git", "MSBuild", "VBCSCompiler", "csc", "claude", "nst",
    };

    /// <summary>The processes that hold folder, this one left out; empty off Windows. Holders of its files are looked up for at most
    /// FileLimit files.</summary>
    public static IReadOnlyList<Holder> Of(string folder)
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(folder)) return [];
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var found = new Dictionary<int, Holder>();
        var byFile = FileHolders(root);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId || p.Id <= 4) continue;
                var (image, cwd, line) = Look(p.Id);
                string? how = null;
                if (cwd is { Length: > 0 } && Under(cwd, root)) how = "its current folder is " + Path.TrimEndingDirectorySeparator(cwd);
                else if (image is { Length: > 0 } && Under(image, root)) how = "its program lies in the folder";
                else if (byFile.Contains(p.Id)) how = "it has a file of the folder open";
                if (how is null) continue;
                var name = image is { Length: > 0 } ? Path.GetFileNameWithoutExtension(image) : p.ProcessName;
                var ours = Started.Contains(name) || image is { Length: > 0 } && (Under(image, root) || image.Contains(@"\Unity\Hub\Editor\", StringComparison.OrdinalIgnoreCase));
                found[p.Id] = new Holder(p.Id, name, line ?? "", how, ours);
            }
        }
        return [.. found.Values.OrderBy(h => h.Pid)];
    }

    /// <summary>A holder as a note names it: program, id, how it holds the folder and its command line, cut short.</summary>
    public static string Describe(Holder h) =>
        $"{h.Name} pid {h.Pid} ({h.How}; command line: {(h.CommandLine.Length > 200 ? h.CommandLine[..200] + "..." : h.CommandLine)})";

    /// <summary>Ends every holder of folder that nst or a worker started, waiting for each to go; returns a line per process ended and
    /// the holders left, which are not nst's and are never touched.</summary>
    public static (IReadOnlyList<string> Ended, IReadOnlyList<Holder> Left) EndOurs(string folder)
    {
        var ended = new List<string>();
        var left = new List<Holder>();
        foreach (var h in Of(folder))
        {
            if (!h.Ours) { left.Add(h); continue; }
            try
            {
                using var p = Process.GetProcessById(h.Pid);
                p.Kill();
                p.WaitForExit(10000);
                ended.Add("ended " + Describe(h));
            }
            catch (ArgumentException) { ended.Add($"{h.Name} pid {h.Pid} had ended already"); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                left.Add(h with { How = h.How + ", and ending it failed: " + e.Message });
            }
        }
        return (ended, left);
    }

    static bool Under(string path, string root)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    const int FileLimit = 2000;

    /// <summary>The ids of the processes that have one of the first FileLimit files under root open, as the Restart Manager finds them.</summary>
    static HashSet<int> FileHolders(string root)
    {
        var ids = new HashSet<int>();
        string[] files;
        try { files = [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Take(FileLimit)]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ids; }
        if (files.Length == 0 || RmStartSession(out var session, 0, Guid.NewGuid().ToString("N")) != 0) return ids;
        try
        {
            if (RmRegisterResources(session, (uint)files.Length, files, 0, null, 0, null) != 0) return ids;
            uint need = 0, have = 0, reasons = 0;
            if (RmGetList(session, out need, ref have, null, ref reasons) != MoreData || need == 0) return ids;
            var list = new RmProcessInfo[need];
            have = need;
            if (RmGetList(session, out need, ref have, list, ref reasons) != 0) return ids;
            for (var i = 0; i < have; i++) ids.Add(list[i].Process.Pid);
        }
        finally { RmEndSession(session); }
        return ids;
    }

    /// <summary>The program, current folder and command line of process pid, read from its process environment block; each null when
    /// it cannot be read, as for a process of another user or a protected one.</summary>
    static (string? Image, string? Cwd, string? Line) Look(int pid)
    {
        var h = OpenProcess(QueryInformation | VmRead, false, pid);
        if (h == IntPtr.Zero)
        {
            h = OpenProcess(QueryLimited, false, pid);
            if (h == IntPtr.Zero) return (null, null, null);
            try { return (Image(h), null, null); }
            finally { CloseHandle(h); }
        }
        try
        {
            var image = Image(h);
            var basic = new byte[48];
            if (NtQueryInformationProcess(h, 0, basic, basic.Length, out _) != 0) return (image, null, null);
            var peb = (IntPtr)BitConverter.ToInt64(basic, 8);
            var pointer = new byte[8];
            if (peb == IntPtr.Zero || !ReadProcessMemory(h, peb + 0x20, pointer, pointer.Length, out _)) return (image, null, null);
            var parameters = (IntPtr)BitConverter.ToInt64(pointer, 0);
            return (image, Unicode(h, parameters + 0x38), Unicode(h, parameters + 0x70));
        }
        finally { CloseHandle(h); }
    }

    static string? Image(IntPtr h)
    {
        var name = new char[32768];
        var size = name.Length;
        return QueryFullProcessImageNameW(h, 0, name, ref size) ? new string(name, 0, size) : null;
    }

    /// <summary>The UNICODE_STRING at address in the process h.</summary>
    static string? Unicode(IntPtr h, IntPtr address)
    {
        var head = new byte[16];
        if (!ReadProcessMemory(h, address, head, head.Length, out _)) return null;
        int length = BitConverter.ToUInt16(head, 0);
        var buffer = (IntPtr)BitConverter.ToInt64(head, 8);
        if (length == 0 || buffer == IntPtr.Zero) return "";
        var text = new byte[length];
        return ReadProcessMemory(h, buffer, text, text.Length, out _) ? Encoding.Unicode.GetString(text) : null;
    }

    const int QueryInformation = 0x0400, VmRead = 0x0010, QueryLimited = 0x1000, MoreData = 234;

    [StructLayout(LayoutKind.Sequential)]
    struct RmUniqueProcess { public int Pid; public System.Runtime.InteropServices.ComTypes.FILETIME Started; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string App;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
        public int Type;
        public int Status;
        public int Session;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process, int infoClass, byte[] info, int length, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, nint size, out nint read);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, char[] name, ref int size);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, string key);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[] names, uint apps, RmUniqueProcess[]? processes, uint services, string[]? serviceNames);
    [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint session, out uint need, ref uint have, [In, Out] RmProcessInfo[]? list, ref uint reasons);
}

/// <summary>The note the worktree sweep last said for each worktree it kept, kept in a file beside nst's state, so the producer and
/// every consumer main, each running a sweep of its own in its own process, say a kept worktree once and again only when why it is
/// kept changes, across sweeps and across nst processes.</summary>
public static class KeptNotes
{
    /// <summary>The file of the notes in the state folder state.</summary>
    public static string FileIn(string state) => Path.Combine(state, "worktree-notes.json");

    /// <summary>The key of the notes waiting for their tab, which no worktree path takes.</summary>
    const string Waiting = "@waiting";

    /// <summary>Posts note about the worktree at path to the tab to, a worker's parent label, for that tab's process to take, and says
    /// whether it did. With once, a note whose form, its numbers aside, was posted for path before, by any sweep of any process, is not
    /// posted again, so a note said, then another, then the first once more as the why flips back, is said once; a count or time that
    /// moves while a worker writes files does not make it new. A store that cannot be locked or read posts nothing and returns true,
    /// so the sweep that made the note still prints it, and a kept note is tried again on the next sweep.</summary>
    public static bool Post(string state, string path, string to, string note, bool once) => Change(state, notes =>
    {
        var key = Key(path);
        var form = Form(note);
        // A store an nst before order 247 wrote holds the last note as a string for each path.
        var said = notes[key] switch
        {
            JsonArray a => a,
            JsonValue v when v.TryGetValue<string>(out var last) => new JsonArray(Form(last)),
            _ => [],
        };
        if (once && said.Any(n => n is JsonValue s && s.TryGetValue<string>(out var f) && f == form)) return false;
        if (once) said.Add(form);
        notes[key] = said.DeepClone();
        var waiting = notes[Waiting] as JsonArray ?? [];
        waiting.Add(new JsonObject { ["to"] = to, ["note"] = note });
        notes[Waiting] = waiting.DeepClone();
        return true;
    }, locked: false);

    /// <summary>Takes out the notes posted to a tab mine names, oldest first, for that tab's process to say; none when the store cannot be read.</summary>
    public static IReadOnlyList<string> Take(string state, Func<string, bool> mine)
    {
        var taken = new List<string>();
        Change(state, notes =>
        {
            if (notes[Waiting] is not JsonArray waiting) return false;
            var left = new JsonArray();
            foreach (var item in waiting)
            {
                var to = item?["to"]?.GetValue<string>() ?? "";
                if (mine(to) && item?["note"]?.GetValue<string>() is { } note) taken.Add(note);
                else left.Add(item?.DeepClone());
            }
            if (taken.Count == 0) return false;
            notes[Waiting] = left;
            return true;
        }, locked: false);
        return taken;
    }

    /// <summary>A note with each run of digits as #, so a note that differs only in a count or a time has the form of the other.</summary>
    static string Form(string note) => System.Text.RegularExpressions.Regex.Replace(note, "[0-9]+", "#");

    /// <summary>Drops what was said for path, once the worktree is gone, so a later one there is said again.</summary>
    public static void Forget(string state, string path) => Change(state, notes => notes.Remove(Key(path)), locked: false);

    static string Key(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Replace('\\', '/').ToLowerInvariant();

    /// <summary>Runs change on the notes under a lock file other nst processes wait on, writing them back when it returns true; a store
    /// that cannot be locked or read within a few seconds counts as empty and is not written, so the note is said.</summary>
    static bool Change(string state, Func<JsonObject, bool> change, bool locked)
    {
        var file = FileIn(state);
        try
        {
            Directory.CreateDirectory(state);
            using var held = Lock(file + ".lock");
            if (held is null) return !locked;
            JsonObject notes;
            try { notes = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? [] : []; }
            catch (JsonException) { notes = []; }
            if (!change(notes)) return false;
            var temp = file + ".tmp";
            File.WriteAllText(temp, notes.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return !locked; }
    }

    static FileStream? Lock(string file)
    {
        for (var i = 0; i < 50; i++)
        {
            try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            // A lock file another process holds, or one it closed whose deletion is still pending, which Windows refuses as access
            // denied, is waited on; before order 247 the second fell through as an unreadable store, and its note was said again.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
        return null;
    }
}
