using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Nst;

/// <summary>One process in a snapshot of every process: its id, its parent's id and its exe name.</summary>
public sealed record ProcessEntry(long Id, long Parent, string Exe);

/// <summary>The programs a Windows process started that still run, found in a snapshot of every process.</summary>
[SupportedOSPlatform("windows")]
public static class ShellChildren
{
    /// <summary>The console hosts Windows starts beside a console program, which run for its whole life and are no program of its own.</summary>
    static readonly string[] ConsoleHosts = ["conhost.exe", "OpenConsole.exe"];

    /// <summary>Each running process other than a console host whose parent is pid, as its exe name and pid.</summary>
    /// <remarks>Windows reuses process ids, so a process older than pid's own process is not its child.</remarks>
    public static IReadOnlyList<string> Of(long pid)
    {
        DateTime born;
        try { using var parent = Process.GetProcessById((int)pid); born = parent.StartTime; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return []; }
        var found = new List<string>();
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == InvalidHandle) throw new InvalidOperationException($"cannot list the programs process {pid} runs (error {Marshal.GetLastPInvokeError()})");
        try
        {
            var entry = new Entry { Size = (uint)Marshal.SizeOf<Entry>() };
            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                if (entry.ParentId == pid && !ConsoleHosts.Contains(entry.ExeFile, StringComparer.OrdinalIgnoreCase) && StartedAfter(entry.ProcessId, born))
                    found.Add($"{entry.ExeFile} (pid {entry.ProcessId})");
        }
        finally { CloseHandle(snapshot); }
        return found;
    }

    /// <summary>Every process on this machine, as one snapshot of ids, parent ids and exe names.</summary>
    public static IReadOnlyList<ProcessEntry> Snapshot()
    {
        var found = new List<ProcessEntry>();
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == InvalidHandle) throw new InvalidOperationException($"cannot list this machine's processes (error {Marshal.GetLastPInvokeError()})");
        try
        {
            var entry = new Entry { Size = (uint)Marshal.SizeOf<Entry>() };
            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                found.Add(new(entry.ProcessId, entry.ParentId, entry.ExeFile));
        }
        finally { CloseHandle(snapshot); }
        return found;
    }

    /// <summary>The ids of the processes in snapshot below pid, other than console hosts: its children first, then theirs.</summary>
    /// <remarks>A child that started before its parent holds a reused parent id, and a loop of parent ids is walked once.</remarks>
    public static IReadOnlyList<long> Below(IReadOnlyList<ProcessEntry> snapshot, long pid, Func<long, (bool Runs, DateTime? Started)> born)
    {
        var (runs, started) = born(pid);
        if (!runs) return [];
        var children = snapshot.ToLookup(e => e.Parent);
        var visited = new HashSet<long> { pid };
        var found = new List<long>();
        var parents = new Queue<(long Id, DateTime? Started)>([(pid, started)]);
        while (parents.TryDequeue(out var parent))
            foreach (var child in children[parent.Id])
            {
                if (ConsoleHosts.Contains(child.Exe, StringComparer.OrdinalIgnoreCase) || !visited.Add(child.Id)) continue;
                var (alive, at) = born(child.Id);
                // A start time this user may not read counts, unguarded.
                if (!alive || parent.Started is { } p && at is { } c && c < p) continue;
                found.Add(child.Id);
                parents.Enqueue((child.Id, at));
            }
        return found;
    }

    /// <summary>The ids of the processes in snapshot above pid, its parent first, up to the first one that is gone or a console host.</summary>
    /// <remarks>A parent that started after its child holds a reused id, so the walk stops there; a loop of parent ids is walked once.</remarks>
    public static IReadOnlyList<long> Above(IReadOnlyList<ProcessEntry> snapshot, long pid, Func<long, (bool Runs, DateTime? Started)> born)
    {
        var byId = snapshot.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
        var found = new List<long>();
        var seen = new HashSet<long> { pid };
        var (_, started) = born(pid);
        for (var at = pid; byId.TryGetValue(at, out var entry) && seen.Add(entry.Parent) && byId.TryGetValue(entry.Parent, out var parent);)
        {
            if (ConsoleHosts.Contains(parent.Exe, StringComparer.OrdinalIgnoreCase)) break;
            var (alive, when) = born(parent.Id);
            if (!alive || started is { } c && when is { } p && p > c) break;
            found.Add(parent.Id);
            (at, started) = (parent.Id, when);
        }
        return found;
    }
    /// <summary>Whether process id runs, and when it started, or null when this user may not read that.</summary>
    public static (bool Runs, DateTime? Started) Born(long id)
    {
        try { using var process = Process.GetProcessById((int)id); return (true, process.StartTime); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return (false, null); }
        catch (System.ComponentModel.Win32Exception) { return (true, null); }
    }

    /// <summary>Whether process id still runs and started no earlier than born.</summary>
    static bool StartedAfter(uint id, DateTime born)
    {
        try { using var child = Process.GetProcessById((int)id); return child.StartTime >= born; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
        // A process this user may not inspect still runs; it counts, so nothing is typed into it.
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    const uint SnapProcess = 0x00000002;
    static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Entry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentId;
        public int PriorityBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32FirstW(IntPtr snapshot, ref Entry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32NextW(IntPtr snapshot, ref Entry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
}
