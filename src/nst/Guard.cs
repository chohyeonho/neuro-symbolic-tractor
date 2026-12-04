using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Judges a shell call before it runs, and refuses the ones that destroy work.</summary>
/// <remarks>It reads the command text without running it and fails closed: a shell form it does not fully read is refused.</remarks>
public sealed class Guard(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string machineFile)
{
    static readonly HashSet<string> Deleters = ["rm", "rmdir", "remove-item", "ri", "rd", "del", "erase", "rimraf"];
    static readonly HashSet<string> ChangeDirectory = ["cd", "set-location", "sl", "pushd", "chdir"];
    static readonly HashSet<string> PosixShells = ["bash", "sh", "zsh", "dash", "ksh"];
    static readonly HashSet<string> PowerShells = ["pwsh", "powershell"];
    static readonly HashSet<string> OtherShells = ["fish", "csh", "tcsh", "nu", "xonsh", "elvish", "ash", "mksh", "yash", "busybox", "wsl", "rc", "osh", "ion"];
    static readonly HashSet<string> Evaluators = ["eval", "iex", "invoke-expression"];

    /// <summary>Programs that run a command given in their arguments, which nst does not read.</summary>
    static readonly HashSet<string> Runners =
    [
        "env", "xargs", "nohup", "timeout", "nice", "ionice", "watch", "parallel", "setsid", "stdbuf", "flock", "chroot", "doas",
        "su", "runas", "strace", "ltrace", "script", "unbuffer", "npx", "start", "start-process", "saps", "invoke-command", "icm",
        "foreach-object", "%",
    ];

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

    static string Unread(string what) =>
        $"nst guard reads only plain commands joined by ;, &&, || or |, and this call holds {what}, so it refuses it. Write it as plain commands.";

