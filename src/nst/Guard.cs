using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Judges every shell call an agent session makes in bypass mode, and refuses the ones that destroy work.</summary>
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
    public string? Reason(string command, string cwd) => Judge(command, cwd);

    /// <summary>Judges command run in cwd; a null cwd means the folder is no longer known, after cd -.</summary>
    string? Judge(string command, string? cwd)
    {
        // A shell runs $(...) and backticks before the command around them, so their commands are judged first.
        foreach (var inner in Shell.Substitutions(command))
            if (Judge(inner, cwd) is { } refused) return refused;
        string? previous = null;
        foreach (var words in Shell.Commands(command))
        {
            var (program, args) = Shell.Program(words);
            if (ChangeDirectory.Contains(program))
            {
                if (args is ["-"]) (cwd, previous) = (previous, cwd);
                else (previous, cwd) = (cwd, args.FirstOrDefault(a => !a.StartsWith('-')) is { } to ? Locate(to, cwd) : Home);
                continue;
            }
            var reason = program switch
            {
                "git" => Git(args),
                "eval" => Judge(string.Join(' ', args), cwd),
                _ when Deleters.Contains(program) => Delete(args, cwd),
                _ when PosixShells.Contains(program) || PowerShells.Contains(program) || program == "cmd" => Nested(program, args, cwd),
                _ => null,
            };
            if (reason is not null) return reason;
        }
        return null;
    }

    /// <summary>Judges the command a shell is handed with -c, -Command or /c; a command it cannot read is refused.</summary>
    string? Nested(string program, List<string> args, string? cwd)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (PosixShells.Contains(program) && a.Length > 1 && a[0] == '-' && a[1] != '-' && a.Contains('c'))
                return i + 1 < args.Count ? Judge(args[i + 1], cwd) : null;
            var flag = a.Length > 1 && a[0] is '-' or '/' ? a[1..].ToLowerInvariant() : "";
            if (PowerShells.Contains(program) && (flag == "ec" || flag.Length > 0 && "encodedcommand".StartsWith(flag, StringComparison.Ordinal)))
                return $"{program} -EncodedCommand hides the command it runs, so nst cannot judge it and refuses it.";
            if (PowerShells.Contains(program) && flag.Length > 0 && "command".StartsWith(flag, StringComparison.Ordinal))
                return Judge(string.Join(' ', args[(i + 1)..]), cwd);
            if (program == "cmd" && a.StartsWith('/') && flag is "c" or "k")
                return Judge(string.Join(' ', args[(i + 1)..]), cwd);
        }
        return null;
    }

    string Missing(string list, string what) =>
        $"This machine's file ({machineFile}) has no {list} list, so nst refuses every {what}.";

    string? Git(List<string> words)
    {
        var i = 0;
        while (i < words.Count && words[i].StartsWith('-')) i += words[i] is "-C" or "-c" ? 2 : 1;
        if (i >= words.Count) return null;
        var sub = words[i];
        var a = words[(i + 1)..];
        if (sub == "commit")
            return !machine.TryGetValue("AiCredit", out var credit) ? Missing("AiCredit", "commit")
                : Messages(a).Any(m => credit.Any(p => Regex.IsMatch(m, p, RegexOptions.IgnoreCase))) ? "A commit does not carry an AI co-author trailer or credit line. Drop it and commit again."
                : null;
        bool Has(string? longFlag, char shortFlag = '\0') => a.Any(w => w == longFlag || shortFlag != '\0' && w.Length > 1 && w[0] == '-' && w[1] != '-' && w.Contains(shortFlag));
        var destroys = sub switch
        {
            "reset" => Has("--hard"),
            "clean" => !Has("--dry-run", 'n'),
            "push" => Has("--force", 'f') || Has("--mirror") || a.Any(w => w.StartsWith("--force-with-lease") || w.StartsWith('+')),
            "checkout" => Has("--force", 'f') || a.Contains("--") || a.Contains("."),
            "switch" => Has("--force", 'f') || Has("--discard-changes"),
            "restore" => !Has("--staged", 'S') || Has("--worktree", 'W'),
            "stash" => a.FirstOrDefault() is "drop" or "clear",
            "branch" => Has(null, 'D') || Has("--delete", 'd') && Has("--force", 'f'),
            _ => false,
        };
        return destroys ? $"git {sub} as written throws away work or rewrites shared history, so nst refuses it. Keep the work and take a path that does not discard it." : null;
    }

    /// <summary>The messages a git commit's arguments give: -m, --message and short flags ending in m, such as -am.</summary>
    static IEnumerable<string> Messages(List<string> a)
    {
        for (var i = 0; i < a.Count; i++)
        {
            var w = a[i];
            if (w is "-m" or "--message") { if (i + 1 < a.Count) yield return a[++i]; }
            else if (w.StartsWith("--message=", StringComparison.Ordinal)) yield return w["--message=".Length..];
            else if (w.Length > 1 && w[0] == '-' && w[1] != '-')
                for (var k = 1; k < w.Length; k++)
                {
                    // -C, -c, -F and -t take a value, which is not a message.
                    if (w[k] is 'C' or 'c' or 'F' or 't') { if (k + 1 == w.Length) i++; break; }
                    if (w[k] != 'm') continue;
                    if (k + 1 < w.Length) yield return w[(k + 1)..];
                    else if (i + 1 < a.Count) yield return a[++i];
                    break;
                }
        }
    }

    string? Delete(List<string> args, string? cwd)
    {
        if (!machine.TryGetValue("ProtectedRepos", out var repos)) return Missing("ProtectedRepos", "delete");
        foreach (var target in args.Where(a => !a.StartsWith('-')))
        {
            if (Locate(target, cwd) is not { } path) return $"nst cannot tell which folder {target} is after cd -, so it refuses the delete.";
            var under = Folder(path);
            var hit = repos.Select(Settings.Full).FirstOrDefault(repo => Folder(repo).StartsWith(under, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return $"This deletes {hit} or a folder holding it, a repository nst never deletes.";
        }
        return null;
    }

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The full path a shell word names from cwd, or null when the word is relative and cwd is not known.</summary>
    static string? Locate(string word, string? cwd)
    {
        var w = word.Replace('\\', '/');
        foreach (var home in new[] { "~", "$HOME", "${HOME}", "$env:USERPROFILE", "%USERPROFILE%" })
            if (w == home || w.StartsWith(home + "/", StringComparison.OrdinalIgnoreCase)) { w = Home.Replace('\\', '/') + w[home.Length..]; break; }
        if (Regex.Match(w, "^/([a-zA-Z])(/|$)") is { Success: true } drive) w = drive.Groups[1].Value + ":/" + w[drive.Length..];
        // A word with a wildcard names the folder the wildcard sits in.
        var wildcard = w.IndexOfAny(['*', '?', '[']);
        if (wildcard >= 0) w = w[..(w.LastIndexOf('/', wildcard) + 1)];
        if (Path.IsPathRooted(w)) return Path.GetFullPath(w);
        return cwd is null ? null : Path.GetFullPath(Path.Combine(cwd, w.Length == 0 ? "." : w));
    }

    static string Folder(string path) => path.TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
}
