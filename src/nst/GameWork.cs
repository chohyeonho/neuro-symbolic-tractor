using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The ledger of his game fixes still open in a chat window: a fix he asked for in a line of his is opened by that line's time
/// with his game's checkout, nst lines, nst wait and the heard hook show it with how long it has been open, and it closes only once
/// the commit that carries it is on origin/develop and his checkout's HEAD holds it, so a fix merged but never brought to his
/// checkout stays in front of the producer. One open past GameWorkStaleMinutes is shown again at the top of their output.</summary>
/// <remarks>The ledger is game-work.json in the window folder, beside msgs and corrections.json: a list of the open entries, each
/// with his line's time and words, the checkout and when it was opened.</remarks>
public static class GameWork
{
    /// <summary>One open game fix: the time of his line, his words in it, his game's checkout, a full path, and when it was opened.</summary>
    public sealed record Entry(DateTime At, string Words, string Repo, DateTime Opened);

    /// <summary>The setting, in the machine file or else Directory.Build.props, of how many minutes a fix may stay open before it is
    /// shown at the top.</summary>
    public const string StaleSetting = "GameWorkStaleMinutes";

    static string FileOf(string window) => Path.Combine(window, "game-work.json");

    static string Time(DateTime at) => at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    static bool Parse(string? text, out DateTime at) =>
        DateTime.TryParseExact(text?.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out at);

    /// <summary>The open game fixes of window, oldest first.</summary>
    public static List<Entry> Open(string window)
    {
        var file = FileOf(window);
        if (!File.Exists(file)) return [];
        var list = new List<Entry>();
        foreach (var node in JsonNode.Parse(File.ReadAllText(file, TextFile.Utf8)) as JsonArray ?? [])
            if (Parse((string?)node?["at"], out var at))
                list.Add(new(at, (string?)node!["words"] ?? "", (string?)node["repo"] ?? "", Parse((string?)node["opened"], out var opened) ? opened : at));
        return [.. list.OrderBy(e => e.At)];
    }

