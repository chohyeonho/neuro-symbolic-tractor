using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Which order a consumer main's worker is for, the worktree an order's earlier worker left for its next one, and the clearing
/// of an order's worker worktrees once the order ends, so a worker worktree is either worked in by a tab or not there at all.</summary>
public static partial class WorkerOrder
{
    [GeneratedRegex(@"^\W*order\s+(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Lead();

    /// <summary>The order the first line of task that holds anything starts with, as Order 191 for nst does, 0 when it starts with none.</summary>
    public static long Named(string task)
    {
        var first = task.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        var m = Lead().Match(first);
        return m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    /// <summary>task headed by a first line naming order, unless its first line already starts with that order.</summary>
    public static string Headed(string task, long order) => Named(task) == order ? task : $"Order {order}.\n\n{task}";

    /// <summary>The order the worker that main parent hires for task is for: the order task's first line names, when the order journal
    /// of session holds it as handed to parent and not ended, else 0, so a worker is never kept with an order by a guess.</summary>
    public static long Of(string session, string parent, string task)
    {
        var named = Named(task);
        if (named <= 0) return 0;
        try
        {
            return new OrderJournal(OrderJournal.Of(session)).Records()
                .Any(x => x.Id == named && (x.Tab ?? $"consumer-{x.Id}") == parent && x.State is OrderState.Handing or OrderState.Handed) ? named : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return 0; }
    }

    /// <summary>The folder of the session's notes of which order each kept worker worktree belongs to, one file a worktree.</summary>
    public static string Trees(string session) => Path.ChangeExtension(OrderJournal.Of(session), ".order-trees");

    static string NoteOf(string session, string tree) => Path.Combine(Trees(session), Path.GetFileName(Path.TrimEndingDirectorySeparator(tree)) + ".txt");

    /// <summary>Notes that the worker worktree tree, kept with uncommitted files after its worker ended, belongs to order, so the order's
    /// next worker works there and the order's end clears it; an order of 0 notes nothing.</summary>
    public static void Keep(string session, long order, string tree)
    {
        if (order <= 0) return;
        try
        {
            Directory.CreateDirectory(Trees(session));
            File.WriteAllText(NoteOf(session, tree), $"{order}\n{Path.GetFullPath(tree)}\n", new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Drops the note of tree, as once a worker works there again or it is removed.</summary>
    public static void Forget(string session, string tree)
    {
        try { File.Delete(NoteOf(session, tree)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Every noted worktree of session with the order it belongs to.</summary>
    public static IReadOnlyList<(long Order, string Tree)> Noted(string session)
    {
        var folder = Trees(session);
        if (!Directory.Exists(folder)) return [];
        var all = new List<(long, string)>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.txt"))
        {
            try
            {
                var lines = File.ReadAllLines(file);
                if (lines.Length >= 2 && long.TryParse(lines[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var order)) all.Add((order, lines[1].Trim()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return all;
    }

    /// <summary>Every worktree noted by any session whose notes stand in the state folder state, as &lt;session&gt;.orders.order-trees
    /// beside its order journal, with that session and the order.</summary>
    public static IReadOnlyList<(string Session, long Order, string Tree)> NotedIn(string state)
    {
        const string end = ".orders.order-trees";
        var all = new List<(string, long, string)>();
        if (!Directory.Exists(state)) return all;
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(state, "*" + end))
            {
                var name = Path.GetFileName(folder);
                var session = name[..^end.Length];
                foreach (var (order, tree) in Noted(session)) all.Add((session, order, tree));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return all;
    }

    /// <summary>The worktrees noted for order that still stand.</summary>
    public static IReadOnlyList<string> Left(string session, long order) =>
        [.. Noted(session).Where(n => n.Order == order && Directory.Exists(n.Tree)).Select(n => n.Tree)];

    /// <summary>The worktree a new worker of order works in instead of a new one, or null: folder itself when it is a worker worktree
    /// under Orca's workspaces that no tab works in and no other order's note names, else a worktree noted for order that no tab works in.</summary>
    public static string? Reusable(IOrca orca, string session, long order, string folder)
    {
        bool Idle(string tree)
        {
            try { return Directory.Exists(tree) && !OrcaWorktrees.Terminals(orca, tree).Any(t => t.Agent.Length > 0); }
            catch (InvalidOperationException) { return false; }
        }
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var notes = Noted(session);
        if (Path.GetFileName(full).StartsWith(OrcaWorkerRecords.WorkerLead, StringComparison.Ordinal)
            && full.StartsWith(OrcaWorkerRecords.Workspaces, StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(full, ".git"))
            && !notes.Any(n => OrcaPlaces.Same(n.Tree, full) && n.Order != order) && Idle(full)) return full;
        return order > 0 ? notes.Where(n => n.Order == order).Select(n => n.Tree).FirstOrDefault(Idle) : null;
    }

    /// <summary>The folder an ended order's uncommitted files are moved into: &lt;id&gt;_left beside the order's result document, else
    /// beside the session's order journal.</summary>
    public static string LeftFolder(string session, long order)
    {
        try
        {
            var o = new OrderJournal(OrderJournal.Of(session)).Records().LastOrDefault(x => x.Id == order);
            if ((o?.Document ?? o?.Report) is { Length: > 0 } doc && Path.GetDirectoryName(doc) is { Length: > 0 } dir) return Path.Combine(dir, $"{order}_left");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return Path.ChangeExtension(OrderJournal.Of(session), $".{order}_left");
    }

    /// <summary>One line of git status: its two-letter code and its path, relative to the worktree with forward slashes.</summary>
    public sealed record Entry(string Code, string Path)
    {
        public bool Tracked => Code != "??";
    }

    /// <summary>The uncommitted files of folder, untracked ones each by name, or null when git status fails.</summary>
    public static List<Entry>? Status(string folder)
    {
        var (code, said, _) = Proc.Run("git", ["-C", folder, "status", "--porcelain=v1", "-z", "--untracked-files=all"], folder, 30000);
        if (code != 0) return null;
        var parts = said.Split('\0');
        var list = new List<Entry>();
        for (var i = 0; i < parts.Length; i++)
        {
            var p = parts[i].TrimStart('\r', '\n');
            if (p.Length < 4) continue;
            var c = p[..2];
            list.Add(new(c, p[3..].Replace('\\', '/')));
            // A rename or copy is followed by its original path.
            if (c[0] is 'R' or 'C') i++;
        }
        return list;
    }

    // The rule for an ended order's worktree, which holds only in a Unity project (one with ProjectSettings/ProjectVersion.txt); in any
    // other repository every uncommitted file is a person's or an agent's and is moved. In a Unity project:
    //  - a file under a folder the editor keeps for itself, Library/, Temp/, Logs/, UserSettings/ or obj/, is dropped, and nothing else is;
    //  - a file the editor may have rewritten by itself is moved, keeping its path, under editor_rewrites/ of the left folder, apart from
    //    the person's files, since it may be real work too, as a prefab whose m_Sprite a worker set or a ProjectSettings.asset a worker
    //    changed (order 193: the sweep of 17:56 dropped such work). Such a file is
    //    - one under MemoryCaptures/ or ProjectSettings/ (the editor re-saves its settings whenever it opens a project), new or changed;
    //    - a .csproj, .sln or .slnx at the project's root, which the editor generates;
    //    - Packages/packages-lock.json, changed and not new, which the package manager rewrites;
    //    - a tracked serialized asset, changed and neither new, deleted nor renamed, of a kind the editor re-saves (.unity, .prefab,
    //      .asset, which holds a TextMeshPro font's dynamic atlas too, .mat, .anim, .controller and the other kinds in Serialized), whose
    //      file is still Unity YAML (it starts with %YAML), so what changed in it is serialized fields;
    //    - a .meta file whose asset (its path less .meta), or a file under that asset when it is a folder, is not moved as a person's
    //      file: a .meta goes with its asset, so a new script's .meta is moved with the script.
    // Anything else, a new asset or script or any file a person or agent wrote, is moved to the left folder itself. Every tracked change
    // is also kept as tracked.patch in the order's left folder, so each is there to apply as it was.
    static readonly string[] DroppedFolders = ["Library/", "Temp/", "Logs/", "UserSettings/", "obj/"];

    static readonly string[] EditorFolders = ["MemoryCaptures/", "ProjectSettings/"];

    /// <summary>The folder, under a worktree's left folder, that the files the Unity editor may have rewritten by itself are moved into.</summary>
    public const string RewritesFolder = "editor_rewrites";

    /// <summary>Whether path p, relative to a Unity project, lies under a folder the editor keeps for itself, whose files are dropped.</summary>
    public static bool Dropped(string p) => DroppedFolders.Any(f => p.StartsWith(f, StringComparison.OrdinalIgnoreCase));

    static readonly HashSet<string> Serialized = new(StringComparer.OrdinalIgnoreCase)
    {
        ".unity", ".prefab", ".asset", ".mat", ".anim", ".controller", ".overrideController", ".physicMaterial", ".physicsMaterial2D",
        ".lighting", ".spriteatlas", ".spriteatlasv2", ".playable", ".signal", ".mask", ".preset", ".guiskin", ".fontsettings",
        ".shadervariants", ".terrainlayer", ".mixer", ".renderTexture", ".cubemap", ".flare", ".brush", ".giparams",
    };

    /// <summary>Whether e, an uncommitted file of the Unity project at folder that is no .meta and lies under no dropped folder, is what
    /// the editor may have rewritten by itself, by the rule above, and so goes under editor_rewrites/.</summary>
    public static bool EditorMade(string folder, Entry e)
    {
        var p = e.Path;
        if (EditorFolders.Any(f => p.StartsWith(f, StringComparison.OrdinalIgnoreCase))) return true;
        var ext = System.IO.Path.GetExtension(p);
        if (!p.Contains('/') && (ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase) || ext.Equals(".sln", StringComparison.OrdinalIgnoreCase) || ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase))) return true;
        if (e.Code.Trim() != "M" && e.Code != "MM") return false;
        if (p.Equals("Packages/packages-lock.json", StringComparison.OrdinalIgnoreCase)) return true;
        return Serialized.Contains(ext) && UnityYaml(System.IO.Path.Combine(folder, p));
    }

    static bool UnityYaml(string file)
    {
        try
        {
            using var s = File.OpenRead(file);
            var head = new byte[5];
            return s.Read(head, 0, 5) == 5 && Encoding.ASCII.GetString(head) == "%YAML";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Splits the uncommitted files of folder, by the rule above, into those under the editor's own folders, which are dropped,
    /// those the editor may have rewritten by itself, which go under editor_rewrites/, and every other file.</summary>
    public static (List<string> Dropped, List<string> Rewrites, List<string> Hand) Split(string folder, IReadOnlyList<Entry> entries)
    {
        var unity = WorkerGate.IsUnity(folder);
        static bool Meta(Entry e) => e.Path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
        var dropped = new HashSet<string>(entries.Where(e => unity && Dropped(e.Path)).Select(e => e.Path), StringComparer.OrdinalIgnoreCase);
        var hand = new HashSet<string>(entries.Where(e => !dropped.Contains(e.Path) && !Meta(e) && !(unity && EditorMade(folder, e))).Select(e => e.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries.Where(e => Meta(e) && !dropped.Contains(e.Path)))
        {
            var asset = e.Path[..^".meta".Length];
            if (!unity || hand.Any(h => h.Equals(asset, StringComparison.OrdinalIgnoreCase) || h.StartsWith(asset + "/", StringComparison.OrdinalIgnoreCase))) hand.Add(e.Path);
        }
        return ([.. dropped.Order(StringComparer.Ordinal)],
            [.. entries.Select(e => e.Path).Where(p => !hand.Contains(p) && !dropped.Contains(p)).Order(StringComparer.Ordinal)],
            [.. hand.Order(StringComparer.Ordinal)]);
    }

    /// <summary>Clears the worker worktree folder of an order that ended: its hidden Unity editor and the processes it left close, its
    /// empty shell tabs close, the files under the editor's own folders (Library, Temp, Logs, UserSettings, obj) are dropped, every other
    /// uncommitted file is copied under left/&lt;worktree name&gt; keeping its relative path, the files the editor may have rewritten by
    /// itself under its editor_rewrites/, with every tracked change as tracked.patch there, a HEAD no branch or remote holds gets a branch
    /// nst-left/&lt;worktree name&gt;, and the worktree is removed, keeping its branch. A worktree a tab still works in, or whose files
    /// could not be copied, stays. remove, when given, removes the cleared worktree instead of Orca, as git worktree remove does for one
    /// Orca does not list, returning null once removed, else why it stays. Returns whether it was removed and the line that names what
    /// was dropped, moved or kept.</summary>
    public static (bool Removed, string Note) Finish(IOrca orca, string folder, string left, Func<string?>? remove = null)
    {
        if (OperatingSystem.IsWindows())
        {
            try { UnityActions.CloseIn(TextWriter.Null, folder); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
            try { UnityActions.EndLeftovers(TextWriter.Null, folder); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }
        try
        {
            OrcaWorktrees.CloseShells(orca, folder);
            if (OrcaWorktrees.Terminals(orca, folder).Any(t => t.Agent.Length > 0)) return (false, "a tab still works in it, so it stays with that tab");
        }
        catch (InvalidOperationException) { }
        if (Status(folder) is not { } entries) return (false, "git status failed there, so it stays");
        var notes = new List<string>();
        if (entries.Count > 0)
        {
            var (dropped, rewrites, hand) = Split(folder, entries);
            var to = Path.Combine(left, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)));
            var under = Path.Combine(to, RewritesFolder);
            var copied = 0;
            try
            {
                bool Copy(string p, string root)
                {
                    var from = Path.Combine(folder, p);
                    if (!File.Exists(from)) return false;
                    var into = Path.Combine(root, p);
                    Directory.CreateDirectory(Path.GetDirectoryName(into)!);
                    File.Copy(from, into, overwrite: true);
                    return true;
                }
                foreach (var p in hand) Copy(p, to);
                foreach (var p in rewrites) if (Copy(p, under)) copied++;
                if (entries.Any(e => e.Tracked))
                {
                    var (dc, diff, _) = Proc.Run("git", ["-C", folder, "diff", "HEAD", "--binary"], folder, 60000);
                    if (dc != 0) return (false, "git diff failed there, so it stays");
                    if (diff.Length > 0)
                    {
                        Directory.CreateDirectory(to);
                        File.WriteAllText(Path.Combine(to, "tracked.patch"), diff, new UTF8Encoding(false));
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (false, $"copying its uncommitted files to {to} failed ({ChatWindow.Line(e.Message)}), so it stays: {string.Join(", ", hand.Concat(rewrites))}");
            }
            if (hand.Count > 0) notes.Add($"moved to {to}: {string.Join(", ", hand)}");
            if (rewrites.Count > 0) notes.Add($"{copied} file{(copied == 1 ? "" : "s")} the Unity editor may have rewritten by itself moved to {under}: {string.Join(", ", rewrites)}");
            if (dropped.Count > 0) notes.Add($"dropped {dropped.Count} file{(dropped.Count == 1 ? "" : "s")} under the Unity editor's own folders (Library, Temp, Logs, UserSettings, obj)");
            if (File.Exists(Path.Combine(to, "tracked.patch"))) notes.Add($"every tracked change kept as {Path.Combine(to, "tracked.patch")}");
        }
        // A HEAD that no branch or remote holds would be lost with the worktree, so it gets a branch first.
        var (hc, holders, _) = Proc.Run("git", ["-C", folder, "for-each-ref", "--contains", "HEAD", "--format=%(refname)", "refs/heads", "refs/remotes"], folder, 30000);
        if (hc == 0 && holders.Trim().Length == 0)
        {
            var name = "nst-left/" + Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            var (bc, _, be) = Proc.Run("git", ["-C", folder, "branch", name, "HEAD"], folder, 30000);
            if (bc != 0) return (false, $"its HEAD is on no branch and git branch {name} failed ({ChatWindow.Line(be.Trim())}), so it stays");
            notes.Add($"its HEAD, on no branch, kept as branch {name}");
        }
        var (ac, ahead, _) = Proc.Run("git", ["-C", folder, "rev-list", "--count", "HEAD", "--not", "--remotes"], folder, 30000);
        if (ac == 0 && int.TryParse(ahead.Trim(), out var n) && n > 0) notes.Add($"its branch keeps {n} commit{(n == 1 ? "" : "s")} not on origin");
        if (entries.Count > 0)
        {
            var (rc, _, re) = Proc.Run("git", ["-C", folder, "reset", "--hard", "-q"], folder, 60000);
            var (cc, _, ce) = rc == 0 ? Proc.Run("git", ["-C", folder, "clean", "-fdq"], folder, 60000) : (rc, "", re);
            if (cc != 0) return (false, string.Join("; ", notes.Append($"git could not drop its changes ({ChatWindow.Line(ce.Trim())}), so it stays")));
        }
        if ((remove is null ? WorktreeClearing.Remove(orca, folder) : remove()) is { } why) return (false, string.Join("; ", notes.Append("it stays: " + why)));
        return (true, string.Join("; ", notes.Prepend("removed")));
    }

    /// <summary>Clears every worktree noted for order, as Finish does, once the order ended; each worktree removed or kept goes into kept
    /// with its line, for the order's ## 남은 worktree. Returns a line per worktree.</summary>
    public static IReadOnlyList<string> EndOrder(IOrca orca, string session, long order, List<(string Tree, string Why)> kept)
    {
        var notes = new List<string>();
        if (order <= 0) return notes;
        var left = LeftFolder(session, order);
        foreach (var tree in Left(session, order))
        {
            var (removed, note) = Finish(orca, tree, left);
            if (removed) Forget(session, tree);
            kept.Add((tree, note));
            notes.Add($"the worktree {tree} order {order}'s earlier worker left: {note}");
        }
        return notes;
    }
}
