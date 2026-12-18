using System.Diagnostics;
using System.Runtime.CompilerServices;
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
            // The managed assemblies are extracted at start with them, so a session that loads one late, as recall loads ONNX Runtime
            // at its first line, reads it from its own extraction and not from the exe's path, which a later install fills with
            // another nst: read from there, every recall of that session failed to load Microsoft.ML.OnnxRuntime.
            var (code, o, e) = Proc.Run("dotnet", ["publish", project, "-c", "Release", "-r", RuntimeInformation.RuntimeIdentifier,
                "--self-contained", "false", "-p:PublishSingleFile=true", "-p:IncludeAllContentForSelfExtract=true", "-o", built], Path.GetDirectoryName(Path.GetFullPath(project)));
            if (code != 0)
            {
                output.WriteLine($"dotnet publish {project} failed with exit {code}: {string.Join('\n', (o + e).Trim().Split('\n').TakeLast(5))}");
                return 1;
            }
            // The new nst is started, then its exe moved away, as the next install moves a running nst, and only then loads ONNX
            // Runtime, so an nst whose sessions could not recall is never installed.
            if (Probed(Path.Combine(built, ExeName)) is { } failed)
            {
                output.WriteLine($"the nst built could not load ONNX Runtime once its exe was moved away while it ran ({failed}); nothing was installed");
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
            foreach (var line in Prune(bin)) output.WriteLine(line);
            foreach (var line in SweepExtractions()) output.WriteLine(line);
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

    /// <summary>How many of the nst exes installs replaced are kept beside nst.exe as nst.exe.bak-HHmm, newest first.</summary>
    const int Backups = 5;

    /// <summary>Deletes all but the Backups newest backups an install keeps in bin, so going back stays one rename while the backups,
    /// one per install, never fill the disk; returns a line saying how many went, or none when none did. Only nst.exe.bak-* is
    /// touched, never a copy named otherwise by hand.</summary>
    static IReadOnlyList<string> Prune(string bin)
    {
        var old = new DirectoryInfo(bin).GetFiles(ExeName + ".bak-*").OrderByDescending(f => f.LastWriteTimeUtc).Skip(Backups).ToList();
        var gone = 0;
        foreach (var f in old)
            try { f.Delete(); gone++; }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return gone == 0 ? [] : [$"deleted {gone} older backups {ExeName}.bak-* in {bin}, keeping the {Backups} newest"];
    }

    /// <summary>How old a folder of the single-file extraction must be before the sweep tries it, so a start extracting now is left alone.</summary>
    static readonly TimeSpan ExtractionAge = TimeSpan.FromMinutes(10);

    /// <summary>Deletes the folders the .NET host extracted older nst exes into, under DOTNET_BUNDLE_EXTRACT_BASE_DIR or the temp
    /// folder's .net, nst: one per exe installed, each the size of nst, which no install removed. A folder goes only when it can be
    /// renamed aside first, which Windows refuses while any process has a file of it loaded or open, so the folder a running nst or
    /// session loads from stays; the newest stays too, as the exe just installed was started from it. An exe that starts later from
    /// a folder gone extracts it again. Returns a line saying how many went and how many stayed in use.</summary>
    static IReadOnlyList<string> SweepExtractions()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var at = Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR") is { Length: > 0 } b ? b : Path.Combine(Path.GetTempPath(), ".net");
        var root = new DirectoryInfo(Path.Combine(at, Path.GetFileNameWithoutExtension(ExeName)));
        if (!root.Exists) return [];
        var (gone, used) = (0, 0);
        try
        {
            var all = root.GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).ToList();
            var newest = all.FirstOrDefault(d => !d.Name.EndsWith(".gone", StringComparison.Ordinal));
            foreach (var dir in all.Where(d => d != newest))
            {
                var aside = dir.FullName.EndsWith(".gone", StringComparison.Ordinal) ? dir.FullName : null;
                if (aside is null)
                {
                    if (DateTime.UtcNow - dir.CreationTimeUtc < ExtractionAge) continue;
                    aside = $"{dir.FullName}.{Guid.NewGuid():N}.gone";
                    try { Directory.Move(dir.FullName, aside); }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException) { used++; continue; }
                }
                try { Directory.Delete(aside, recursive: true); gone++; }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return gone == 0 ? [] : [$"deleted {gone} folders older nst exes were extracted into under {root.FullName}, leaving {used} a running nst loads from and the newest"];
    }

    const string HoldName = ".nst-install";
    const int HoldWaitMs = 3000;
    const int ProbeWaitMs = 60000;

    /// <summary>The variable install sets on the nst it starts to probe, which then runs <see cref="Probe"/> and no action.</summary>
    public const string ProbeVariable = "NST_INSTALL_PROBE";

    /// <summary>What the probe the variable starts does: says ready, waits for a line, then loads ONNX Runtime and the tokenizer
    /// recall uses and prints their versions, ending 1 with the exception when they do not load.</summary>
    public static int Probe(TextReader input, TextWriter output)
    {
        output.WriteLine("ready");
        output.Flush();
        input.ReadLine();
        try
        {
            output.WriteLine(RecallAssemblies());
            return 0;
        }
        catch (Exception x)
        {
            output.WriteLine($"{x.GetType().Name}: {x.Message}");
            return 1;
        }
        finally { output.Flush(); }
    }

    /// <summary>Loads the assemblies recall loads late, each only when this method is compiled, inside Probe's try.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string RecallAssemblies()
    {
        using var options = new Microsoft.ML.OnnxRuntime.SessionOptions();
        var onnx = typeof(Microsoft.ML.OnnxRuntime.SessionOptions).Assembly.GetName();
        var tokens = typeof(Microsoft.ML.Tokenizers.SentencePieceTokenizer).Assembly.GetName();
        return $"{onnx.Name} {onnx.Version} and {tokens.Name} {tokens.Version} loaded";
    }

    /// <summary>Null when the nst at exe, started with the probe variable and then moved away while it runs, still loads what
    /// recall loads; else why not. The exe is back at exe when this returns.</summary>
    static string? Probed(string exe)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment[ProbeVariable] = "1";
        var away = $"{exe}.probed-{Guid.NewGuid():N}";
        using var probe = Process.Start(start) ?? throw new InvalidOperationException($"{exe} did not start");
        var errors = probe.StandardError.ReadToEndAsync();
        try
        {
            var ready = probe.StandardOutput.ReadLineAsync();
            if (!ready.Wait(ProbeWaitMs)) return $"it did not say ready within {ProbeWaitMs} ms";
            if (ready.Result != "ready") return $"it said {ready.Result ?? "nothing"} where ready was due";
            File.Move(exe, away);
            probe.StandardInput.WriteLine();
            probe.StandardInput.Close();
            var said = probe.StandardOutput.ReadToEndAsync();
            if (!probe.WaitForExit(ProbeWaitMs)) return $"it did not end within {ProbeWaitMs} ms";
            return probe.ExitCode == 0 ? null : $"{said.Result.Trim()} {errors.Result.Trim()}".Trim();
        }
        finally
        {
            if (!probe.HasExited) probe.Kill();
            probe.WaitForExit();
            if (File.Exists(away)) File.Move(away, exe);
        }
    }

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
