namespace Nst;

/// <summary>Judges a shell call before it runs: it lets run only calls whose every command fits a shape the allowlist names.</summary>
/// <remarks>Deny by default. allow returns the shapes a setting lists, or null; hooked tells whether a folder's repository
/// has nst's commit-msg hook, which checks the message git stores.</remarks>
public sealed class Guard(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string machineFile, Func<string, string?> allow, Func<string, bool> hooked)
{
    /// <summary>Prints why the call is refused and fails, or passes it with exit code 0.</summary>
    /// <remarks>Fails closed: a machine file it cannot read, or any error while judging, refuses the call and names the error.</remarks>
    [NstAction("guard", "judge a shell call run in cwd: run only commands that fit the allowlist in Directory.Build.props")]
    public static int Check(TextWriter output, string command, string cwd = "")
    {
        string? reason;
        IReadOnlyDictionary<string, IReadOnlyList<string>>? machine = null;
        try { machine = Settings.Machine(); reason = null; }
        catch (Exception e) { reason = $"nst guard could not read this machine's file ({e.GetType().Name}: {e.Message}), so it refuses the call."; }
        if (machine is not null)
        {
            try
            {
                var guard = new Guard(machine, Settings.Value("MachineFile"), Settings.Find, CommitHook.Installed);
                reason = guard.Reason(command, cwd.Length > 0 ? cwd : Environment.CurrentDirectory);
            }
            catch (Exception e) { reason = $"nst guard failed while judging the call ({e.GetType().Name}: {e.Message}), so it refuses it."; }
        }
        if (reason is null) return 0;
        output.WriteLine(reason);
        return 1;
    }

    /// <summary>Why the shell call, run in cwd, is refused, or null when it may run.</summary>
    public string? Reason(string call, string cwd)
    {
        var (commands, unread) = Shell.Read(call);
        if (unread is not null)
            return $"nst guard reads only plain commands of plain words joined by ;, &&, || or |, and this call holds {unread}, so it refuses it.";
        foreach (var words in commands)
            if (Judge(words, cwd) is { } refused) return refused;
        return null;
    }

    string? Judge(List<string> words, string cwd)
    {
        var program = words[0];
        var setting = "Allow." + program;
        if (!program.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_') || allow(setting) is not { } shapes)
            return $"{program} is not in nst's allowlist, so nst refuses it. To let it run, add {setting} to Directory.Build.props.";
        var args = words[1..];
        var doomed = new List<int>();
        if (!shapes.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Any(shape => { doomed.Clear(); return Fits(shape.Split(' ', StringSplitOptions.RemoveEmptyEntries), 0, args, 0, doomed); }))
            return $"{string.Join(' ', words)} fits no shape in {setting}, so nst refuses it. To let it run, add its shape to {setting} in Directory.Build.props.";
        foreach (var at in doomed)
            if (Protected(args[at], cwd) is { } refused) return refused;
        if (program == "git" && args is ["commit", ..] && !hooked(cwd))
            return "nst lets git commit run only in a repository with nst's commit-msg hook, which checks the stored message for AI credit lines. Run nst commit-hook there first.";
        return null;
    }

    /// <summary>Whether args from a fit the shape from s; the indexes of args that a {deleted} matched go to doomed.</summary>
    /// <remarks>{name} is a branch or file name, {path} a path, {deleted} a path the call deletes, {text} any word that is not a
    /// flag and {any} any word. A placeholder followed by ... matches one or more words.</remarks>
    static bool Fits(string[] shape, int s, List<string> args, int a, List<int> doomed)
    {
        if (s == shape.Length) return a == args.Count;
        var token = shape[s];
        var many = token.EndsWith("...", StringComparison.Ordinal);
        if (many) token = token[..^3];
        if (a == args.Count || !Matches(token, args[a])) return false;
        var mark = token == "{deleted}";
        if (mark) doomed.Add(a);
        if (many && Fits(shape, s, args, a + 1, doomed) || Fits(shape, s + 1, args, a + 1, doomed)) return true;
        if (mark) doomed.RemoveAt(doomed.Count - 1);
        return false;
    }

    static bool Matches(string token, string word) => token switch
    {
        "{name}" => word[0] is not ('-' or '.') && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/'),
        "{path}" or "{deleted}" => word[0] is not ('-' or '+') && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or ':' or '~' or '+' or '@' or '='),
        "{text}" => word[0] != '-',
        "{any}" => true,
        _ => word == token,
    };

    /// <summary>Why deleting word from cwd is refused: it names a ProtectedRepos path or a folder holding one.</summary>
    string? Protected(string word, string cwd)
    {
        if (!machine.TryGetValue("ProtectedRepos", out var repos))
            return $"This machine's file ({machineFile}) has no ProtectedRepos list, so nst refuses every delete.";
        var under = Folder(Locate(word, cwd));
        var hit = repos.Select(Settings.Full).FirstOrDefault(repo => Folder(repo).StartsWith(under, StringComparison.OrdinalIgnoreCase));
        return hit is null ? null : $"This deletes {hit} or a folder holding it, a repository nst never deletes.";
    }

    /// <summary>The full path a plain word names from cwd; on Windows, Git Bash's /c/ is the C: drive.</summary>
    static string Locate(string word, string cwd)
    {
        var w = word == "~" || word.StartsWith("~/", StringComparison.Ordinal)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + word[1..]
            : word;
        if (OperatingSystem.IsWindows() && w.Length >= 2 && w[0] == '/' && char.IsAsciiLetter(w[1]) && (w.Length == 2 || w[2] == '/'))
            w = w[1] + ":/" + w[2..];
        return Path.GetFullPath(Path.Combine(cwd, w));
    }

    static string Folder(string path) => path.TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
}
