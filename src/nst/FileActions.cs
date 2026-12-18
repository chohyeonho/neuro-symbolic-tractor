using System.Globalization;
using System.Text;

namespace Nst;

/// <summary>Reading and changing text files: what a session riding only nst needs once search has found the place.</summary>
/// <remarks>Each action reaches only files under the work roots and the current folder, changes nothing inside a .git folder or
/// a worktree's .git file, which change only through the git actions, reads and writes text only, keeps a
/// file's encoding and line ends, and prints under the trusted output caps; a change prints the file and its changed lines.</remarks>
public static class FileActions
{
    /// <summary>Lines a read may print, the line cap less the line kept for a failure's reason.</summary>
    public static readonly int MaxLines = Actions.MaxOutputLines - Actions.ReasonLines;

    /// <summary>Characters a read may print, the character cap less those kept for a failure's reason.</summary>
    public static readonly int MaxChars = Actions.MaxOutputChars - Actions.ReasonChars;

    /// <summary>Lines printed on each side of a single line asked for, as a search hit.</summary>
    public const int Around = 10;

    /// <summary>The places the actions may touch: the work roots and the current folder.</summary>
    public static IReadOnlyList<string> Places() => [.. WorkRoots.Read(), Environment.CurrentDirectory];

    /// <summary>The machine file key that lists the folders nst may only read: read, look and copy's from take them, nothing changes them.</summary>
    public const string ReadOnlyKey = "ReadOnlyRoots";

    /// <summary>The places nst may only read on this machine, of the user's home and the machine file the MachineFile setting names.</summary>
    public static IReadOnlyList<string> ReadOnlyPlaces() => ReadOnlyPlaces(Settings.Home, Settings.Machine());

    /// <summary>The places nst may only read: home's .codex/generated_images, where Codex saves the pictures its image_gen makes, so
    /// a session sees and brings in a Codex picture with no hand moving it first, and each folder machine's ReadOnlyRoots names.</summary>
    public static IReadOnlyList<string> ReadOnlyPlaces(string home, IReadOnlyDictionary<string, IReadOnlyList<string>> machine) =>
        [System.IO.Path.Combine(home, ".codex", "generated_images"),
            .. (machine.TryGetValue(ReadOnlyKey, out var list) ? list : []).Where(r => r.Trim().Length > 0).Select(Settings.Full)];

    /// <summary>The places a file may be read or looked at in, or copied from: those the actions may touch and those nst may only read.</summary>
    public static IReadOnlyList<string> Readable() => [.. Places(), .. ReadOnlyPlaces()];

    [NstAction("read", "print a text file's lines, numbered: lines is N-M, N- to the end, or N for line N with 10 lines around it, as a search hit; a file is never printed whole, so find the place with search first; a picture file (PNG, JPEG, GIF or WebP) comes to you as a picture, as look does; it reads the places nst may only read too, the user's home's .codex/generated_images where Codex saves its pictures and each folder the machine file's ReadOnlyRoots names", 6)]
    public static int Read(TextWriter output, string file, string lines = "") => Part(output, Readable(), file, lines, MaxLines, MaxChars);

    /// <summary>Prints the lines of file that lines names, as ReadIn does; with no lines it refuses, naming how many lines the file has.</summary>
    /// <remarks>Nothing is read whole: a session finds the place with search, then reads only the lines it needs.</remarks>
    public static int Part(TextWriter output, IReadOnlyList<string> places, string file, string lines, int maxLines, int maxChars)
    {
        // A picture has no lines; a session nst runs gets it as a picture from read itself, so only a caller outside nst lands here.
        if (Picture(Place(places, file)) is { } type)
            throw new InvalidOperationException($"{Shown(file)} is a {type} picture, not text: in a session nst runs, read or look hands it to the engine as a picture; Claude Code's own Read opens it as one too");
        if (lines.Trim().Length > 0) return ReadIn(output, places, file, lines, maxLines, maxChars);
        var count = TextFile.Lines(TextFile.Load(Place(places, file)).Text).Count;
        output.WriteLine($"nst read never prints a whole file ({Shown(file)} has {count} lines): find the place with nst search first, then pass N-M, or a hit line N");
        return 1;
    }

