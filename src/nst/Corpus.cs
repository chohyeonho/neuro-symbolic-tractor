using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Text;

namespace Nst;

/// <summary>A file the walk found: its full path, its length and when it was last written, which together are its stamp.</summary>
public readonly record struct Found(string Path, long Length, long Ticks);

/// <summary>What recall and search read: every text file under the work roots, with no list of kinds of source, since a fixed
/// list always misses the next place knowledge is kept. Only what is not anyone's knowledge, or not readable text, is left out.</summary>
public static class Corpus
{
    /// <summary>Files under root, depth first. A link is not followed: it leads to a place walked already or outside the roots.
    /// .git is always left out; with leaveOut, so is every folder LeftOut names.</summary>
    /// <remarks>A folder that cannot be read is passed over, as it holds nothing nst could read either.</remarks>
    public static IEnumerable<Found> Walk(string root, bool leaveOut, IReadOnlyCollection<string>? skip = null)
    {
        if (File.Exists(root))
        {
            var file = new FileInfo(root);
            yield return new(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks);
            yield break;
        }
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = false };
        var folders = new Stack<string>();
        if (Directory.Exists(root)) folders.Push(Path.GetFullPath(root));
        while (folders.Count > 0)
        {
            var folder = folders.Pop();
            List<(string Path, bool Folder, long Length, long Ticks)> entries;
            try
            {
                entries = [.. new FileSystemEnumerable<(string, bool, long, long)>(folder,
                    (ref FileSystemEntry e) => (e.ToFullPath(), e.IsDirectory, e.Length, e.LastWriteTimeUtc.UtcTicks), options)];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            var names = entries.Select(e => System.IO.Path.GetFileName(e.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries.Where(e => !e.Folder).OrderBy(e => e.Path, StringComparer.Ordinal))
                yield return new(entry.Path, entry.Length, entry.Ticks);
            foreach (var sub in entries.Where(e => e.Folder).OrderByDescending(e => e.Path, StringComparer.Ordinal))
            {
                var name = System.IO.Path.GetFileName(sub.Path);
                if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) || (leaveOut && LeftOut(sub.Path, names) is not null)
                    || (skip is not null && skip.Any(s => string.Equals(Path.TrimEndingDirectorySeparator(s), sub.Path, StringComparison.OrdinalIgnoreCase)))) continue;
                folders.Push(sub.Path);
            }
        }
    }

    static readonly string[] ProjectFiles = [".csproj", ".fsproj", ".vbproj", ".vcxproj", ".sln", ".slnx"];

    /// <summary>Why the folder at path, whose parent holds the entries named siblings, is not knowledge; null when it is walked.</summary>
    public static string? LeftOut(string path, IReadOnlySet<string> siblings)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        var parent = Path.GetDirectoryName(path) ?? "";
        return name switch
        {
            // Git's object store: the files it tracks are read where they are checked out.
            ".git" => "git's object store",
            // Files someone deleted.
            "$recycle.bin" => "the recycle bin",
            // Packages and caches a tool downloads or rebuilds at will: copies of others' work, not anyone's knowledge.
            "node_modules" or ".nuget" or ".cache" or "__pycache__" or ".vs" or "cache" or "caches" or "code cache" or "gpucache"
                or "cacheddata" or "shadercache" or "grshadercache" or "dawncache" => "a cache a tool rebuilds",
            // .NET build output, made again from the project beside it.
            "bin" or "obj" when siblings.Any(s => ProjectFiles.Any(p => s.EndsWith(p, StringComparison.OrdinalIgnoreCase))) => ".NET build output",
            // Unity's import cache and build output, made again from the project's Assets.
            "library" or "temp" or "obj" or "logs" when siblings.Contains("Assets") && siblings.Contains("ProjectSettings") => "Unity's build output",
            // The system's scratch folder, which programs empty and fill as they run.
            "temp" when parent.EndsWith(Path.Combine("AppData", "Local"), StringComparison.OrdinalIgnoreCase) => "the system's scratch folder",
            _ => null,
        };
    }

    /// <summary>Whether the file at path is text, judged by its first bytes, as nst read judges a whole file: a UTF-16 or UTF-32
    /// mark, or no NUL byte and valid UTF-8. A file that cannot be opened is not text nst could read.</summary>
    public static bool IsText(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            var head = new byte[8192];
            var n = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            return IsText(head.AsSpan(0, n), cut: n == head.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Whether bytes, the start of a file, are text; cut says the file goes on, so a character cut at the end is not a fault.</summary>
    public static bool IsText(ReadOnlySpan<byte> bytes, bool cut)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return true;
        if (bytes.Contains((byte)0)) return false;
        for (var drop = 0; drop <= (cut ? Math.Min(3, bytes.Length) : 0); drop++)
            if (System.Text.Unicode.Utf8.IsValid(bytes[..^drop])) return true;
        return false;
    }

    /// <summary>The widest a printed line of a file may be: a longer line, such as one line of JSON, is shown around the place asked for.</summary>
    public const int Wide = 400;

    /// <summary>text, or the Wide characters of it around at, marked where it was cut and with its full length.</summary>
    public static string Snippet(string text, int at)
    {
        if (text.Length <= Wide) return text;
        var start = Math.Clamp(at - Wide / 3, 0, text.Length - Wide);
        if (start > 0 && char.IsLowSurrogate(text[start])) start++;
        var end = Math.Min(text.Length, start + Wide);
        if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end--;
        return $"{(start > 0 ? "…" : "")}{text[start..end]}{(end < text.Length ? "…" : "")} [characters {start + 1}-{end} of {text.Length}]";
    }

    /// <summary>The longest word kept in the index: a longer run of letters is a hash or an encoded blob, not a word anyone recalls by.</summary>
    public const int MaxWord = 32;

    /// <summary>Each word of reader's text once: a run of letters or digits, lower-cased, of 2 to MaxWord characters and fewer than
    /// six digits, since a number that long is an id or a time, never what a line is about; a piece of encoded data is no word.</summary>
    public static HashSet<string> Words(TextReader reader)
    {
        var words = new WordReader();
        var buffer = new char[1 << 16];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0) words.Read(buffer.AsSpan(0, read));
        return words.End();
    }

    /// <summary>Reads words out of text given in pieces, keeping each once.</summary>
    sealed class WordReader
    {
        readonly HashSet<string> words = new(StringComparer.Ordinal);
        readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> seen;
        readonly char[] word = new char[MaxWord + 1];
        int length, digits;

        // A word met again is looked up by its characters, so only a word met the first time becomes a string.
        public WordReader() => seen = words.GetAlternateLookup<ReadOnlySpan<char>>();

        public void Read(ReadOnlySpan<char> text)
        {
            foreach (var c in text)
            {
                if (char.IsLetterOrDigit(c))
                {
                    if (length <= MaxWord) word[length++] = char.ToLowerInvariant(c);
                    if (char.IsDigit(c)) digits++;
                }
                else if (length > 0) Close();
            }
        }

        public HashSet<string> End()
        {
            if (length > 0) Close();
            return words;
        }

        void Close()
        {
            if (length is >= 2 and <= MaxWord && digits < 6 && !Encoded(word.AsSpan(0, length), digits)) seen.Add(word.AsSpan(0, length));
            length = digits = 0;
        }
    }

    /// <summary>Whether word, lower-cased letters and digits, is a piece of encoded data, such as base64 or a hash, rather than a
    /// word: only Latin letters and digits, and either mixes the two past eight characters, or has a run of six consonants, or, past
    /// nine letters, fewer than one vowel in four, as random letters have and words of any language written in them do not.</summary>
    public static bool Encoded(ReadOnlySpan<char> word, int digits)
    {
        int letters = 0, vowels = 0, run = 0;
        foreach (var c in word)
        {
            if (c > 'z') return false;
            if (c is >= 'a' and <= 'z')
            {
                letters++;
                if (c is 'a' or 'e' or 'i' or 'o' or 'u') { vowels++; run = 0; }
                else if (c != 'y' && ++run >= 6) return true;
            }
            else run = 0;
        }
        return (digits > 0 && letters > 0 && word.Length > 8) || (letters >= 10 && vowels * 4 < letters);
    }

    /// <summary>The words of text, as Words reads them.</summary>
    public static HashSet<string> Words(string text)
    {
        var words = new WordReader();
        words.Read(text);
        return words.End();
    }

    /// <summary>How well a word of a query names word of a text: 2 when they are the same word, a Korean word with or without a
    /// particle of up to two syllables among them, as 간격 and 간격은; 1 when Names holds otherwise; else 0. A word itself says
    /// more than a word that only shares its stem.</summary>
    public static int Match(string query, string word)
    {
        if (word == query) return 2;
        if (!Names(query, word)) return 0;
        var (longer, shorter) = word.Length > query.Length ? (word, query) : (query, word);
        return longer.Length - shorter.Length <= 2 && longer[shorter.Length..].All(c => c is >= '\uAC00' and <= '\uD7A3') ? 2 : 1;
    }

    /// <summary>What words name of query, as two sets of bits, one bit a query word: those named at all in the low half, and those
    /// named by the word itself in the high half.</summary>
    public static ulong Named(IEnumerable<string> words, IReadOnlyList<string> query)
    {
        ulong named = 0;
        foreach (var word in words)
            for (var q = 0; q < query.Count && q < 32; q++)
                named |= Match(query[q], word) switch { 2 => (1ul << q) | (1ul << (q + 32)), 1 => 1ul << q, _ => 0 };
        return named;
    }

    /// <summary>A score of named bits: each query word named counts one, and one more when named by the word itself.</summary>
    public static int Score(ulong named) => System.Numerics.BitOperations.PopCount(named);

    /// <summary>Whether a word of a query names word of a text: the text's word starts with it, as a stem its ending follows, or it is
    /// the text's word with an ending of at most two characters, as a Korean particle.</summary>
    public static bool Names(string query, string word) =>
        word.StartsWith(query, StringComparison.Ordinal) || (word.Length >= 2 && query.Length - word.Length <= 2 && query.StartsWith(word, StringComparison.Ordinal));
}

