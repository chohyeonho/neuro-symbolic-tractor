using System.Text;

namespace Nst;

/// <summary>How every nst process opens an agent session's transcript under the agents' transcripts folder: a write shares the file
/// for reading and removal, not for another write, and retries a few times when another process still holds it in a way it cannot share; a read
/// shares it for reading, writing and removal, never as File.ReadAllLines or ReadAllText do, which share it for reading alone.</summary>
/// <remarks>The producer's sweep read a running consumer main's transcript with File.ReadLines, which shares for reading only, while
/// that main appended its next line; the append threw a sharing IOException, the main's process ended on it and its tab fell back to
/// a shell prompt (order 141).</remarks>
public static class TranscriptFile
{
    /// <summary>What a reader lets every other process do with the file while it reads.</summary>
    public const FileShare Readers = FileShare.ReadWrite | FileShare.Delete;

    /// <summary>What a writer lets every other process do with the file while it writes: read and remove it, never write it, so a
    /// second writer waits on the first, as a held file, and two appends never land on the same end of the file over each other.</summary>
    /// <remarks>An append opens at the file's end and writes there: two writers open together could write at one end, the later over
    /// the earlier, and leave the rest of a line as a line of its own that begins mid-record, such as with 'o'; a consumer main's start
    /// ended on such a first byte when it was reopened after order 248, and its transcript's lines are now read past one.</remarks>
    const FileShare Writing = FileShare.Read | FileShare.Delete;

    /// <summary>How many times a write is tried while the file is held, and how long it waits between tries.</summary>
    const int Tries = 5, PauseMs = 100;

    static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>Whether e is Windows' sharing or lock violation, another process holding the file.</summary>
    public static bool Held(IOException e) => (e.HResult & 0xFFFF) is 32 or 33;

    /// <summary>Appends text to file, made when missing, trying again while another process holds it; a sharing IOException after the
    /// last try, and any other IOException, is thrown, for the caller to keep the text or log it.</summary>
    public static void Append(string file, string text) => Write(file, FileMode.Append, text);

    /// <summary>Writes file whole as text, as an empty new transcript, trying again while another process holds it.</summary>
    public static void Create(string file, string text = "") => Write(file, FileMode.Create, text);

    static void Write(string file, FileMode mode, string text)
    {
        var bytes = Utf8.GetBytes(text);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(file, mode, FileAccess.Write, Writing);
                stream.Write(bytes, 0, bytes.Length);
                return;
            }
            catch (IOException e) when (Held(e) && attempt < Tries) { Thread.Sleep(PauseMs); }
        }
    }

    /// <summary>The lines of file, read at once and shared with every writer; a sharing IOException is tried again as a write is.</summary>
    public static IReadOnlyList<string> Lines(string file)
    {
        var lines = new List<string>();
        using var reader = new StringReader(Text(file));
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines;
    }

    /// <summary>The first line of file, or null when it has none, reading no further.</summary>
    public static string? First(string file)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, Readers);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadLine();
            }
            catch (IOException e) when (Held(e) && attempt < Tries) { Thread.Sleep(PauseMs); }
        }
    }

    /// <summary>The whole text of file, shared with every writer.</summary>
    public static string Text(string file)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, Readers);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (IOException e) when (Held(e) && attempt < Tries) { Thread.Sleep(PauseMs); }
        }
    }
}
