using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Nst;

/// <summary>nst published as one exe into bin, with bin on the user PATH read by readPath and written by writePath.</summary>
public sealed class NstInstall(string bin, Func<string> readPath, Action<string> writePath)
{
    static string ExeName => OperatingSystem.IsWindows() ? "nst.exe" : "nst";

    [NstAction("install", "publish nst as one exe into the folder the settings name and put that folder on the user PATH", 8)]
    public static int Run(TextWriter output)
    {
        // The installed nst reads the machine file, so it gets what nst knows, and the owner the lines for what only he knows, first.
        if (!MachineSetup.Complete(Settings.Full(Settings.Value("MachineFile")), output)) return 1;
        var bin = Settings.Full(Settings.Value("NstBin"));
        if (!OperatingSystem.IsWindows())
            return new NstInstall(bin, () => Environment.GetEnvironmentVariable("PATH") ?? "", _ => output.WriteLine(ExportLine(bin)))
                .Into(output, Settings.Value("NstProject"));
        return new NstInstall(bin, UserPath, SetUserPath).Into(output, Settings.Value("NstProject"));
    }

    /// <summary>The installed nst exe the settings name, or null when none is installed there.</summary>
    public static string? Installed()
    {
        var exe = Path.Combine(Settings.Full(Settings.Value("NstBin")), ExeName);
        return File.Exists(exe) ? exe : null;
    }

    /// <summary>When the installed nst was installed, as install stamps its exe, or null when none is installed.</summary>
    public static DateTimeOffset? InstalledAt() => Installed() is { } exe ? new DateTimeOffset(File.GetLastWriteTimeUtc(exe), TimeSpan.Zero) : null;

    /// <summary>The POSIX shell line that puts bin first on PATH, for a shell profile, with bin single-quoted whatever it holds.</summary>
    public static string ExportLine(string bin) => $"export PATH='{bin.Replace("'", "'\\''")}':\"$PATH\"";

