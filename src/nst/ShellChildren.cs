using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Nst;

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

    /// <summary>The ids of every running process below pid, other than console hosts: its children first, then theirs, in one snapshot.</summary>
    /// <remarks>Each process counts only when it started no earlier than its parent, since Windows reuses process ids.</remarks>
    public static IReadOnlyList<long> Descendants(long pid)
    {
        var entries = new List<(uint Id, uint Parent)>();
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == InvalidHandle) throw new InvalidOperationException($"cannot list the programs process {pid} runs (error {Marshal.GetLastPInvokeError()})");
        try
        {
            var entry = new Entry { Size = (uint)Marshal.SizeOf<Entry>() };
            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                if (!ConsoleHosts.Contains(entry.ExeFile, StringComparer.OrdinalIgnoreCase)) entries.Add((entry.ProcessId, entry.ParentId));
        }
        finally { CloseHandle(snapshot); }
        var found = new List<long>();
        var parents = new Queue<long>([pid]);
        while (parents.TryDequeue(out var parent))
        {
            DateTime born;
            try { using var process = Process.GetProcessById((int)parent); born = process.StartTime; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { continue; }
            foreach (var (id, _) in entries.Where(e => e.Parent == parent && e.Id != parent && !found.Contains(e.Id) && StartedAfter(e.Id, born)))
            {
                found.Add(id);
                parents.Enqueue(id);
            }
        }
        return found;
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
