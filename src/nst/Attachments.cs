using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The files a line of his names outside the places nst may read, such as a picture in Downloads or one Orca saved under
/// AppData's Temp when he pasted it: each is copied under Home's tmp/attachments the moment the line is taken, and the line the
/// engine gets names the copy, so the producer and every consumer can read or look at it wherever he kept it.</summary>
/// <remarks>The copy is named by the time of his line and the file's own name, so taking the same line again, as every read of the
/// window does, finds the copy already there and copies nothing; a source deleted later, as Orca's paste files are, still leaves the
/// copy. A path to a file that is not there, or one that cannot be copied, stays in the line with nst's note of why, so the engine
/// tells him instead of guessing.</remarks>
public static partial class Attachments
{
    /// <summary>The folder under Home that the files his lines name are copied into, which git ignores where Home ignores its tmp.</summary>
    public static string Folder(string home) => Path.Combine(home, "tmp", "attachments");

    /// <summary>text, a line of his written at at, with each full path in it of a file outside this machine's work roots replaced by
    /// its copy under Home's attachments folder; text as it is when it names no such path or the machine file cannot be read.</summary>
    public static string Brought(string text, DateTime at)
    {
        // Most lines name no path, and those are passed through without reading the machine file.
        if (!Start().IsMatch(text)) return text;
        string home;
        IReadOnlyList<string> roots;
        try { (home, roots) = (AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory), WorkRoots.Read()); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { return text; }
        return Brought(text, at, home, roots);
    }

    /// <summary>text with each full path in it of a file outside roots replaced by its copy under home's attachments folder, named
    /// HHmmss_name by at; a path to a file that is missing, or that cannot be copied, keeps its place with a note saying so.</summary>
    public static string Brought(string text, DateTime at, string home, IReadOnlyList<string> roots)
    {
        var folder = Folder(home);
        var result = new StringBuilder();
        var done = 0;
        foreach (Match start in Start().Matches(text))
        {
            if (start.Index < done) continue;
            if (Found(text, start.Index, at, folder) is not { } found) continue;
            var (end, path, copy) = found;
            if (FileActions.Within(roots, Path.GetFullPath(path))) continue;
            result.Append(text, done, start.Index - done);
            result.Append(copy is { } brought ? Copied(path, brought) : $"{path} [nst: there is no such file, so nst could not copy it where you can read it]");
            done = end;
        }
        return done == 0 ? text : result.Append(text, done, text.Length - done).ToString();
    }

    /// <summary>The path that starts at from: where it ends, its text, and its copy's full path when the file or its copy is there,
    /// else null for the copy when it ends in a file's extension and is no folder; null when it is neither.</summary>
    static (int End, string Path, string? Copy)? Found(string text, int from, DateTime at, string folder)
    {
        var ends = Ends(text, from);
        foreach (var end in ends)
        {
            var path = text[from..end];
            var copy = Target(folder, at, path);
            if (File.Exists(path) || File.Exists(copy)) return (end, path, copy);
        }
        // A path that names no file is noted only when it reads as one, ending in an extension, and is not a folder.
        foreach (var end in ends.OrderBy(e => e))
        {
            var path = text[from..end];
            if (Extension().IsMatch(path) && !Directory.Exists(path)) return (end, path, null);
        }
        return null;
    }

    /// <summary>The places after from where a path in text may end, the longest first: the end of its line, before a space, and
    /// right after a file's extension, as before a Korean particle written onto it; trailing punctuation is left out of each.</summary>
    static List<int> Ends(string text, int from)
    {
        var limit = from + 3;
        while (limit < text.Length && text[limit] is not ('\r' or '\n' or '"' or '<' or '>' or '|' or '?' or '*' or ':')) limit++;
        var ends = new SortedSet<int>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
        for (var e = from + 3; e <= limit; e++)
        {
            var edge = e == limit || char.IsWhiteSpace(text[e]) || (!IsPathChar(text[e]) && Extension().IsMatch(text[from..e]));
            if (!edge) continue;
            var end = e;
            while (end > from + 3 && text[end - 1] is '.' or ',' or ';' or ')' or ']' or '}' or '\'' or '`') end--;
            ends.Add(end);
        }
        return [.. ends];
    }

    static bool IsPathChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '\\' or '/';

    /// <summary>The copy of path under folder for a line written at at: HHmmss_ and the file's own name.</summary>
    static string Target(string folder, DateTime at, string path) =>
        Path.Combine(folder, at.ToString("HHmmss", CultureInfo.InvariantCulture) + "_" + Path.GetFileName(path.TrimEnd('\\', '/')));

    /// <summary>The copy's path, made now when it is not there yet, or path with nst's note when it cannot be copied.</summary>
    static string Copied(string path, string copy)
    {
        if (File.Exists(copy)) return copy;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(path, copy);
            return copy;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Two takes of one line may copy at once; the one that lost finds the copy the other made.
            return File.Exists(copy) ? copy : $"{path} [nst could not copy it where you can read it: {ChatWindow.Line(e.Message)}]";
        }
    }

    /// <summary>Where a full Windows path starts: a drive letter, a colon and a slash, not inside a word.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9_])[A-Za-z]:[\\/]")]
    private static partial Regex Start();

    /// <summary>A path ending in a file's extension.</summary>
    [GeneratedRegex(@"[^\\/.]\.[A-Za-z0-9]{1,5}$")]
    private static partial Regex Extension();
}