    [NstAction("edit", "replace the one place old text is in a text file with new text; refused when it is missing or there more than once, unless all is --all, which replaces every one; refused inside a repository's .git folder or on a worktree's .git file, naming the git action to use instead", 4)]
    public static int Edit(TextWriter output, string file, string old, string @new, string all = "") => EditIn(output, Places(), file, old, @new, all);

    [NstAction("write", "write a text file whole from standard input, making its folders; a file that exists keeps its encoding and line ends; refused inside a repository's .git folder or on a worktree's .git file, naming the git action to use instead", 6)]
    public static int Write(TextWriter output, string file) => WriteIn(output, Places(), file, StandardInput());

    [NstAction("move", "move or rename a text file; refused onto a file that exists unless overwrite is --overwrite; refused from or to a place inside a repository's .git folder or a worktree's .git file, naming the git action to use instead", 4)]
    public static int Move(TextWriter output, string from, string to, string overwrite = "") => MoveIn(output, Places(), from, to, overwrite);

    [NstAction("copy", "copy a file byte for byte, text or binary, such as a font or a picture, leaving from as it is, and print the bytes copied and the first 12 hex digits of its SHA-256: to is the new file, or a folder to copy into, its folders made when missing; refused onto a file that exists unless overwrite is --overwrite; refused outside the places nst may touch, and from or to a place inside a repository's .git folder or a worktree's .git file, naming the git action to use instead; from may also lie in a place nst may only read, the user's home's .codex/generated_images where Codex saves its pictures or a folder the machine file's ReadOnlyRoots names, while to never may; never copy from a clone into a repository without saying where it came from", 4)]
    public static int Copy(TextWriter output, string from, string to, string overwrite = "") => CopyIn(output, Places(), from, to, overwrite, ReadOnlyPlaces());

    /// <summary>Standard input as bytes, never decoded by the console's code page; refused when nothing is piped in, so nst never waits on a keyboard.</summary>
    static Stream StandardInput() => Console.IsInputRedirected
        ? Console.OpenStandardInput()
        : throw new InvalidOperationException("nst write takes the file's text on standard input; pipe it in");

    /// <summary>Prints lines of file, numbered, within maxLines lines and maxChars characters, saying how many lines the caps left out.</summary>
    public static int ReadIn(TextWriter output, IReadOnlyList<string> places, string file, string lines, int maxLines, int maxChars)
    {
        var text = TextFile.Load(Place(places, file)).Text;
        var all = TextFile.Lines(text);
        var (from, to) = Range(lines, all.Count);
        if (all.Count == 0) { output.WriteLine($"{Shown(file)}: the file is empty"); return 0; }
        if (from > all.Count) throw new InvalidOperationException($"{Shown(file)} has {all.Count} lines; line {from} is past its end");
        var asked = to;
        to = Math.Min(to, all.Count);
        var header = $"{Shown(file)}: lines {from}-{to} of {all.Count}" + (asked > all.Count && lines.Trim() is var spec && spec.Contains('-') && !spec.EndsWith('-') ? $"; the file ends before line {asked}" : "");
        var newline = output.NewLine.Length;
        // The header and the note on what was left out each take a line; the note's characters are kept back as well.
        const int NoteRoom = 200;
        var (linesLeft, charsLeft) = (maxLines - 2, maxChars - header.Length - newline - NoteRoom);
        output.WriteLine(header);
        var width = to.ToString(CultureInfo.InvariantCulture).Length;
        for (var n = from; n <= to; n++)
        {
            var (start, length) = all[n - 1];
            var line = $"{n.ToString(CultureInfo.InvariantCulture).PadLeft(width)}: {text.AsSpan(start, length)}";
            if (linesLeft > 0 && line.Length + newline <= charsLeft)
            {
                output.WriteLine(line);
                (linesLeft, charsLeft) = (linesLeft - 1, charsLeft - line.Length - newline);
                continue;
            }
            if (n == from && linesLeft > 0)
            {
                // A line longer than the caps would leave nothing printed at all, so its start is printed, cut.
                var cut = Math.Max(0, charsLeft - newline - 60);
                if (cut > 0 && char.IsHighSurrogate(line[cut - 1])) cut--;
                output.WriteLine($"{line[..cut]} [cut: {line.Length - cut} characters of line {n} left out]");
                n++;
            }
            if (n <= to) output.WriteLine($"[{to - n + 1} lines left out by the output cap: {n}-{to}; nst read {Quoted(Shown(file))} {n}-{to} prints them]");
            break;
        }
        return 0;
    }

