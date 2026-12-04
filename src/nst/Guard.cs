using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Judges a shell call before it runs, and refuses the ones that destroy work.</summary>
/// <remarks>It reads the command text without running it, so where it cannot tell what a shell would do, it refuses.</remarks>
public sealed class Guard(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string machineFile)
{
    static readonly HashSet<string> Deleters = ["rm", "rmdir", "remove-item", "ri", "rd", "del", "erase", "rimraf"];
    static readonly HashSet<string> ChangeDirectory = ["cd", "set-location", "sl", "pushd", "chdir"];
    static readonly HashSet<string> PosixShells = ["bash", "sh", "zsh", "dash", "ksh", "fish"];
    static readonly HashSet<string> PowerShells = ["pwsh", "powershell"];

    /// <summary>Prints why the call is refused and fails, or passes it with exit code 0.</summary>
    /// <remarks>Fails closed: a machine file it cannot read, or any error while judging, refuses the call and names the error.</remarks>
    [NstAction("guard", "judge a shell call run in cwd: refuse destructive git, protected repository deletes and AI co-author trailers")]
    public static int Check(TextWriter output, string command, string cwd = "")
    {
        string? reason;
        IReadOnlyDictionary<string, IReadOnlyList<string>>? machine = null;
        try { machine = Settings.Machine(); reason = null; }
        catch (Exception e) { reason = $"nst guard could not read this machine's file ({e.GetType().Name}: {e.Message}), so it refuses the call."; }
        if (machine is not null)
        {
            try { reason = new Guard(machine, Settings.Value("MachineFile")).Reason(command, cwd.Length > 0 ? cwd : Environment.CurrentDirectory); }
            catch (Exception e) { reason = $"nst guard failed while judging the call ({e.GetType().Name}: {e.Message}), so it refuses it."; }
        }
        if (reason is null) return 0;
        output.WriteLine(reason);
        return 1;
    }

    /// <summary>Why the shell command is refused, or null when it may run.</summary>
    /// <remarks>machine holds this machine's lists: ProtectedRepos (paths no call may delete) and AiCredit (patterns a commit message may not carry).
    /// A missing list refuses every call it would judge.</remarks>
    public string? Reason(string command, string cwd) => Judge(command, [cwd]);

    /// <summary>Judges command run in any of the folders it may run in; a null folder is one the guard cannot know, as after cd -.</summary>
    string? Judge(string command, IReadOnlyList<string?> cwds)
    {
        // A shell runs $(...) and backticks before the command around them, so their commands are judged first.
        foreach (var inner in Shell.Substitutions(command))
            if (Judge(inner, cwds) is { } refused) return refused;
        // Where each command may run: a cd counts for the next command only if it must have worked (&&), not at all if
        // it must have failed (||), and either way otherwise. Leaving ( ) may or may not undo it, so both count.
        List<string?> here = [.. cwds];
        List<string?>? previous = null;
        (List<string?> From, List<string?> To)? cd = null;
        var outer = new Stack<List<string?>>();
        var depth = 0;
        foreach (var (words, before, at) in Shell.Commands(command))
        {
            if (cd is { } moved) here = before switch { "&&" => moved.To, "||" => moved.From, _ => [.. moved.From.Union(moved.To)] };
            cd = null;
            for (; depth < at; depth++) outer.Push([.. here]);
            for (; depth > at; depth--) here = [.. outer.Pop().Union(here)];
            foreach (var reading in Shell.Readings(words))
            {
                var (program, args) = Shell.Program(reading);
                if (program.Contains('$')) return $"nst cannot tell which program {reading[0]} runs, so it refuses the call.";
                if (ChangeDirectory.Contains(program))
                {
                    List<string?> to = args is ["-"] ? previous ?? [null]
                        : args.FirstOrDefault(a => !a.StartsWith('-')) is { } target ? [.. here.Select(c => Locate(target, c))] : [Home];
                    cd = cd is { } other ? (other.From, [.. other.To.Union(to)]) : (here, to);
                    continue;
                }
                var reason = program switch
                {
                    "git" => Git(args, here),
                    "eval" => Judge(string.Join(' ', args), here),
                    _ when Deleters.Contains(program) => Delete(args, here),
                    _ when PosixShells.Contains(program) || PowerShells.Contains(program) || program == "cmd" => Nested(program, args, here),
                    _ => null,
                };
                if (reason is not null) return reason;
            }
            if (cd is { } left) previous = left.From;
        }
        return null;
    }

