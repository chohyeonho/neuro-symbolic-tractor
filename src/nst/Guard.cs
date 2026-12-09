
namespace Nst;

/// <summary>Judges a shell call before it runs: it lets run only calls whose every command fits a shape the allowlist names.</summary>
/// <remarks>Deny by default: a program runs only with an Allow setting that lists its shapes. hooked tells whether a folder's repository
/// has nst's commit-msg hook, which checks the message git stores.</remarks>
public sealed class Guard(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string machineFile, Func<string, bool> hooked)
{
    /// <summary>Prints why the call is refused and fails, or passes it with exit code 0.</summary>
    /// <remarks>Fails closed: a machine file it cannot read, or any error while judging, throws, and the action prints it and fails.</remarks>
    [NstAction("guard", "judge a shell call run in cwd: run only commands that fit the allowlist in Directory.Build.props", 3)]
    public static int Check(TextWriter output, string command, string cwd = "")
    {
        var guard = new Guard(Settings.Machine(), Settings.Value("MachineFile"), CommitHook.Installed);
        if (guard.Reason(command, cwd.Length > 0 ? cwd : Environment.CurrentDirectory) is not { } reason) return 0;
        output.WriteLine(reason);
        return 1;
    }

    /// <summary>Why the shell call, run in cwd, is refused, or null when it may run.</summary>
    /// <remarks>The commit hook is checked before any command runs, so a delete or a program other than git in the same call, before
    /// the commit or beside it in a pipe, could remove or replace it first: a call that commits runs only git and deletes nothing.</remarks>
    public string? Reason(string call, string cwd)
    {
        var (commands, unread) = Shell.Read(call);
        if (unread is not null)
            return $"nst guard reads only plain commands of plain words joined by ;, &&, || or |, and this call holds {unread}, so it refuses it.";
        var (writes, commits) = (false, false);
        foreach (var words in commands)
        {
            if (Judge(words, cwd, out var deleting) is { } refused) return refused;
            writes |= deleting || words[0] != "git";
            commits |= words is ["git", "commit", ..];
        }
        return writes && commits
            ? "nst runs git commit only in a call of git commands that delete nothing: a delete could remove the commit-msg hook nst checked before the call ran, and dotnet runs the workspace's own code, which could replace it. Run them and the commit as separate calls."
            : null;
    }