    /// <summary>Writes the open game fixes of window, and removes the ledger when none is open.</summary>
    static void Save(string window, List<Entry> open)
    {
        var file = FileOf(window);
        if (open.Count == 0) { File.Delete(file); return; }
        var list = new JsonArray([.. open.OrderBy(e => e.At).Select(e => (JsonNode)new JsonObject { ["at"] = Time(e.At), ["words"] = e.Words, ["repo"] = e.Repo, ["opened"] = Time(e.Opened) })]);
        var part = file + ".part";
        File.WriteAllText(part, list.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
        File.Move(part, file, overwrite: true);
    }

    /// <summary>How many minutes a fix may stay open before Stale shows it: the machine file's GameWorkStaleMinutes when it is a
    /// positive whole number, else the setting's own, 15.</summary>
    public static int StaleMinutes()
    {
        try
        {
            if (Settings.Machine().TryGetValue(StaleSetting, out var set) && set.Count > 0
                && int.TryParse(set[0], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes > 0)
                return minutes;
        }
        catch (InvalidOperationException) { }
        return Settings.Positive(StaleSetting);
    }

    /// <summary>One open fix as a block shows it: its line's time, how many whole minutes since then as of now, the checkout's name
    /// and his words, each further line indented.</summary>
    static string Shown(Entry e, DateTime now) =>
        $"[{Time(e.At)}] open {Math.Max(0, (int)(now - e.At).TotalMinutes)} min, {Path.GetFileName(e.Repo.TrimEnd('/', '\\'))}: " + string.Join("\n  ", e.Words.ReplaceLineEndings("\n").Split('\n'));

    /// <summary>The open game fixes as of now, as nst lines and nst wait show them after the open corrections; empty when none is open.</summary>
    public static string Block(string window, DateTime now)
    {
        List<Entry> open;
        try { open = Open(window); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return $"nst could not read the open game fixes in {window}: {e.Message}\n"; }
        if (open.Count == 0) return "";
        return "Game fixes of his still open, oldest first; each stays here until nst game-work-close names its commit, on origin/develop and held by his checkout's HEAD:\n"
            + string.Join("\n", open.Select(e => Shown(e, now))) + "\n";
    }

    /// <summary>The open game fixes open longer than GameWorkStaleMinutes as of now, under a head line of their own, as nst lines,
    /// nst wait and the heard hook show them first of all; empty when none is.</summary>
    public static string Stale(string window, DateTime now)
    {
        List<Entry> open;
        int minutes;
        try { open = Open(window); minutes = StaleMinutes(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { return $"nst could not read the open game fixes in {window}: {e.Message}\n"; }
        var stale = open.Where(e => (now - e.At).TotalMinutes > minutes).ToList();
        if (stale.Count == 0) return "";
        return $"STALE GAME FIXES: open over {minutes} min and not yet in his checkout; bring each to his checkout before anything else:\n"
            + string.Join("\n", stale.Select(e => Shown(e, now))) + "\n";
    }

    [NstAction("game-work-open", "open a game fix of his in the ledger of open game fixes, which stays open until the fix reaches his game's checkout: at is his line's full time, yyyy-MM-dd HH:mm:ss, and his words are read from that line of the window; repo is his game's checkout, a full path, refused when it is not a git repository; nst lines, nst wait and the heard hook show it with how many minutes it has been open until nst game-work-close closes it, and at their top once it is open past GameWorkStaleMinutes; an at already open is said so and ends 0; window, a folder, keeps the ledger of a chat window kept in nst's shape, such as skim's, instead of nst's own", 4)]
    public static int OpenOne(TextWriter output, string at, string repo, string window = "")
    {
        var folder = HisLines.Window(window);
        if (!Parse(at, out var time)) { output.WriteLine($"at {at} is not yyyy-MM-dd HH:mm:ss, his line's full time"); return 1; }
        if (repo.Trim().Length == 0) { output.WriteLine("repo is empty: give his game's checkout, a full path"); return 1; }
        var checkout = Path.GetFullPath(Settings.Full(repo.Trim()));
        if (!Directory.Exists(checkout) || RepoActions.Run("git", ["rev-parse", "--is-inside-work-tree"], checkout) is not (0, "true"))
        {
            output.WriteLine($"{checkout} is not a git repository, so no game fix was opened");
            return 1;
        }
        var lines = HisLines.Since(folder, time.AddMinutes(-10)).Where(m => m.His && m.At == time).ToList();
        if (lines.Count == 0) { output.WriteLine($"no line of his at {Time(time)} in {folder}"); return 1; }
        var open = Open(folder);
        if (open.Any(e => e.At == time)) { output.WriteLine($"the game fix of {Time(time)} is open already"); return 0; }
        var words = string.Join("\n", lines.Select(m => m.Text));
        open.Add(new(time, words, checkout, DateTime.Now));
        Save(folder, open);
        output.WriteLine($"opened the game fix of {Time(time)} for {checkout} in {FileOf(folder)}:");
        output.WriteLine(words);
        return 0;
    }

    [NstAction("game-work-close", "close his game fix at, his line's full time, by commit, the commit that carries it: in its checkout nst fetches origin, then closes it only when commit is on origin/develop and the checkout's HEAD holds it, printing at, his words, the checkout and the commit's id; else it says in one line which of the two is missing and the fix stays open, ending 1; window as game-work-open", 4)]
    public static int Close(TextWriter output, string at, string commit, string window = "")
    {
        var folder = HisLines.Window(window);
        if (!Parse(at, out var time)) { output.WriteLine($"at {at} is not yyyy-MM-dd HH:mm:ss, his line's full time"); return 1; }
        if (RepoActions.Refused(output, ("commit", commit))) return 1;
        var open = Open(folder);
        var entry = open.FirstOrDefault(e => e.At == time);
        if (entry is null) { output.WriteLine($"no open game fix at {Time(time)} in {FileOf(folder)}"); return 1; }
        if (!Directory.Exists(entry.Repo)) { output.WriteLine($"the game fix of {Time(time)} stays open: its checkout {entry.Repo} is not there"); return 1; }
        (int Code, string Text) Git(params string[] args) => RepoActions.Run("git", args, entry.Repo);
        var (fetched, fetchText) = Git("fetch", "origin");
        if (fetched != 0) { output.WriteLine($"the game fix of {Time(time)} stays open: git fetch origin failed in {entry.Repo}: {ChatWindow.Line(fetchText)}"); return 1; }
        if (Git("rev-parse", "--verify", "--quiet", commit.Trim() + "^{commit}") is not (0, { Length: > 0 } sha)) { output.WriteLine($"the game fix of {Time(time)} stays open: {commit} is no commit of {entry.Repo}"); return 1; }
        var onDevelop = Git("merge-base", "--is-ancestor", sha, "origin/develop").Code == 0;
        var inHead = Git("merge-base", "--is-ancestor", sha, "HEAD").Code == 0;
        if (!onDevelop || !inHead)
        {
            var missing = !onDevelop && !inHead ? "origin/develop does not hold it and the checkout's HEAD does not hold it"
                : !onDevelop ? "origin/develop does not hold it" : "the checkout's HEAD does not hold it, so it has not reached his checkout";
            output.WriteLine($"the game fix of {Time(time)} stays open: {missing} ({sha[..Math.Min(12, sha.Length)]} in {entry.Repo})");
            return 1;
        }
        open.Remove(entry);
        Save(folder, open);
        output.WriteLine($"closed the game fix of {Time(time)}: {sha} is on origin/develop and in the HEAD of {entry.Repo}");
        output.WriteLine($"at: {Time(time)}");
        output.WriteLine($"words: {entry.Words}");
        output.WriteLine($"repo: {entry.Repo}");
        output.WriteLine($"commit: {sha}");
        return 0;
    }

    [NstAction("game-work", "print the game fixes of his still open, oldest first, each with his line's time, how many minutes it has been open, its checkout's name and his words; window as game-work-open", 4)]
    public static int List(TextWriter output, string window = "")
    {
        var folder = HisLines.Window(window);
        var block = Block(folder, DateTime.Now);
        output.Write(block.Length > 0 ? block : $"no game fix of his is open in {folder}\n");
        return 0;
    }
}
