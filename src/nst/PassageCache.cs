using System.Security.Cryptography;
using System.Text;

namespace Nst;

/// <summary>The passage vectors the embedder made, kept in one file by the SHA-256 of the text the model read, so a passage is
/// embedded once across calls and processes.</summary>
/// <remarks>The file is a header (a mark and the vector width) and then records of the key, the vector and a check of both. A
/// call adds its records in one append, so processes that add at once do not cut into each other's records; a record whose check
/// fails ends the reading, and the file is dropped so the next call starts it again. Reading keeps only the asked keys, so the
/// file's size never weighs on memory, and a file past MaxRecords is dropped before it grows further. The file is a cache: any
/// failure to read or write it only makes the call embed again.</remarks>
public sealed class PassageCache(string path)
{
    const int Mark = 0x3143_5350;
    const int KeyBytes = 32;
    const int CheckBytes = 8;
    const int MaxRecords = 50_000;

    /// <summary>The key of the text the model reads, its prefix included.</summary>
    public static string Key(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The vectors the file holds for keys, by key.</summary>
    public Dictionary<string, float[]> Read(IReadOnlyCollection<string> keys)
    {
        var found = new Dictionary<string, float[]>(StringComparer.Ordinal);
        var wanted = keys.ToHashSet(StringComparer.Ordinal);
        var corrupt = false;
        try
        {
            if (!File.Exists(path)) return found;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            using var reader = new BinaryReader(file);
            if (file.Length < 8 || reader.ReadInt32() != Mark) { corrupt = true; return found; }
            var width = reader.ReadInt32();
            var size = KeyBytes + width * sizeof(float) + CheckBytes;
            var record = new byte[size];
            while (file.Length - file.Position >= size)
            {
                file.ReadExactly(record);
                var body = record.AsSpan(0, size - CheckBytes);
                if (!SHA256.HashData(body).AsSpan(0, CheckBytes).SequenceEqual(record.AsSpan(size - CheckBytes))) { corrupt = true; break; }
                var key = Convert.ToHexString(record, 0, KeyBytes);
                if (wanted.Contains(key)) found[key] = [.. System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(body[KeyBytes..])];
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return found; }
        if (corrupt) Drop();
        return found;
    }

    /// <summary>Adds the vectors to the file, starting it when missing and dropping it first when it holds MaxRecords.</summary>
    public void Add(IEnumerable<(string Key, float[] Vector)> vectors)
    {
        var list = vectors.ToList();
        if (list.Count == 0) return;
        var width = list[0].Vector.Length;
        var size = KeyBytes + width * sizeof(float) + CheckBytes;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && new FileInfo(path).Length > 8L + (long)MaxRecords * size) Drop();
            using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            var start = file.Position == 0;
            if (!start && !SameWidth(width)) return;
            var bytes = new byte[(start ? 8 : 0) + list.Count * size];
            var at = 0;
            if (start)
            {
                BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), Mark);
                BitConverter.TryWriteBytes(bytes.AsSpan(4, 4), width);
                at = 8;
            }
            foreach (var (key, vector) in list)
            {
                if (vector.Length != width) return;
                var record = bytes.AsSpan(at, size);
                Convert.FromHexString(key).CopyTo(record);
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(vector.AsSpan()).CopyTo(record[KeyBytes..]);
                SHA256.HashData(record[..(size - CheckBytes)]).AsSpan(0, CheckBytes).CopyTo(record[(size - CheckBytes)..]);
                at += size;
            }
            file.Write(bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    bool SameWidth(int width)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new BinaryReader(file);
        return file.Length >= 8 && reader.ReadInt32() == Mark && reader.ReadInt32() == width;
    }

    void Drop()
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