    /// <summary>Why the command words is refused, or null; deleting tells whether it deletes a path.</summary>
    string? Judge(List<string> words, string cwd, out bool deleting)
    {
        deleting = false;
        var program = words[0];
        var setting = "Allow." + program;
        if (!program.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_') || Settings.Find(setting) is not { } shapes)
            return $"{program} is not in nst's allowlist, so nst refuses it. To let it run, add {setting} to Directory.Build.props.";
        var args = words[1..];
        var marked = new List<(int At, string Slot)>();
        if (!shapes.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Any(shape => { marked.Clear(); return Fits(shape.Split(' ', StringSplitOptions.RemoveEmptyEntries), 0, args, 0, marked); }))
            return $"{string.Join(' ', words)} fits no shape in {setting}, so nst refuses it. To let it run, add its shape to {setting} in Directory.Build.props.";
        foreach (var (at, slot) in marked)
            if ((slot == "{deleted}" ? Protected(args[at], cwd) : Fixed(args[at], cwd)) is { } refused) return refused;
        deleting = marked.Any(m => m.Slot == "{deleted}");
        if (program == "git" && args is ["commit", ..] && !hooked(cwd))
            return "nst lets git commit run only in a repository with nst's commit-msg hook, which checks the stored message for AI credit lines. Run nst commit-hook there first.";
        return null;
    }

    /// <summary>Whether args from a fit the shape from s; the indexes of args that a {deleted} or a {project} matched go to marked.</summary>
    /// <remarks>{name} is a branch or file name, {path} a path no program reads as a switch or response file, {deleted} such a path the
    /// call deletes, {project} such a path that must be one the machine file's BuildProjects names, {text} any word that is not a
    /// flag and {any} any word. A placeholder followed by ... matches one or more words.</remarks>
    static bool Fits(string[] shape, int s, List<string> args, int a, List<(int At, string Slot)> marked)
    {
        if (s == shape.Length) return a == args.Count;
        var token = shape[s];
        var many = token.EndsWith("...", StringComparison.Ordinal);
        if (many) token = token[..^3];
        if (a == args.Count || !Matches(token, args[a])) return false;
        var mark = token is "{deleted}" or "{project}";
        if (mark) marked.Add((a, token));
        if (many && Fits(shape, s, args, a + 1, marked) || Fits(shape, s + 1, args, a + 1, marked)) return true;
        if (mark) marked.RemoveAt(marked.Count - 1);
        return false;
    }

    /// <summary>Why building or testing the project word names from cwd is refused: the machine file's BuildProjects does not name it,
    /// or the folder that holds its whole source, its repository, shares a folder with a place nst's edit, write and move change.</summary>
    /// <remarks>A build or a test runs what its project files, build files and test code say, so a project the engine could write,
    /// or one beside files it could write, would run the engine's own code. The rule is about places only: it names no language
    /// and no program. The places are the WorkRoots and cwd, as FileActions.Places has them for an action run in cwd.</remarks>
    string? Fixed(string word, string cwd)
    {
        if (!Resolvable(word))
            return $"nst cannot tell which project {word} names, so nst refuses building or testing it.";
        var full = Locate(word, cwd);
        if (!machine.TryGetValue("BuildProjects", out var listed) || !listed.Select(Settings.Full).Any(p => string.Equals(p.TrimEnd('/', '\\'), full.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase)))
            return $"{word} is not one of the projects BuildProjects in this machine's file ({machineFile}) names, so nst refuses building or testing it: a project nst does not name could be one the engine wrote.";
        var top = Folder(Top(full));
        var places = (machine.TryGetValue(WorkRoots.Key, out var roots) ? roots.Where(r => r.Trim().Length > 0).Select(Settings.Full) : []).Append(cwd);
        var shared = places.Select(p => Folder(Path.GetFullPath(p))).FirstOrDefault(p =>
            top.StartsWith(p, StringComparison.OrdinalIgnoreCase) || p.StartsWith(top, StringComparison.OrdinalIgnoreCase));
        return shared is null ? null
            : $"{word} lies in {top}, which shares a folder with {shared}, a place nst's edit, write and move change, so building or testing it would run what was written there; nst refuses it. Build or test it from a folder outside {top}, with no work root inside or above it.";
    }

    /// <summary>The folder holding a project's whole source: the nearest folder at or above it that holds .git, or its own folder.</summary>
    static string Top(string project)
    {
        var start = Directory.Exists(project) ? project : Path.GetDirectoryName(project)!;
        for (var at = start; at is not null; at = Path.GetDirectoryName(at))
            if (Directory.Exists(Path.Combine(at, ".git")) || File.Exists(Path.Combine(at, ".git"))) return at;
        return start;
    }

    static bool Matches(string token, string word) => token switch
    {
        "{name}" => word[0] is not ('-' or '.') && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/'),
        "{path}" or "{deleted}" or "{project}" => word[0] is not ('-' or '+' or '@') && !Switch(word) && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or ':' or '~' or '+' or '@' or '='),
        "{text}" => word[0] != '-',
        "{any}" => true,
        // Fixed text, then a placeholder, as HEAD:{name}: the word starts with that text and the rest fits the placeholder.
        _ when token.IndexOf('{') is > 0 and var at && token.EndsWith('}') => word.Length > at && word.StartsWith(token[..at], StringComparison.Ordinal) && Matches(token[at..], word[at..]),
        _ => word == token,
    };

    /// <summary>Whether dotnet's MSBuild could read word, starting with /, as a switch such as /flp:logfile= or /pp:, which write any file.</summary>
    /// <remarks>MSBuild names a / switch by what comes before the first :, so a path passes only with a second / before any :.</remarks>
    static bool Switch(string word) => word[0] == '/' && word.IndexOf('/', 1) is var slash && (slash < 0 || word.IndexOf(':') is >= 0 and var colon && colon < slash);

    /// <summary>Why deleting word from cwd is refused: it names a ProtectedRepos path, a folder holding one, or its .git or anything in it.</summary>
    /// <remarks>Deleting .git alone deletes the repository's whole history, so the .git of a protected repository is as protected as the repository.</remarks>
    string? Protected(string word, string cwd)
    {
        if (!Resolvable(word))
            return $"nst cannot tell which folder {word} names: PowerShell reads a provider path (::), a drive name, a device or network path (//) or a drive-relative path (C:name) its own way, so nst refuses deleting it.";
        if (!machine.TryGetValue("ProtectedRepos", out var repos))
            return $"This machine's file ({machineFile}) has no ProtectedRepos list, so nst refuses every delete.";
        var under = Folder(Locate(word, cwd));
        var hit = repos.Select(Settings.Full).FirstOrDefault(repo =>
            Folder(repo).StartsWith(under, StringComparison.OrdinalIgnoreCase) || under.StartsWith(Folder(Path.Combine(repo, ".git")), StringComparison.OrdinalIgnoreCase));
        return hit is null ? null : $"This deletes {hit}, a folder holding it, or its .git or something in it, a repository nst never deletes.";
    }

    /// <summary>Whether Locate resolves word to the folder every shell deletes: it holds no : but the one of a drive root (C:/),
    /// and does not start with //, which PowerShell reads as a device or network path.</summary>
    static bool Resolvable(string word) =>
        !word.StartsWith("//", StringComparison.Ordinal) && word.LastIndexOf(':') is var colon
        && (colon < 0 || colon == 1 && char.IsAsciiLetter(word[0]) && word.Length > 2 && word[2] == '/');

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

    /// <summary>The lead of every reason the guard refuses a call with, so a transcript shows which errors are the guard's.</summary>
    public const string DenyLead = "nst guard: ";
}