    /// <summary>Publishes project as one exe into bin, puts bin on the PATH unless it is there, and prints the exe's path.</summary>
    public int Into(TextWriter output, string project)
    {
        var built = $"{bin}.partial-{Guid.NewGuid():N}";
        var exe = Path.Combine(bin, ExeName);
        try
        {
            // The SDK is picked by the global.json above the working folder, so publish runs from the project's folder, never the caller's.
            // Native libraries ride inside the exe: only the exe is installed, and Windows carries an onnxruntime.dll of its own in
            // System32 that nst would load instead of its own and crash in.
            var (code, o, e) = Proc.Run("dotnet", ["publish", project, "-c", "Release", "-r", RuntimeInformation.RuntimeIdentifier,
                "--self-contained", "false", "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-o", built], Path.GetDirectoryName(Path.GetFullPath(project)));
            if (code != 0)
            {
                output.WriteLine($"dotnet publish {project} failed with exit {code}: {string.Join('\n', (o + e).Trim().Split('\n').TakeLast(5))}");
                return 1;
            }
            Directory.CreateDirectory(bin);
            // A start's sweep or another install would delete this install's backup, so bin is held until the install ends.
            FileStream? held = null;
            if (!Wait.Until(() => (held = Hold(bin)) is not null, HoldWaitMs))
            {
                output.WriteLine($"another nst install or start holds {Path.Combine(bin, HoldName)}; nothing was changed");
                return 1;
            }
            using var holding = held;
            // Windows will not overwrite an exe that is running, such as the nst doing this, but lets it be renamed.
            foreach (var stale in Directory.GetFiles(bin, ExeName + ".old-*").Concat(Directory.GetFiles(bin, ExeName + ".new-*"))) TryDelete(stale);
            // The new exe is moved into bin first, so a failed move leaves the old nst working.
            var fresh = $"{exe}.new-{Guid.NewGuid():N}";
            File.Move(Path.Combine(built, ExeName), fresh);
            string? aside = null;
            try
            {
                if (File.Exists(exe))
                {
                    // Each install keeps the nst it replaces as nst.exe.bak-HHmm, so going back is one rename.
                    File.Copy(exe, $"{exe}.bak-{DateTime.Now:HHmm}", overwrite: true);
                    var old = $"{exe}.old-{Guid.NewGuid():N}";
                    File.Move(exe, old);
                    aside = old;
                }
                File.Move(fresh, exe);
                // The exe carries the time it was installed, not the time it was built, so a session started in between counts as older.
                File.SetLastWriteTimeUtc(exe, DateTime.UtcNow);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                if (aside is not null) File.Move(aside, exe);
                TryDelete(fresh);
                output.WriteLine($"the new nst could not replace {exe} ({x.Message}); the old one stays");
                return 1;
            }
            // The old exe goes only once the PATH holds bin, so a PATH that cannot be written leaves the old nst as it was.
            try
            {
                var path = readPath();
                if (!OnPath(path, bin)) writePath(path.Length == 0 ? bin : path.TrimEnd(Path.PathSeparator) + Path.PathSeparator + bin);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
            {
                // The new nst may be running, which Windows lets be renamed but not deleted; the next nst start deletes it.
                var rejected = $"{exe}.old-{Guid.NewGuid():N}";
                File.Move(exe, rejected);
                if (aside is not null) File.Move(aside, exe);
                TryDelete(rejected);
                output.WriteLine($"the PATH could not be written ({x.Message}); {(aside is null ? "no nst was installed" : "the old nst stays")}");
                return 1;
            }
            if (aside is not null) TryDelete(aside);
        }
        finally
        {
            try { if (Directory.Exists(built)) Directory.Delete(built, recursive: true); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
        output.WriteLine(exe);
        return 0;
    }

    /// <summary>Whether folder is one of path's entries, matched as Windows matches paths there, %VARIABLE% expanded.</summary>
    public static bool OnPath(string path, string folder)
    {
        static string Norm(string p) => Path.TrimEndingDirectorySeparator(Environment.ExpandEnvironmentVariables(p.Trim().Trim('"')));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.Split(Path.PathSeparator).Any(p => p.Trim().Length > 0 && string.Equals(Norm(p), Norm(folder), cmp));
    }

    /// <summary>Deletes the old exes an install left beside the running nst at exe, which Windows kept while that nst ran.</summary>
    /// <remarks>An nst exe run from anywhere else, as dotnet runs it in a build folder, deletes nothing.</remarks>
    public static void Sweep(string? exe)
    {
        if (exe is null || !Path.GetFileName(exe).Equals(ExeName, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return;
        // An install in progress holds the folder: until it ends, its backup is the only copy of the old nst.
        using var held = Hold(Path.GetDirectoryName(exe)!);
        if (held is null) return;
        try { foreach (var old in Directory.GetFiles(Path.GetDirectoryName(exe)!, Path.GetFileName(exe) + ".old-*")) TryDelete(old); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    const string HoldName = ".nst-install";
    const int HoldWaitMs = 3000;

    /// <summary>The file in bin whose exclusive handle holds bin for one install or one sweep, or null while another holds it.</summary>
    /// <remarks>The file goes when its handle closes, so a folder no install or start is using holds only its exes.</remarks>
    static FileStream? Hold(string bin)
    {
        try { return new FileStream(Path.Combine(bin, HoldName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return null; }
    }

    static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The user PATH as the registry holds it, with any %VARIABLE% left unexpanded.</summary>
    static string UserPath()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        return key?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
    }

    /// <summary>Writes the user PATH as an expandable string, as Windows keeps it, and tells running programs it changed.</summary>
    static void SetUserPath(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using (var key = Registry.CurrentUser.CreateSubKey("Environment")) key.SetValue("Path", path, RegistryValueKind.ExpandString);
        // Explorer and terminals started from it read the new PATH only after this broadcast.
        SendMessageTimeout(new IntPtr(0xffff), 0x001A, IntPtr.Zero, "Environment", 0x0002, 5000, out _);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam, uint flags, uint timeoutMs, out IntPtr result);
}
