using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Nst;

/// <summary>The clipboard as a paste sees it: the picture it holds, as PNG bytes, or null when it holds none.</summary>
public interface IClipboard
{
    byte[]? Png();
}

/// <summary>A picture pasted into chat: saved as a PNG under Home's tmp/nst-paste, whose full path goes into the
/// owner's input in its place, as the Orca window does.</summary>
public static class Paste
{
    /// <summary>The folder under Home that pasted pictures are saved in, which git ignores where Home ignores its tmp.</summary>
    public static string Folder(string home) => Path.Combine(home, "tmp", "nst-paste");

    /// <summary>Saves the clipboard's picture as a PNG named for now in home's paste folder, made when missing, and returns its
    /// full path; null when the clipboard holds no picture.</summary>
    public static string? Save(IClipboard clipboard, string home, DateTime now)
    {
        if (clipboard.Png() is not { Length: > 0 } png) return null;
        var folder = Directory.CreateDirectory(Folder(home)).FullName;
        var file = Path.Combine(folder, now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".png");
        // Two pastes in one second keep both pictures.
        for (var n = 2; File.Exists(file); n++) file = Path.Combine(folder, $"{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{n}.png");
        File.WriteAllBytes(file, png);
        return file;
    }

    [NstAction("paste-image", "save the picture the clipboard holds as a PNG under Home's tmp/nst-paste and print its full path, for the chat input to put in the message in its place", 8)]
    public static int Run(TextWriter output)
    {
        if (!OperatingSystem.IsWindows()) { output.WriteLine("nst: paste-image reads the Windows clipboard"); return 1; }
        var home = AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory);
        if (Save(new WindowsClipboard(), home, DateTime.Now) is not { } file) { output.WriteLine("nst: the clipboard holds no picture"); return 1; }
        output.WriteLine(file);
        return 0;
    }
}

/// <summary>The Windows clipboard: its PNG format when an app put one there, else its device-independent bitmap made a PNG.</summary>
public sealed class WindowsClipboard : IClipboard
{
    const uint Dib = 8;

    public byte[]? Png()
    {
        // Another program may hold the clipboard open for a moment.
        for (var tries = 0; !OpenClipboard(IntPtr.Zero); tries++)
        {
            if (tries == 10) return null;
            Thread.Sleep(50);
        }
        try
        {
            var png = RegisterClipboardFormatW("PNG");
            if (png != 0 && IsClipboardFormatAvailable(png) && Bytes(png) is { } bytes) return bytes;
            return IsClipboardFormatAvailable(Dib) && Bytes(Dib) is { } dib ? Image.PngOfDib(dib) : null;
        }
        finally { CloseClipboard(); }
    }

    static byte[]? Bytes(uint format)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        var at = GlobalLock(handle);
        if (at == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[(int)GlobalSize(handle)];
            Marshal.Copy(at, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { GlobalUnlock(handle); }
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool OpenClipboard(IntPtr owner);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr GetClipboardData(uint format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint RegisterClipboardFormatW(string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GlobalLock(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalUnlock(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern UIntPtr GlobalSize(IntPtr handle);
}

/// <summary>Pictures as nst handles them: a device-independent bitmap made a PNG, and the media type of a picture file.</summary>
public static class Image
{
    /// <summary>The media type of a picture file by its first bytes, or null when it is no PNG, JPEG, GIF or WebP.</summary>
    public static string? MediaType(ReadOnlySpan<byte> head) =>
        head.StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : head.StartsWith((byte[])[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : head.StartsWith("GIF8"u8) ? "image/gif"
        : head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;

    /// <summary>A PNG of a packed device-independent bitmap of 24 or 32 bits a pixel, uncompressed or with bit fields; null for any other.</summary>
    public static byte[]? PngOfDib(byte[] dib)
    {
        if (dib.Length < 40) return null;
        var size = BinaryPrimitives.ReadInt32LittleEndian(dib);
        var width = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(4));
        var height = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(8));
        var bits = BinaryPrimitives.ReadInt16LittleEndian(dib.AsSpan(14));
        var compression = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(16));
        if (size < 40 || width <= 0 || height == 0 || bits is not (24 or 32) || compression is not (0 or 3)) return null;
        // Bit fields after a plain 40-byte header take three masks; the larger headers hold them inside.
        var pixels = size + (size == 40 && compression == 3 ? 12 : 0);
        var bottomUp = height > 0;
        height = Math.Abs(height);
        var stride = (width * bits / 8 + 3) & ~3;
        if (pixels + (long)stride * height > dib.Length) return null;
        var raw = new byte[(1 + width * 4) * height];
        for (var y = 0; y < height; y++)
        {
            var row = pixels + (bottomUp ? height - 1 - y : y) * stride;
            var to = y * (1 + width * 4);
            raw[to++] = 0;
            for (var x = 0; x < width; x++, to += 4)
            {
                var at = row + x * (bits / 8);
                (raw[to], raw[to + 1], raw[to + 2]) = (dib[at + 2], dib[at + 1], dib[at]);
                // A 24-bit picture has no alpha, and many 32-bit ones leave it zero, which would make the picture invisible.
                raw[to + 3] = 255;
            }
        }
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9]) = (8, 6);
        Chunk(png, "IHDR", header);
        using (var packed = new MemoryStream())
        {
            using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
            Chunk(png, "IDAT", packed.ToArray());
        }
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    static void Chunk(Stream png, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        var typed = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type, typed);
        data.CopyTo(typed, 4);
        png.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(typed));
        png.Write(number);
    }

    static uint Crc(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}