/// <summary>The index of the text files under the roots, in folder dir: each file's stamp, whether it is text, and the words it
/// holds. A bake reads again only the files whose stamp changed, so a later bake costs a walk, not a read of every file.</summary>
public sealed class CorpusIndex(IReadOnlyList<string> roots, string dir, IReadOnlyList<string>? skip = null)
{
    /// <summary>The index of Home and the work roots in the store the settings name, leaving out the machine file's Output, where
    /// builds go: a build's files are made again from what the roots hold, and a big one makes every bake long.</summary>
    public static CorpusIndex Shared()
    {
        var machine = Settings.Machine();
        var output = machine.TryGetValue(MachineSetup.OutputKey, out var o) ? o.Select(Settings.Full).ToList() : [];
        var roots = WorkRoots.Read().Prepend(AgentPanes.Home(machine, Environment.CurrentDirectory)).Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(r => !output.Any(x => Under(r, x))).ToList();
        // A root inside another is walked with it.
        roots = [.. roots.Where(r => !roots.Any(other => !string.Equals(other, r, StringComparison.OrdinalIgnoreCase) && Under(r, other)))];
        return new(roots, Path.Combine(Settings.Full(Settings.Value("StoreDir")), "corpus"), output);
    }

    static bool Under(string path, string folder) =>
        (Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>The file a bake holds open the whole time it runs, so a second bake started meanwhile leaves the work to it.</summary>
    string LockFile => Path.Combine(dir, "bake.lock");

    /// <summary>Starts a bake as its own nst process, in the background, when the index is missing, older than fresh or baked over
    /// other roots, and no bake runs already; returns at once. So a search or a recall never waits for a walk.</summary>
    public void RefreshBehind(TimeSpan fresh)
    {
        if (Baked is { } at && DateTime.UtcNow - at < fresh && SameRoots()) return;
        if (Baking()) return;
        var program = AgentPanes.NstProgram(["index"]);
        // On Windows the shell starts it, which hands it none of this process's handles: an inherited output pipe would keep the
        // caller of this search reading until the bake ends. Elsewhere it gets pipes of its own, which it never writes to.
        var info = new ProcessStartInfo(program[0], program.Skip(1)) { WorkingDirectory = Environment.CurrentDirectory };
        if (OperatingSystem.IsWindows()) { info.UseShellExecute = true; info.WindowStyle = ProcessWindowStyle.Hidden; }
        else { info.RedirectStandardOutput = info.RedirectStandardError = info.RedirectStandardInput = true; }
        using var p = Process.Start(info);
    }

    /// <summary>The folder the index is kept in.</summary>
    public string Dir => dir;

    /// <summary>Whether a bake holds the lock file now.</summary>
    bool Baking()
    {
        if (!File.Exists(LockFile)) return false;
        try { using var _ = new FileStream(LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException) { return true; }
    }

    public IReadOnlyList<string> Roots => roots;

    const int Version = 2;
    string Stamps => Path.Combine(dir, "stamps.bin");
    string WordsFile => Path.Combine(dir, "words.bin");
    string Dictionary => Path.Combine(dir, "dictionary.bin");

    /// <summary>A file as the index keeps it: its stamp, whether it is text, and its words as sorted ids into the dictionary.</summary>
    public sealed record Entry(string Path, long Length, long Ticks, bool Text, int[] Words);

    /// <summary>The file naming the roots the index was last baked over, one a line.</summary>
    string RootsFile => Path.Combine(dir, "roots.txt");

    string RootsText => string.Concat(roots.Select(r => Path.GetFullPath(r) + "\n"));

    bool SameRoots() => File.Exists(RootsFile) && string.Equals(File.ReadAllText(RootsFile), RootsText, StringComparison.OrdinalIgnoreCase);

    /// <summary>When the index was last baked, or null when it never was.</summary>
    public DateTime? Baked => File.Exists(Stamps) ? File.GetLastWriteTimeUtc(Stamps) : null;

    /// <summary>Bakes the index when it is missing, older than fresh, or baked over other roots than these, printing to progress how the bake goes.</summary>
    /// <remarks>A bake walks only these roots, so it drops every entry outside them.</remarks>
    public void Refresh(TimeSpan fresh, TextWriter progress)
    {
        if (Baked is { } at && DateTime.UtcNow - at < fresh && SameRoots()) return;
        Bake(progress);
    }

    /// <summary>Walks every root, reads again each file whose stamp is new, and writes the index; prints a line per root, and one
    /// every half minute while a root takes long.</summary>
    public (int Files, int Text, int Read) Bake(TextWriter progress)
    {
        Directory.CreateDirectory(dir);
        FileStream held;
        try { held = new FileStream(LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException($"a bake of the index in {dir} runs already; it ends on its own"); }
        using var _ = held;
        var (dictionary, old) = Load(withWords: true);
        // An id drawn by two files at once leaves an empty place in the dictionary; empty places are no words and keep no id.
        var ids = new ConcurrentDictionary<string, int>(dictionary.Select((w, i) => KeyValuePair.Create(w, i)).Where(p => p.Key.Length > 0), StringComparer.Ordinal);
        var next = dictionary.Count;
        // Exact case: a folder Windows was told to treat as case-sensitive can hold two names that differ only in case.
        var known = old.ToDictionary(e => e.Path, StringComparer.Ordinal);
        var entries = new ConcurrentBag<Entry>();
        var read = 0;
        foreach (var root in roots)
        {
            var clock = Stopwatch.StartNew();
            int seen = 0, again = 0;
            var shown = 0L;
            // Opening a file is most of the cost on Windows, where each open is scanned, so many files are opened at once.
            Parallel.ForEach(Corpus.Walk(root, leaveOut: true), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(8, 2 * Environment.ProcessorCount) }, found =>
            {
                if (found.Path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return;
                Interlocked.Increment(ref seen);
                if (known.TryGetValue(found.Path, out var was) && was.Length == found.Length && was.Ticks == found.Ticks) entries.Add(was);
                else
                {
                    entries.Add(ReadEntry(found, ids, ref next));
                    Interlocked.Increment(ref again);
                }
                var now = clock.ElapsedMilliseconds;
                var last = Interlocked.Read(ref shown);
                if (now - last >= 30_000 && Interlocked.CompareExchange(ref shown, now, last) == last)
                    lock (progress) progress.WriteLine($"indexing {root}: {seen} files so far, {again} read, {now / 1000}s");
            });
            read += again;
            progress.WriteLine($"indexed {root}: {seen} files, {again} read again, {clock.Elapsed.TotalSeconds:0.0}s");
        }
        var words = new string?[next];
        foreach (var (word, id) in ids) words[id] = word;
        var sorted = entries.OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
        Write(words, sorted);
        File.WriteAllText(RootsFile, RootsText);
        return (sorted.Count, sorted.Count(e => e.Text), read);
    }

    /// <summary>The entry of a file whose stamp is new: whether it is text and, if so, its words, each given an id in the dictionary.
    /// The file is opened once: its first bytes say whether it is text, and the rest is read from the same handle.</summary>
    static Entry ReadEntry(Found found, ConcurrentDictionary<string, int> ids, ref int next)
    {
        var none = new Entry(found.Path, found.Length, found.Ticks, false, []);
        HashSet<string> words;
        try
        {
            using var file = new FileStream(found.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            var head = new byte[8192];
            var n = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (!Corpus.IsText(head.AsSpan(0, n), cut: n == head.Length)) return none;
            file.Position = 0;
            using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            words = Corpus.Words(reader);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return none; }
        var mine = new int[words.Count];
        var k = 0;
        foreach (var word in words)
        {
            if (!ids.TryGetValue(word, out var id))
            {
                var fresh = Interlocked.Increment(ref next) - 1;
                id = ids.GetOrAdd(word, fresh);
                // Another file gave the word its id first; the id drawn here stays unused, an empty place in the dictionary.
            }
            mine[k++] = id;
        }
        Array.Sort(mine);
        return new(found.Path, found.Length, found.Ticks, true, mine);
    }

    /// <summary>The dictionary and every entry; withWords false leaves each entry's words empty and skips reading them.</summary>
    public (List<string> Dictionary, List<Entry> Entries) Load(bool withWords)
    {
        var dictionary = new List<string>();
        var entries = new List<Entry>();
        if (!File.Exists(Stamps) || !File.Exists(WordsFile) || !File.Exists(Dictionary)) return (dictionary, entries);
        try
        {
            using (var d = new BinaryReader(File.OpenRead(Dictionary), Encoding.UTF8))
            {
                if (d.ReadInt32() != Version) return ([], []);
                var count = d.ReadInt32();
                for (var i = 0; i < count; i++) dictionary.Add(d.ReadString());
            }
            using var s = new BinaryReader(new BufferedStream(File.OpenRead(Stamps), 1 << 16), Encoding.UTF8);
            using var w = withWords ? new BinaryReader(new BufferedStream(File.OpenRead(WordsFile), 1 << 16)) : null;
            if (s.ReadInt32() != Version) return ([], []);
            var files = s.ReadInt32();
            for (var i = 0; i < files; i++)
            {
                var (path, length, ticks, text) = (s.ReadString(), s.ReadInt64(), s.ReadInt64(), s.ReadBoolean());
                entries.Add(new(path, length, ticks, text, w is null ? [] : ReadIds(w)));
            }
        }
        // A cut or older index is baked again whole, as if there were none.
        catch (Exception e) when (e is EndOfStreamException or IOException or FormatException) { return ([], []); }
        return (dictionary, entries);
    }

    /// <summary>The dictionary alone: every word the index holds, at its id; empty when there is no index of this version.</summary>
    public List<string> Words()
    {
        var dictionary = new List<string>();
        if (!File.Exists(Dictionary)) return dictionary;
        try
        {
            using var d = new BinaryReader(new BufferedStream(File.OpenRead(Dictionary), 1 << 16), Encoding.UTF8);
            if (d.ReadInt32() != Version) return [];
            var count = d.ReadInt32();
            dictionary.Capacity = count;
            for (var i = 0; i < count; i++) dictionary.Add(d.ReadString());
        }
        catch (Exception e) when (e is EndOfStreamException or IOException) { return []; }
        return dictionary;
    }

    /// <summary>Calls each with every text file's path and the ids of its words, in the order of the index, without holding them all.</summary>
    public void EachText(Action<string, long, ReadOnlySpan<int>> each)
    {
        if (!File.Exists(Stamps) || !File.Exists(WordsFile)) return;
        using var s = new BinaryReader(new BufferedStream(File.OpenRead(Stamps), 1 << 16), Encoding.UTF8);
        using var w = new BinaryReader(new BufferedStream(File.OpenRead(WordsFile), 1 << 16));
        if (s.ReadInt32() != Version) return;
        var files = s.ReadInt32();
        var buffer = new int[1024];
        for (var i = 0; i < files; i++)
        {
            var (path, length, _, text) = (s.ReadString(), s.ReadInt64(), s.ReadInt64(), s.ReadBoolean());
            var count = w.ReadInt32();
            if (buffer.Length < count) buffer = new int[count];
            var id = 0;
            for (var k = 0; k < count; k++) buffer[k] = id += (int)Read7(w);
            if (text) each(path, length, buffer.AsSpan(0, count));
        }
    }

    static int[] ReadIds(BinaryReader w)
    {
        var ids = new int[w.ReadInt32()];
        var id = 0;
        for (var k = 0; k < ids.Length; k++) ids[k] = id += (int)Read7(w);
        return ids;
    }

    static uint Read7(BinaryReader r)
    {
        uint value = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = r.ReadByte();
            value |= (uint)(b & 0x7F) << shift;
            if (b < 0x80) return value;
        }
    }

    static void Write7(BinaryWriter w, uint value)
    {
        for (; value >= 0x80; value >>= 7) w.Write((byte)(value | 0x80));
        w.Write((byte)value);
    }

    /// <summary>Writes the three files beside their old ones, then puts each in place, so a reader never sees a file half written.</summary>
    void Write(IReadOnlyList<string?> dictionary, List<Entry> entries)
    {
        Directory.CreateDirectory(dir);
        var stamp = $"{Environment.ProcessId}-{DateTime.UtcNow.Ticks}";
        string Temp(string file) => $"{file}.{stamp}.new";
        using (var d = new BinaryWriter(File.Create(Temp(Dictionary)), Encoding.UTF8))
        {
            d.Write(Version);
            d.Write(dictionary.Count);
            foreach (var word in dictionary) d.Write(word ?? "");
        }
        using (var s = new BinaryWriter(new BufferedStream(File.Create(Temp(Stamps)), 1 << 16), Encoding.UTF8))
        using (var w = new BinaryWriter(new BufferedStream(File.Create(Temp(WordsFile)), 1 << 16)))
        {
            s.Write(Version);
            s.Write(entries.Count);
            foreach (var e in entries)
            {
                s.Write(e.Path); s.Write(e.Length); s.Write(e.Ticks); s.Write(e.Text);
                w.Write(e.Words.Length);
                var last = 0;
                foreach (var id in e.Words) { Write7(w, (uint)(id - last)); last = id; }
            }
        }
        // Stamps last: Baked reads its time, and a reader that finds new stamps finds the words and dictionary they point into.
        File.Move(Temp(Dictionary), Dictionary, overwrite: true);
        File.Move(Temp(WordsFile), WordsFile, overwrite: true);
        File.Move(Temp(Stamps), Stamps, overwrite: true);
    }

    /// <summary>The text files that name the query best, at most max of them, each with what it names as Corpus.Named bits: a word
    /// counts when the file holds it or its path does, more when the file holds the word itself, not only its stem, and twice
    /// when its path names it, since a file named by a word is about it.
    /// The best score first, then more words named in the path, then the shorter
    /// file, since a short file that names every word is about them and a long one may only pass them by. within, when given, keeps
    /// only the files whose path it holds true for, before the max is counted.</summary>
    public IReadOnlyList<(string Path, ulong Named)> Candidates(IReadOnlyList<string> query, int max, Func<string, bool>? within = null)
    {
        var dictionary = Words();
        var bits = new Dictionary<int, ulong>();
        for (var id = 0; id < dictionary.Count; id++)
            if (Corpus.Named([dictionary[id]], query) is var named && named != 0) bits[id] = named;
        // Ordered so the worst candidate is the least, as the queue hands out its least first.
        var order = Comparer<(int Score, int ByPath, long Length)>.Create((a, b) =>
            a.Score != b.Score ? a.Score.CompareTo(b.Score) : a.ByPath != b.ByPath ? a.ByPath.CompareTo(b.ByPath) : b.Length.CompareTo(a.Length));
        var best = new PriorityQueue<(string Path, ulong Named), (int Score, int ByPath, long Length)>(order);
        EachText((path, length, ids) =>
        {
            if (within is not null && !within(path)) return;
            var byPath = PathBits(path, query);
            var named = byPath;
            foreach (var id in ids)
                if (bits.TryGetValue(id, out var b)) named |= b;
            if (named == 0) return;
            var key = (Corpus.Score(named) + Corpus.Score(byPath), Corpus.Score(byPath), length);
            if (best.Count < max) best.Enqueue((path, named), key);
            else if (best.TryPeek(out _, out var worst) && order.Compare(key, worst) > 0) best.EnqueueDequeue((path, named), key);
        });
        var list = new List<((string, ulong) Item, (int, int, long) Key)>();
        while (best.TryDequeue(out var item, out var key)) list.Add((item, key));
        return [.. list.OrderByDescending(x => x.Key, order).Select(x => x.Item)];
    }

    /// <summary>What a file's path names of query, as Corpus.Named bits.</summary>
    public static ulong PathBits(string path, IReadOnlyList<string> query) => Corpus.Named(Corpus.Words(path), query);

    [NstAction("index", "walk Home and the work roots and index their text files again, reading only the files whose stamp changed", 2)]
    public static int IndexAction(TextWriter output)
    {
        // Started behind a search or a recall, whose process may end first, so the bake writes to a file beside the index, never to output.
        var index = Shared();
        Directory.CreateDirectory(index.Dir);
        using var log = new StreamWriter(Path.Combine(index.Dir, "bake.log"), append: false, new UTF8Encoding(false)) { AutoFlush = true };
        var (files, text, read) = index.Bake(log);
        log.WriteLine($"{files} files under Home and the work roots, {text} of them text; {read} read again");
        return 0;
    }
}