    /// <summary>The first and last line lines asks for, in a file of count lines: N-M, N-, N with lines around it, or all.</summary>
    static (int From, int To) Range(string lines, int count)
    {
        static int? Number(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
        var spec = lines.Trim();
        if (spec.Length == 0) return (1, Math.Max(count, 1));
        var dash = spec.IndexOf('-');
        if (dash < 0 && Number(spec) is { } hit) return (Math.Max(1, hit - Around), hit + Around);
        if (dash > 0 && Number(spec[..dash]) is { } from)
        {
            if (dash == spec.Length - 1) return (from, Math.Max(count, from));
            if (Number(spec[(dash + 1)..]) is { } to && to >= from) return (from, to);
        }
        throw new InvalidOperationException($"lines '{lines}' is not N-M with N at most M, N- or N, counting lines from 1");
    }

    /// <summary>Replaces old with new in file: the one place it is, or every place when all is --all; prints the file and the lines the new text is on.</summary>
    public static int EditIn(TextWriter output, IReadOnlyList<string> places, string file, string old, string @new, string all = "")
    {
        if (all is not ("" or "--all")) throw new InvalidOperationException($"all is --all or left out, not '{all}'");
        if (old.Length == 0) throw new InvalidOperationException("the old text is empty; give the text to replace");
        var target = TextFile.Load(Changeable(places, file));
        var text = target.Text;
        // Text typed on a command line ends its lines with LF, so it is first matched with the file's own line end.
        var (from, to) = (old, @new);
        if (target.Ending is { } ending && Count(text, TextFile.WithEnding(old, ending)) > 0)
            (from, to) = (TextFile.WithEnding(old, ending), TextFile.WithEnding(@new, ending));
        var found = Count(text, from);
        if (found == 0) throw new InvalidOperationException($"{target.Path}: the old text is not in the file; nothing was changed");
        if (found > 1 && all.Length == 0)
            throw new InvalidOperationException($"{target.Path}: the old text is in the file {found} times; give more of it to pick one place, or --all to replace every one; nothing was changed");
        var changed = new StringBuilder();
        var starts = new List<int>();
        var at = 0;
        for (var i = text.IndexOf(from, StringComparison.Ordinal); i >= 0; i = text.IndexOf(from, at, StringComparison.Ordinal))
        {
            changed.Append(text, at, i - at);
            starts.Add(changed.Length);
            changed.Append(to);
            at = i + from.Length;
        }
        changed.Append(text, at, text.Length - at);
        var result = changed.ToString();
        target.Save(result);
        var spans = starts.Select(s => (TextFile.LineAt(result, s), TextFile.LineAt(result, s + Math.Max(0, to.Length - 1)))).ToList();
        output.WriteLine(Fit($"edited {target.Path}: {starts.Count} replacement{(starts.Count == 1 ? "" : "s")}, ", spans));
        return 0;
    }

    /// <summary>Writes the UTF-8 text input holds over file, or as a new file with its folders; prints the file and the lines that changed.</summary>
    public static int WriteIn(TextWriter output, IReadOnlyList<string> places, string file, Stream input)
    {
        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        var bytes = buffer.ToArray().AsSpan();
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
        if (bytes.Contains((byte)0)) throw new InvalidOperationException("standard input holds a NUL byte; nst writes text files only");
        string text;
        try { text = TextFile.Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { throw new InvalidOperationException("standard input is not UTF-8 text; nothing was written"); }
        var path = Changeable(places, file);
        if (File.Exists(path) || Directory.Exists(path))
        {
            var target = TextFile.Load(path);
            if (target.Ending is { } ending) text = TextFile.WithEnding(text, ending);
            target.Save(text);
            output.WriteLine($"wrote {path}: {Difference(target.Text, text)}");
            return 0;
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, TextFile.Utf8.GetBytes(text));
        var count = TextFile.Lines(text).Count;
        output.WriteLine($"wrote {path}: a new file, {(count == 0 ? "empty" : count == 1 ? "line 1" : $"lines 1-{count}")}");
        return 0;
    }

    /// <summary>Moves the text file from to to, or into to when it is a folder, making its folders; refused onto a file unless overwrite is --overwrite.</summary>
    public static int MoveIn(TextWriter output, IReadOnlyList<string> places, string from, string to, string overwrite = "")
    {
        if (overwrite is not ("" or "--overwrite")) throw new InvalidOperationException($"overwrite is --overwrite or left out, not '{overwrite}'");
        var source = TextFile.Load(Changeable(places, from));
        var target = Changeable(places, to);
        if (Directory.Exists(target)) target = Changeable(places, System.IO.Path.Combine(target, System.IO.Path.GetFileName(source.Path)));
        if (string.Equals(source.Path, target, Comparison)) throw new InvalidOperationException($"{source.Path} is already there; nothing was moved");
        if (File.Exists(target) && overwrite.Length == 0)
            throw new InvalidOperationException($"{target} already exists; nothing was moved; --overwrite replaces it");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        File.Move(source.Path, target, overwrite.Length > 0);
        var count = TextFile.Lines(source.Text).Count;
        output.WriteLine($"moved {source.Path} to {target}: {(count == 0 ? "an empty file" : count == 1 ? "line 1" : $"lines 1-{count}")}");
        return 0;
    }

    /// <summary>Copies the file from to to, or into to when it is a folder, byte for byte, making its folders; refused onto a file unless overwrite is --overwrite.</summary>
    /// <remarks>from may lie in places or in readOnly, the places nst may only read; to only in places and never in readOnly.</remarks>
    public static int CopyIn(TextWriter output, IReadOnlyList<string> places, string from, string to, string overwrite = "", IReadOnlyList<string>? readOnly = null)
    {
        if (overwrite is not ("" or "--overwrite")) throw new InvalidOperationException($"overwrite is --overwrite or left out, not '{overwrite}'");
        readOnly ??= [];
        var source = OutsideGit(Place([.. places, .. readOnly], from));
        if (!File.Exists(source)) throw new InvalidOperationException($"{source} is not a file; nothing was copied");
        var target = Changeable(places, to, readOnly);
        if (Directory.Exists(target)) target = Changeable(places, System.IO.Path.Combine(target, System.IO.Path.GetFileName(source)), readOnly);
        if (string.Equals(source, target, Comparison)) throw new InvalidOperationException($"{source} is the file itself; nothing was copied");
        if (File.Exists(target) && overwrite.Length == 0)
            throw new InvalidOperationException($"{target} already exists; nothing was copied; --overwrite replaces it");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite.Length > 0);
        var bytes = File.ReadAllBytes(target);
        output.WriteLine($"copied {source} to {target}: {bytes.Length} bytes, sha256 {Sha(bytes)}");
        return 0;
    }

    /// <summary>The first 12 hex digits of the SHA-256 of bytes, lower case, enough to tell two files apart at a glance.</summary>
    public static string Sha(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..12].ToLowerInvariant();

    /// <summary>Which lines of after differ from before: after's lines between the lines both begin and end with.</summary>
    static string Difference(string before, string after)
    {
        var (a, b) = (Texts(before), Texts(after));
        var head = 0;
        while (head < a.Count && head < b.Count && a[head] == b[head]) head++;
        var tail = 0;
        while (tail < a.Count - head && tail < b.Count - head && a[^(tail + 1)] == b[^(tail + 1)]) tail++;
        var (first, last) = (head + 1, b.Count - tail);
        if (a.Count == b.Count && head == a.Count) return "no line changed";
        if (first > last) return $"{a.Count - head - tail} lines removed after line {head}";
        return first == last ? $"line {first} changed" : $"lines {first}-{last} changed";

        // Each line with its end, so a line end that changes counts as a change.
        static List<string> Texts(string text)
        {
            var lines = TextFile.Lines(text);
            return [.. lines.Select((l, i) => text[l.Start..(i + 1 < lines.Count ? lines[i + 1].Start : text.Length)])];
        }
    }

    /// <summary>head then the line spans, as "line 5" or "lines 5-7, 9", ending with how many were left out if the output cap cannot hold them all.</summary>
    static string Fit(string head, IReadOnlyList<(int First, int Last)> spans)
    {
        var room = MaxChars - 200;
        var line = new StringBuilder(head).Append(spans.Count == 1 && spans[0].First == spans[0].Last ? "line " : "lines ");
        for (var i = 0; i < spans.Count; i++)
        {
            var (first, last) = spans[i];
            var span = (i > 0 ? ", " : "") + (first == last ? $"{first}" : $"{first}-{last}");
            if (line.Length + span.Length > room) return line.Append($" and {spans.Count - i} more places, left out by the output cap").ToString();
            line.Append(span);
        }
        return line.ToString();
    }

    static int Count(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>file as a full path that edit, write and move may change: as Place, and refused inside a repository's .git folder or on
    /// a worktree's .git file, in order that a repository changes only through git, never by its internal files written by hand, as
    /// order 62's consumer once wrote a bad sha into a ref.</summary>
    /// <remarks>A file in one of readOnly, the places nst may only read, ReadOnlyPlaces when left out, is refused first, naming that
    /// place, even when it lies under a work root too, so a Codex picture or a folder named read-only is never changed or moved away.</remarks>
    public static string Changeable(IReadOnlyList<string> places, string file, IReadOnlyList<string>? readOnly = null)
    {
        if (file.Trim().Length > 0 && (readOnly ?? ReadOnlyPlaces()).FirstOrDefault(r => Within([r], System.IO.Path.GetFullPath(file))) is { } only)
            throw new InvalidOperationException($"{System.IO.Path.GetFullPath(file)} is in {System.IO.Path.GetFullPath(only)}, a place nst may only read: read, look and copy's from take it, and nothing changes, moves or writes there; nothing was changed");
        return OutsideGit(Place(places, file));
    }

    /// <summary>full, refused inside a repository's .git folder or on a worktree's .git file.</summary>
    static string OutsideGit(string full)
    {
        var parts = full.Split([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => string.Equals(p, ".git", Comparison)))
            throw new InvalidOperationException($"{full} is git's own file, inside .git; nothing was changed: change a repository through nst's git actions instead: branch, switch, commit, merge-ref, merge-abort, cherry-pick, cherry-pick-abort, fetch and push, and compare two commits with diff <from> <to>");
        return full;
    }

    /// <summary>file as a full path, refused when it is not under one of places, or is a link that leads out of them.</summary>
    public static string Place(IReadOnlyList<string> places, string file)
    {
        if (file.Trim().Length == 0) throw new InvalidOperationException("the file is empty; give a path");
        var full = System.IO.Path.GetFullPath(file);
        if (!Within(places, full))
            throw new InvalidOperationException($"{full} is outside the places nst may touch: {string.Join(", ", places)}");
        if (new FileInfo(full) is { Exists: true, LinkTarget: not null } info && info.ResolveLinkTarget(returnFinalTarget: true) is { } link && !Within(places, link.FullName))
            throw new InvalidOperationException($"{full} is a link to {link.FullName}, outside the places nst may touch: {string.Join(", ", places)}");
        return full;
    }

    /// <summary>The media type of the picture at full, a PNG, JPEG, GIF or WebP by its first bytes; null when it is no file or no picture.</summary>
    public static string? Picture(string full)
    {
        if (!File.Exists(full)) return null;
        Span<byte> head = stackalloc byte[12];
        using var stream = File.OpenRead(full);
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return Image.MediaType(head[..read]);
    }

    /// <summary>Whether full is one of places or under one.</summary>
    internal static bool Within(IReadOnlyList<string> places, string full) => places.Any(place =>
    {
        var root = System.IO.Path.GetFullPath(place);
        var trimmed = System.IO.Path.TrimEndingDirectorySeparator(root);
        return string.Equals(full, trimmed, Comparison)
            || full.StartsWith(trimmed.EndsWith(System.IO.Path.DirectorySeparatorChar) ? trimmed : trimmed + System.IO.Path.DirectorySeparatorChar, Comparison);
    });

    static string Shown(string file) => System.IO.Path.GetFullPath(file);

    static string Quoted(string file) => file.Contains(' ') ? $"\"{file}\"" : file;
}