    /// <summary>Judges the command a shell is handed with -c, -Command or /c; a command it cannot read is refused.</summary>
    string? Nested(string program, List<string> args, List<string?> cwds)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (PosixShells.Contains(program) && a.Length > 1 && a[0] == '-' && a[1] != '-' && a.Contains('c'))
                return i + 1 < args.Count ? Judge(args[i + 1], cwds) : null;
            var flag = a.Length > 1 && a[0] is '-' or '/' ? a[1..].ToLowerInvariant() : "";
            if (PowerShells.Contains(program) && (flag == "ec" || flag.Length > 0 && "encodedcommand".StartsWith(flag, StringComparison.Ordinal)))
                return $"{program} -EncodedCommand hides the command it runs, so nst cannot judge it and refuses it.";
            if (PowerShells.Contains(program) && flag.Length > 0 && "command".StartsWith(flag, StringComparison.Ordinal))
                return Judge(string.Join(' ', args[(i + 1)..]), cwds);
            if (program == "cmd" && a.StartsWith('/') && flag is "c" or "k")
                return Judge(string.Join(' ', args[(i + 1)..]), cwds);
        }
        return null;
    }

    string Missing(string list, string what) =>
        $"This machine's file ({machineFile}) has no {list} list, so nst refuses every {what}.";

    string? Git(List<string> words, List<string?> cwds)
    {
        var i = 0;
        while (i < words.Count && words[i].StartsWith('-')) i += words[i] is "-C" or "-c" ? 2 : 1;
        if (i >= words.Count) return null;
        var sub = words[i];
        var a = words[(i + 1)..];
        if (sub == "commit") return Commit(a, cwds);
        bool Has(string? longFlag, char shortFlag = '\0') => a.Any(w => w == longFlag || shortFlag != '\0' && w.Length > 1 && w[0] == '-' && w[1] != '-' && w.Contains(shortFlag));
        var destroys = sub switch
        {
            "reset" => Has("--hard"),
            "clean" => !Has("--dry-run", 'n'),
            "push" => Has("--force", 'f') || Has("--mirror") || a.Any(w => w.StartsWith("--force-with-lease") || w.StartsWith('+')),
            // Any name but a new branch may be a path, which checkout restores over unstaged changes; git switch changes branch.
            "checkout" => Has("--force", 'f') || !a.Contains("-b") && a.Any(w => !w.StartsWith('-')),
            "switch" => Has("--force", 'f') || Has("--discard-changes"),
            "restore" => !Has("--staged", 'S') || Has("--worktree", 'W'),
            "stash" => a.FirstOrDefault() is "drop" or "clear",
            "branch" => Has(null, 'D') || Has("--delete", 'd') && Has("--force", 'f'),
            _ => false,
        };
        return destroys ? $"git {sub} as written throws away work or rewrites shared history, so nst refuses it. Keep the work and take a path that does not discard it; git switch changes branch." : null;
    }

    /// <summary>Refuses a commit whose message, as git assembles it from -m, --message and -F, matches an AiCredit pattern.</summary>
    /// <remarks>A message reused from another commit, or a file it cannot read, refuses the commit.</remarks>
    string? Commit(List<string> a, List<string?> cwds)
    {
        if (!machine.TryGetValue("AiCredit", out var credit)) return Missing("AiCredit", "commit");
        var paragraphs = new List<string>();
        for (var i = 0; i < a.Count; i++)
        {
            string? Next() => i + 1 < a.Count ? a[++i] : null;
            var w = a[i];
            var (kind, value) = w switch
            {
                "-m" or "--message" => ('m', Next()),
                "-F" or "--file" or "-t" or "--template" => ('f', Next()),
                "-C" or "-c" or "--reuse-message" or "--reedit-message" => ('r', Next()),
                _ when w.StartsWith("--message=", StringComparison.Ordinal) => ('m', w[(w.IndexOf('=') + 1)..]),
                _ when w.StartsWith("--file=", StringComparison.Ordinal) || w.StartsWith("--template=", StringComparison.Ordinal) => ('f', w[(w.IndexOf('=') + 1)..]),
                _ when w.StartsWith("--reuse-message=", StringComparison.Ordinal) || w.StartsWith("--reedit-message=", StringComparison.Ordinal) => ('r', ""),
                _ when w.Length > 1 && w[0] == '-' && w[1] != '-' && w.IndexOfAny(['m', 'F', 't', 'C', 'c']) is var k and > 0 =>
                    (w[k] == 'm' ? 'm' : w[k] is 'F' or 't' ? 'f' : 'r', k + 1 < w.Length ? w[(k + 1)..] : Next()),
                _ => ('\0', null),
            };
            if (kind == 'r') return "nst cannot read a message reused from another commit, so it refuses the commit. Write the message with -m.";
            if (value is null) continue;
            if (kind == 'm') paragraphs.Add(value);
            else if (kind == 'f')
            {
                var paths = cwds.Select(c => value == "-" ? null : Locate(value, c)).ToList();
                if (paths.Any(p => p is null || !File.Exists(p))) return $"nst cannot read the commit message file {value}, so it refuses the commit.";
                paragraphs.AddRange(paths.Distinct().Select(p => File.ReadAllText(p!)));
            }
        }
        var message = string.Join("\n\n", paragraphs);
        return credit.Any(p => Regex.IsMatch(message, p, RegexOptions.IgnoreCase))
            ? "A commit does not carry an AI co-author trailer or credit line. Drop it and commit again." : null;
    }

    string? Delete(List<string> args, List<string?> cwds)
    {
        if (!machine.TryGetValue("ProtectedRepos", out var repos)) return Missing("ProtectedRepos", "delete");
        foreach (var target in args.Where(a => !a.StartsWith('-')))
            foreach (var cwd in cwds)
            {
                if (Locate(target, cwd) is not { } path) return $"nst cannot tell which folder {target} names here, so it refuses the delete.";
                var under = Folder(path);
                var hit = repos.Select(Settings.Full).FirstOrDefault(repo => Folder(repo).StartsWith(under, StringComparison.OrdinalIgnoreCase));
                if (hit is not null) return $"This deletes {hit} or a folder holding it, a repository nst never deletes.";
            }
        return null;
    }

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The full path a shell word names from cwd, or null when the guard cannot tell: a relative word where cwd is
    /// not known, or a word holding a variable other than the home folder.</summary>
    static string? Locate(string word, string? cwd)
    {
        var w = word.Replace('\\', '/');
        foreach (var home in new[] { "~", "$HOME", "${HOME}", "$env:USERPROFILE", "%USERPROFILE%" })
            if (w == home || w.StartsWith(home + "/", StringComparison.OrdinalIgnoreCase)) { w = Home.Replace('\\', '/') + w[home.Length..]; break; }
        if (w.Contains('$') || Regex.IsMatch(w, "%[^%]+%")) return null;
        if (Regex.Match(w, "^/([a-zA-Z])(/|$)") is { Success: true } drive) w = drive.Groups[1].Value + ":/" + w[drive.Length..];
        // A word with a wildcard names the folder the wildcard sits in.
        var wildcard = w.IndexOfAny(['*', '?', '[']);
        if (wildcard >= 0) w = w[..(w.LastIndexOf('/', wildcard) + 1)];
        if (Path.IsPathRooted(w)) return Path.GetFullPath(w);
        return cwd is null ? null : Path.GetFullPath(Path.Combine(cwd, w.Length == 0 ? "." : w));
    }

    static string Folder(string path) => path.TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
}
