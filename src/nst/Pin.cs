using System.Security.Cryptography;

namespace Nst;

/// <summary>Downloads that trust only pinned bytes: every outside file nst installs is checked against a SHA-256 in the settings.</summary>
public static class Pin
{
    /// <summary>Why the bytes are refused, or null when their SHA-256 is the pinned one.</summary>
    public static string? Refusal(byte[] bytes, string name, string pinned)
    {
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return sha == pinned ? null : $"refused {name}: its SHA-256 {sha} is not the pinned one";
    }

    /// <summary>Downloads url to path unless path is there, refusing bytes whose SHA-256 is not pinned; returns the refusal or null.</summary>
    public static string? Fetch(string url, string pinned, string path)
    {
        if (File.Exists(path)) return null;
        using var http = new HttpClient();
        var bytes = http.GetByteArrayAsync(url).GetAwaiter().GetResult();
        if (Refusal(bytes, Path.GetFileName(path), pinned) is { } refusal) return refusal;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".partial", bytes);
        File.Move(path + ".partial", path, overwrite: true);
        return null;
    }
}