    /// <summary>Judges command run in any of the folders it may run in; a null folder is one the guard cannot know, as after cd -.</summary>
    string? Judge(string command, IReadOnlyList<string?> cwds, bool cmd = false)
    {
        var (commands, unread) = Shell.Read(command, cmd);
        if (unread is not null) return Unread(unread);
        // Where each command may run: a cd counts for the next command only if it must have worked (&&), not at all if
        // it must have failed (||), and either way otherwise.
        List<string?> here = [.. cwds];
        List<string?>? previous = null;
        (List<string?> From, List<string?> To)? cd = null;
        foreach (var (words, before) in commands)
        {
            if (cd is { } moved) here = before switch { "&&" => moved.To, "||" => moved.From, _ => [.. moved.From.Union(moved.To)] };
            cd = null;
            foreach (var reading in Shell.Readings(words))
            {
                var (program, args) = Shell.Program(reading);
                if (program.IndexOfAny(['$', '*', '?', '[']) >= 0) return $"nst cannot tell which program {reading[0]} runs, so it refuses the call.";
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
                    "find" when args.Any(a => a is "-exec" or "-execdir" or "-ok" or "-okdir") => Unread("find running a command"),
                    _ when Evaluators.Contains(program) => Judge(string.Join(' ', args), here),
                    _ when Deleters.Contains(program) => Delete(args, here),
                    _ when PosixShells.Contains(program) => Posix(program, args, here),
                    _ when PowerShells.Contains(program) => PowerShell(program, args, here),
                    "cmd" => Cmd(args, here),
                    _ when OtherShells.Contains(program) => Unread($"{program}, a shell nst does not read"),
                    _ when Runners.Contains(program) && args.Count > 0 => Unread($"{program}, which runs a command nst does not read"),
                    _ => null,
                };
                if (reason is not null) return reason;
            }
            if (cd is { } left) previous = left.From;
        }
        return null;
    }

    /// <summary>Judges the command a POSIX shell is handed with -c; a shell reading standard input is refused, a script file passes.</summary>
    string? Posix(string program, List<string> args, List<string?> cwds)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a.Length > 1 && a[0] == '-' && a[1] != '-' && a.Contains('c'))
                return i + 1 < args.Count ? Judge(args[i + 1], cwds) : Unread($"{program} -c with no command");
            if (a is "-o" or "+o" or "-O" or "+O" or "--rcfile" or "--init-file") i++;
            else if (!a.StartsWith('-') && !a.StartsWith('+')) return null;
        }
        return Unread($"{program} reading its commands from standard input");
    }

    static readonly string[] PowerShellValues = ["executionpolicy", "windowstyle", "inputformat", "outputformat", "version", "psconsolefile", "configurationname", "settingsfile", "custompipename"];

    /// <summary>Judges the command PowerShell is handed with -Command or as its first word; -EncodedCommand and standard input are refused.</summary>
    string? PowerShell(string program, List<string> args, List<string?> cwds)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a.Length < 2 || a[0] is not ('-' or '/')) return Judge(string.Join(' ', args[i..]), cwds);
            var flag = a[1..].Split(':')[0].ToLowerInvariant();
            if (flag is "ep" or "ex" or "w" or "if" or "of" or "o" or "v" or "config" or "settings" || flag.Length >= 3 && PowerShellValues.Any(v => v.StartsWith(flag, StringComparison.Ordinal)))
                i++;
            else if (flag is "e" or "ec" || flag.Length >= 2 && "encodedcommand".StartsWith(flag, StringComparison.Ordinal))
                return Unread($"{program} -EncodedCommand, whose command is hidden");
            else if (flag is "wd" || flag.Length >= 2 && "workingdirectory".StartsWith(flag, StringComparison.Ordinal))
                return Unread($"{program} -WorkingDirectory, which runs its command in another folder");
            else if ("command".StartsWith(flag, StringComparison.Ordinal))
                return args[(i + 1)..] is [] or ["-"] ? Unread($"{program} reading its commands from standard input") : Judge(string.Join(' ', args[(i + 1)..]), cwds);
            else if ("file".StartsWith(flag, StringComparison.Ordinal)) return null;
        }
        return Unread($"{program} reading its commands from standard input");
    }

    /// <summary>Judges the command cmd is handed with /c or /k, as cmd reads it; anything else is refused.</summary>
    string? Cmd(List<string> args, List<string?> cwds)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (!a.StartsWith('/')) break;
            if (a.Length > 1 && char.ToLowerInvariant(a[1]) is 'c' or 'k')
                return Judge(string.Join(' ', args[(i + 1)..].Prepend(a[2..])).Trim(), cwds, cmd: true);
        }
        return Unread("cmd without /c or /k");
    }

    string Missing(string list, string what) =>
        $"This machine's file ({machineFile}) has no {list} list, so nst refuses every {what}.";

    /// <summary>Git options before the subcommand that take a value in the next word.</summary>
    static readonly HashSet<string> GitValues = ["-c", "--git-dir", "--work-tree", "--namespace", "--config-env", "--super-prefix"];

    string? Git(List<string> words, List<string?> cwds)
    {
        var i = 0;
        // git -C moves git, and so the files it reads, into that folder; each one counts from the last.
        List<string?> here = [.. cwds];
        for (; i < words.Count && words[i].StartsWith('-'); i++)
        {
            var w = words[i];
            var value = w == "-C" || GitValues.Contains(w) ? (i + 1 < words.Count ? words[++i] : "") : w.Contains('=') ? w[(w.IndexOf('=') + 1)..] : "";
            if (w == "-C") here = [.. here.Select(c => Locate(value, c))];
            if (w is "-c" or "--config-env" || w.StartsWith("--config-env=", StringComparison.Ordinal))
                if (value.StartsWith("alias.", StringComparison.OrdinalIgnoreCase)) return Unread("a git alias set on the command line");
        }
        if (i >= words.Count) return null;
        var sub = words[i];
        var a = words[(i + 1)..];
        if (sub == "commit") return Commit(a, here);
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

    /// <summary>Refuses a commit whose message, as git assembles it from -m, -F and --trailer, matches an AiCredit pattern.</summary>
    /// <remarks>A message nst cannot see, from an editor, another commit, a variable or a file it cannot read, refuses the commit.</remarks>
    string? Commit(List<string> a, List<string?> cwds)
    {
        if (!machine.TryGetValue("AiCredit", out var credit)) return Missing("AiCredit", "commit");
        var (paragraphs, trailers, given) = (new List<string>(), new List<string>(), false);
        for (var i = 0; i < a.Count; i++)
        {
            string? Next() => i + 1 < a.Count ? a[++i] : null;
            var w = a[i];
            var eq = w.IndexOf('=');
            var name = w.StartsWith("--", StringComparison.Ordinal) && eq > 0 ? w[..eq] : w;
            string? Value() => name == w ? Next() : w[(eq + 1)..];
            var cluster = w.Length > 1 && w[0] == '-' && w[1] != '-' ? w.IndexOfAny(['m', 'F', 't', 'C', 'c']) : -1;
            var (kind, value) = name switch
            {
                "-m" or "--message" => ('m', Value()),
                "-F" or "--file" => ('f', Value()),
                "-t" or "--template" => ('t', Value()),
                "--trailer" => ('T', Value()),
                "-C" or "-c" or "--reuse-message" or "--reedit-message" or "--fixup" or "--squash" => ('r', ""),
                "--edit" => ('e', ""),
                _ when w.Length > 1 && w[0] == '-' && w[1] != '-' && w[1..(cluster > 0 ? cluster : w.Length)].Contains('e') => ('e', ""),
                _ when cluster > 0 => (w[cluster] switch { 'm' => 'm', 'F' => 'f', 't' => 't', _ => 'r' }, cluster + 1 < w.Length ? w[(cluster + 1)..] : Next()),
                _ => ('\0', null),
            };
            if (kind == 'r') return "nst cannot read a message git takes from another commit, so it refuses the commit. Write the message with -m.";
            if (kind == 'e') return "nst cannot read a message edited in an editor, so it refuses the commit. Write the message with -m.";
            if (value is null) continue;
            if (value.Contains('$')) return $"nst cannot read {value}, which a shell may expand, so it refuses the commit.";
            if (kind == 'm') { paragraphs.Add(value); given = true; }
            else if (kind == 'T')
                trailers.Add(value.IndexOfAny([':', '=']) is var s and > 0 ? $"{value[..s].Trim()}: {value[(s + 1)..].Trim()}" : value);
            else if (kind is 'f' or 't')
            {
                var paths = cwds.Select(c => value == "-" ? null : Locate(value, c)).ToList();
                if (paths.Any(p => p is null || !File.Exists(p))) return $"nst cannot read the commit message file {value}, so it refuses the commit.";
                paragraphs.AddRange(paths.Distinct().Select(p => File.ReadAllText(p!)));
                given |= kind == 'f';
            }
        }
        if (!given) return "nst cannot read a message git takes from an editor or an earlier commit, so it refuses the commit. Write the message with -m.";
        var message = string.Join("\n\n", paragraphs.Append(string.Join('\n', trailers)));
        return credit.Any(p => Regex.IsMatch(message, p, RegexOptions.IgnoreCase))
            ? "A commit does not carry an AI co-author trailer or credit line. Drop it and commit again." : null;
    }

    string? Delete(List<string> args, List<string?> cwds)
    {
        if (!machine.TryGetValue("ProtectedRepos", out var repos)) return Missing("ProtectedRepos", "delete");
        // Words after -- are paths even when they start with a dash.
        var end = args.IndexOf("--");
        var targets = args.Where((a, i) => end >= 0 && i > end || (end < 0 || i < end) && !a.StartsWith('-'));
        foreach (var target in targets)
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
        foreach (var home in new[] { "~", "$HOME", "$env:USERPROFILE", "%USERPROFILE%" })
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
