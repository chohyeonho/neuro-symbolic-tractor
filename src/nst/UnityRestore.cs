using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace Nst;

/// <summary>Restores a Unity checkout's NuGet packages from its Assets/packages.config into Assets/Packages, the folder
/// NuGetForUnity fills and a project's rules keep out of git, so a fresh checkout compiles under the hidden editor.</summary>
/// <remarks>NuGetForUnity restores inside the editor only once its own editor scripts run, and an editor whose first compile
/// fails for want of those packages never runs them; NuGetForUnity's own answer outside the editor is its command-line tool,
/// NuGetForUnity.Cli, whose restore reads the same packages.config and NuGet.config and writes the same Assets/Packages. nst
/// installs that tool once under its own state at the version pinned here, so no machine-wide tool and no file in the checkout
/// is touched but Assets/Packages.</remarks>
public static partial class UnityActions
{
    /// <summary>NuGetForUnity's command-line tool on NuGet, at the version of the NuGetForUnity Dojuck's Packages/manifest.json
    /// names (v4.5.0), so the restore outside the editor is the one the editor's package would do.</summary>
    const string NugetCli = "NuGetForUnity.Cli";
    const string NugetCliVersion = "4.5.0";

    /// <summary>The environment nst starts NuGetForUnity.Cli with, in order that the pinned tool, built for .NET 9, runs on a
    /// machine that has only a newer .NET runtime: DOTNET_ROLL_FORWARD=Major lets it run on the next higher major version installed,
    /// such as .NET 10, when its own is missing, set for that process alone so nothing machine-wide changes.</summary>
    static readonly Dictionary<string, string?> CliRollForward = new() { ["DOTNET_ROLL_FORWARD"] = "Major" };

    /// <summary>How long an editor nst ends may take to go, so the next start finds the checkout free.</summary>
    const int EndWaitMs = 30_000;

