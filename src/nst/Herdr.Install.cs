using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Nst;

/// <summary>Herdr's pinned install: the release built for this machine, its download, the checked swap that places it and
/// the stamp that finds a damaged or changed install.</summary>
public sealed partial class Herdr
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
}
