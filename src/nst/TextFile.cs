using System.Text;

namespace Nst;

/// <summary>A text file as nst reads and changes it: its text, and the encoding and byte order mark it is saved back in,
/// so a change keeps every byte it does not touch.</summary>
/// <remarks>A file with a NUL byte and no UTF-16 or UTF-32 mark is binary, as git judges it; a file that is not valid in
/// its encoding is not text nst can keep whole. Either fails in one line.</remarks>
public sealed class TextFile
{
    public string Path { get; }
    public string Text { get; }
    readonly Encoding encoding;
    readonly byte[] mark;

    TextFile(string path, string text, Encoding encoding, byte[] mark) => (Path, Text, this.encoding, this.mark) = (path, text, encoding, mark);

    /// <summary>UTF-8 that writes no mark and refuses bytes that are not UTF-8.</summary>
    public static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // After Utf8, which it holds, since static fields start in the order they are written.
    static readonly (byte[] Mark, Encoding Encoding)[] Marks =
    [
        ([0xFF, 0xFE, 0x00, 0x00], new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true)),
        ([0x00, 0x00, 0xFE, 0xFF], new UTF32Encoding(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true)),
        ([0xEF, 0xBB, 0xBF], Utf8),
        ([0xFF, 0xFE], new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true)),
        ([0xFE, 0xFF], new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true)),
    ];

    /// <summary>The text file at path; a binary file, or one not valid in its encoding, fails naming it.</summary>
    public static TextFile Load(string path)
    {
        if (Directory.Exists(path)) throw new InvalidOperationException($"{path} is a folder, not a file");
        if (!File.Exists(path)) throw new InvalidOperationException($"{path} does not exist");
        var bytes = File.ReadAllBytes(path);
        var (mark, encoding) = Marks.FirstOrDefault(m => bytes.AsSpan().StartsWith(m.Mark));
        if (mark is null)
        {
            if (bytes.AsSpan().Contains((byte)0)) throw new InvalidOperationException($"{path} is a binary file (it holds a NUL byte); nst reads and changes text files only");
            (mark, encoding) = ([], Utf8);
        }
        try { return new TextFile(path, encoding.GetString(bytes, mark.Length, bytes.Length - mark.Length), encoding, mark); }
        catch (DecoderFallbackException)
        {
            throw new InvalidOperationException($"{path} is not valid {(mark.Length == 0 ? "UTF-8" : encoding.WebName)} text; nst reads and changes UTF-8, UTF-16 and UTF-32 text files only");
        }
    }

    /// <summary>Writes text over this file in its own encoding and mark.</summary>
    public void Save(string text) => File.WriteAllBytes(Path, [.. mark, .. encoding.GetBytes(text)]);

    /// <summary>Writes text over this file in its own encoding and mark through a temporary file beside it that then replaces it, as
    /// ListLock.Replace does, so no reader ever sees the file half written.</summary>
    public void Replace(string text) => ListLock.Replace(Path, [.. mark, .. encoding.GetBytes(text)]);

    /// <summary>The line end most of this file's lines end with: CRLF, LF or CR; null when no line ends.</summary>
    public string? Ending => EndingOf(Text);

    /// <summary>The line end most of text's lines end with, CRLF winning a tie; null when no line ends.</summary>
    public static string? EndingOf(string text)
    {
        int crlf = 0, lf = 0, cr = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') { crlf++; i++; }
            else if (text[i] == '\n') lf++;
            else if (text[i] == '\r') cr++;
        }
        if (crlf + lf + cr == 0) return null;
        return crlf >= lf && crlf >= cr ? "\r\n" : lf >= cr ? "\n" : "\r";
    }

    /// <summary>text with every line end, CRLF, LF or CR, made ending.</summary>
    public static string WithEnding(string text, string ending) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", ending);

    /// <summary>Each line of text as where it starts and its length without its end; a CRLF, LF or CR ends a line, and text after the last end is a line too.</summary>
    public static List<(int Start, int Length)> Lines(string text)
    {
        var lines = new List<(int, int)>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\n' or '\r')) continue;
            lines.Add((start, i - start));
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            start = i + 1;
        }
        if (start < text.Length) lines.Add((start, text.Length - start));
        return lines;
    }

    /// <summary>The number, from 1, of the line the character at index of text is on.</summary>
    public static int LineAt(string text, int index)
    {
        var line = 1;
        for (var i = 0; i < index && i < text.Length; i++)
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))) line++;
        return line;
    }
}