    [NstAction("unity-restore", "restore a Unity checkout's NuGet packages from its Assets/packages.config into Assets/Packages, as NuGetForUnity does, through NuGetForUnity's own command-line tool NuGetForUnity.Cli 4.5.0, which nst installs once under its state: checkout is the Unity project's folder, a full path; an editor nst started on the checkout whose pipeline server is not up, as one stopped by the compile errors of the missing packages, is ended first, so the next unity-test starts one that compiles them; prints the tool's output and any package still missing", 8)]
    public static int Restore(TextWriter output, string checkout)
    {
        if (!OperatingSystem.IsWindows()) { output.WriteLine("unity-restore runs only on Windows, where the hidden editor starts"); return 1; }
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkout));
        if (!File.Exists(PackagesConfig(project))) { output.WriteLine($"{project} has no Assets/packages.config, so it has no NuGet package to restore"); return 1; }
        var deadline = Deadline();

        foreach (var pid in NstEditors(project))
        {
            if (Up(project) is { } up && up.Pid == pid)
            {
                output.WriteLine($"the editor nst started on {project} (pid {pid}) has its pipeline server up, so it is left running; call unity-recompile after this restore");
                continue;
            }
            try
            {
                using var editor = Process.GetProcessById(pid);
                editor.Kill(entireProcessTree: true);
                editor.WaitForExit(EndWaitMs);
                output.WriteLine($"ended the editor nst started on {project} (pid {pid}), whose pipeline server was not up, so the next unity-test starts one that compiles the restored packages");
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                output.WriteLine($"the editor nst started on {project} (pid {pid}) could not be ended: {e.Message}");
                return 1;
            }
        }
        if (Up(project) is null && Held(project))
            output.WriteLine($"a Unity editor nst did not start holds {LockFile(project)}; the restore goes on, and that editor imports the packages once it refreshes");

        if (NugetCliExe(output, deadline) is not { } cli) return 1;
        int code;
        string said, err;
        try { (code, said, err) = Proc.Run(cli, ["restore", project], project, Left(deadline), env: CliRollForward); }
        catch (InvalidOperationException e) { output.WriteLine($"the restore did not finish: {e.Message}"); return 1; }
        output.WriteLine($"{cli} restore {project} ended {code}");
        foreach (var line in (said + "\n" + err).ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0)) output.WriteLine($"  {line.TrimEnd()}");

        var missing = MissingNuget(project);
        if (missing.Count > 0) { output.WriteLine($"Assets/Packages still lacks {string.Join(", ", missing)}"); return 1; }
        output.WriteLine($"every package Assets/packages.config names is in {Path.Combine(project, "Assets", "Packages")}");
        return code == 0 ? 0 : 1;
    }

    /// <summary>The NuGetForUnity.Cli program nst keeps under its state, installed there with dotnet tool install at the pinned
    /// version when it is not yet; null after printing why when it cannot be.</summary>
    static string? NugetCliExe(TextWriter output, DateTime deadline)
    {
        var folder = Path.Combine(StateDir(), "tools", $"nugetforunity-{NugetCliVersion}");
        var exe = Path.Combine(folder, "nugetforunity.exe");
        if (File.Exists(exe)) return exe;
        try
        {
            var (code, said, err) = Proc.Run("dotnet", ["tool", "install", NugetCli, "--version", NugetCliVersion, "--tool-path", folder], null, Left(deadline));
            if (code != 0 || !File.Exists(exe))
            {
                output.WriteLine($"dotnet tool install {NugetCli} {NugetCliVersion} into {folder} ended {code} without {exe}:");
                foreach (var line in (said + "\n" + err).ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0)) output.WriteLine($"  {line.TrimEnd()}");
                return null;
            }
        }
        catch (InvalidOperationException e) { output.WriteLine($"dotnet tool install {NugetCli} {NugetCliVersion} did not finish: {e.Message}"); return null; }
        output.WriteLine($"installed {NugetCli} {NugetCliVersion} into {folder}");
        return exe;
    }

    /// <summary>The time left before the deadline, at least a second, for a program nst waits on.</summary>
    static int Left(DateTime deadline) => (int)Math.Max(1000, (deadline - DateTime.UtcNow).TotalMilliseconds);

    static string PackagesConfig(string project) => Path.Combine(project, "Assets", "packages.config");

    /// <summary>The packages Assets/packages.config names whose folder, id.version as NuGetForUnity names it, Assets/Packages does
    /// not hold; none when the checkout has no packages.config or it cannot be read.</summary>
    static List<string> MissingNuget(string project)
    {
        XDocument config;
        try { config = XDocument.Load(PackagesConfig(project)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException) { return []; }
        return config.Root?.Elements("package")
            .Select(p => $"{(string?)p.Attribute("id")}.{(string?)p.Attribute("version")}")
            .Where(name => !Directory.Exists(Path.Combine(project, "Assets", "Packages", name)))
            .ToList() ?? [];
    }

    /// <summary>Says to run unity-restore when the checkout's packages.config names packages Assets/Packages lacks, as on a fresh
    /// checkout, whose packages built on them then fail to compile.</summary>
    static void NugetHint(TextWriter output, string project)
    {
        if (MissingNuget(project) is not { Count: > 0 } missing) return;
        output.WriteLine($"Assets/packages.config of {project} names {string.Join(", ", missing)}, which Assets/Packages does not hold, so the packages built on them do not compile: run unity-restore {project}, then this call again");
    }

    /// <summary>The Unity editors nst started on project: those whose command line opens it and logs to nst's log for it.</summary>
    static List<int> NstEditors(string project)
    {
        var opens = $"-projectPath \"{project}\"";
        var logs = $"-logFile \"{LogFile(project)}\"";
        var found = new List<int>();
        foreach (var process in Process.GetProcessesByName("Unity"))
            using (process)
            {
                var line = CommandLine(process.Id);
                if (line.Contains(opens, StringComparison.OrdinalIgnoreCase) && line.Contains(logs, StringComparison.OrdinalIgnoreCase)) found.Add(process.Id);
            }
        return found;
    }

    /// <summary>A process's command line, read with NtQueryInformationProcess, or empty when it cannot be read.</summary>
    internal static string CommandLine(int pid)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return "";
        try
        {
            NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out var size);
            if (size <= 0) return "";
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out _) != 0) return "";
                // The buffer starts with a UNICODE_STRING: its length in bytes, its capacity, then a pointer to the text within the buffer.
                var bytes = (ushort)Marshal.ReadInt16(buffer);
                var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return Marshal.PtrToStringUni(text, bytes / 2) ?? "";
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { CloseHandle(handle); }
    }

    const uint QueryLimitedInformation = 0x1000;
    const int ProcessCommandLineInformation = 60;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int informationClass, IntPtr information, int length, out int returned);
}
