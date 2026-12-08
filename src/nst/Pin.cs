using System.Security.Cryptography;

namespace Nst;

/// <summary>Downloads that trust only pinned bytes: every outside file nst installs is checked against a SHA-256 in the settings.</summary>
public static class Pin
{
    /// <summary>A file nst installs: where it comes from, the SHA-256 its bytes must have, and where it goes.</summary>
    public sealed record Pinned(string Url, string Sha, string Path);

    public static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Why the bytes are refused, or null when their SHA-256 is the pinned one.</summary>
    public static string? Refusal(byte[] bytes, string name, string pinned) =>
        Sha(bytes) is var sha && sha == pinned ? null : $"refused {name}: its SHA-256 {sha} is not the pinned one";

    /// <summary>The bytes at url, for the caller to check with Refusal; a failed download names the url.</summary>
    public static byte[] Download(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(Settings.Positive("DownloadTimeoutMs")) };
        try { return http.GetByteArrayAsync(url).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        { throw new InvalidOperationException($"downloading {url} failed: {e.Message}", e); }
    }

    /// <summary>Whether path holds bytes whose SHA-256 is the pinned one.</summary>
    public static bool Holds(string path, string pinned)
    {
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream)) == pinned;
    }

    /// <summary>Downloads every file whose path does not already hold its pinned bytes, and writes them only when all of them
    /// are the pinned bytes; returns the first refusal, or null.</summary>
    /// <remarks>A refusal writes nothing, so a set of files is never left half replaced by bytes nobody pinned.</remarks>
    public static string? Fetch(IReadOnlyList<Pinned> files, Func<string, byte[]> download)
    {
        var fetched = new List<(Pinned File, byte[] Bytes)>();
        foreach (var file in files.Where(f => !Holds(f.Path, f.Sha)))
        {
            var bytes = download(file.Url);
            if (Refusal(bytes, Path.GetFileName(file.Path), file.Sha) is { } refusal) return refusal;
            fetched.Add((file, bytes));
        }
        foreach (var (file, bytes) in fetched)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);
            var partial = $"{file.Path}.partial-{Guid.NewGuid():N}"; // one per run, so two installs never share it
            File.WriteAllBytes(partial, bytes);
            File.Move(partial, file.Path, overwrite: true);
        }
        return null;
    }
}
