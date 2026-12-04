using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The PreToolUse hook of every session nst launches: refuses shell calls that destroy work.</summary>
public static class Guard
{
    static readonly HashSet<string> Deleters = ["rm", "rmdir", "remove-item", "ri", "rd", "del", "erase", "rimraf"];
    static readonly HashSet<string> ChangeDirectory = ["cd", "set-location", "sl", "pushd", "chdir"];

    /// <summary>Reads the hook payload and prints a deny decision when the call is refused.</summary>
    /// <remarks>Fails closed: a payload it cannot read is refused.</remarks>
    public static int Run(TextReader input, TextWriter output)
    {
        string? reason;
        try
        {
            var payload = JsonNode.Parse(input.ReadToEnd())!;
            var tool = (string?)payload["tool_name"];
            reason = tool is "Bash" or "PowerShell"
                ? Reason((string?)payload["tool_input"]?["command"] ?? "", (string?)payload["cwd"] ?? Environment.CurrentDirectory, Settings.Machine())
                : null;
        }
        catch (Exception e) { reason = $"nst guard could not read the call ({e.GetType().Name}), so it is refused."; }
        if (reason is not null)
            output.Write(new JsonObject
            {
                ["hookSpecificOutput"] = new JsonObject
                {
                    ["hookEventName"] = "PreToolUse",
                    ["permissionDecision"] = "deny",
                    ["permissionDecisionReason"] = reason,
                },
            }.ToJsonString());
        return 0;
    }

    /// <summary>Why the shell command is refused, or null when it may run.</summary>
    /// <param name="machine">This machine's lists: ProtectedRepos (paths no call may delete) and AiCredit (patterns a commit may not carry).
    /// A missing list refuses every call it would judge.</param>
    public static string? Reason(string command, string cwd, IReadOnlyDictionary<string, IReadOnlyList<string>> machine)
    {
        foreach (var words in Shell.Commands(command))
        {
            var (program, args) = Shell.Program(words);
            if (ChangeDirectory.Contains(program)) cwd = args.Count == 0 ? Home : Resolve(args.First(a => !a.StartsWith('-')), cwd);
            var reason = program switch
            {
                "git" => Git(args, command, machine),
                _ when Deleters.Contains(program) => Delete(args, cwd, machine),
                _ => null,
            };
            if (reason is not null) return reason;
        }
        return null;
    }

    static string Missing(string list, string what) =>
        $"This machine's file ({Settings.Value("MachineFile")}) has no {list} list, so nst refuses every {what}.";

    static string? Git(List<string> words, string command, IReadOnlyDictionary<string, IReadOnlyList<string>> machine)
    {
        var i = 0;
        while (i < words.Count && words[i].StartsWith('-')) i += words[i] is "-C" or "-c" ? 2 : 1;
        if (i >= words.Count) return null;
        var sub = words[i];
        var a = words[(i + 1)..];
        if (sub == "commit")
            return !machine.TryGetValue("AiCredit", out var credit) ? Missing("AiCredit", "commit")
                : credit.Any(p => Regex.IsMatch(command, p, RegexOptions.IgnoreCase)) ? "A commit does not carry an AI co-author trailer or credit line. Drop it and commit again."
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

    static string? Delete(List<string> args, string cwd, IReadOnlyDictionary<string, IReadOnlyList<string>> machine)
    {
        if (!machine.TryGetValue("ProtectedRepos", out var repos)) return Missing("ProtectedRepos", "delete");
        foreach (var target in args.Where(a => !a.StartsWith('-')))
        {
            var under = Folder(Resolve(target, cwd));
            var hit = repos.Select(Settings.Full).FirstOrDefault(repo => Folder(repo).StartsWith(under, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return $"This deletes {hit} or a folder holding it, a repository nst never deletes.";
        }
        return null;
    }

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The full path a shell word names; a word with a wildcard names the folder the wildcard sits in.</summary>
    static string Resolve(string word, string cwd)
    {
        var w = word.Replace('\\', '/');
        foreach (var home in new[] { "~", "$HOME", "${HOME}", "$env:USERPROFILE", "%USERPROFILE%" })
            if (w == home || w.StartsWith(home + "/", StringComparison.OrdinalIgnoreCase)) { w = Home.Replace('\\', '/') + w[home.Length..]; break; }
        if (Regex.Match(w, "^/([a-zA-Z])(/|$)") is { Success: true } drive) w = drive.Groups[1].Value + ":/" + w[drive.Length..];
        var wildcard = w.IndexOfAny(['*', '?', '[']);
        if (wildcard >= 0) w = w[..(w.LastIndexOf('/', wildcard) + 1)];
        return Path.GetFullPath(Path.IsPathRooted(w) ? w : Path.Combine(cwd, w.Length == 0 ? "." : w));
    }

    static string Folder(string path) => path.TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
}
