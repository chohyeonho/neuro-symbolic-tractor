using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Judges a shell call before it runs: it lets run only calls whose every command fits a shape the allowlist names.</summary>
/// <remarks>Deny by default: a program runs only with an Allow setting that lists its shapes. hooked tells whether a folder's repository
/// has nst's commit-msg hook, which checks the message git stores.</remarks>
public sealed class Guard(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string machineFile, Func<string, bool> hooked)
{
    /// <summary>Prints why the call is refused and fails, or passes it with exit code 0.</summary>
    /// <remarks>Fails closed: a machine file it cannot read, or any error while judging, throws, and the action prints it and fails.</remarks>
    [NstAction("guard", "judge a shell call run in cwd: run only commands that fit the allowlist in Directory.Build.props")]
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
        var doomed = new List<int>();
        if (!shapes.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Any(shape => { doomed.Clear(); return Fits(shape.Split(' ', StringSplitOptions.RemoveEmptyEntries), 0, args, 0, doomed); }))
            return $"{string.Join(' ', words)} fits no shape in {setting}, so nst refuses it. To let it run, add its shape to {setting} in Directory.Build.props.";
        foreach (var at in doomed)
            if (Protected(args[at], cwd) is { } refused) return refused;
        deleting = doomed.Count > 0;
        if (program == "git" && args is ["commit", ..] && !hooked(cwd))
            return "nst lets git commit run only in a repository with nst's commit-msg hook, which checks the stored message for AI credit lines. Run nst commit-hook there first.";
        return null;
    }

    /// <summary>Whether args from a fit the shape from s; the indexes of args that a {deleted} matched go to doomed.</summary>
    /// <remarks>{name} is a branch or file name, {path} a path no program reads as a switch or response file, {deleted} such a path the
    /// call deletes, {text} any word that is not a flag and {any} any word. A placeholder followed by ... matches one or more words.</remarks>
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
        "{path}" or "{deleted}" => word[0] is not ('-' or '+' or '@') && !Switch(word) && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or ':' or '~' or '+' or '@' or '='),
        "{text}" => word[0] != '-',
        "{any}" => true,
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

    /// <summary>The longest refusal the hook hands the agent, so its reply always fits the output caps.</summary>
    const int HookReasonMax = 2000;

    /// <summary>The lead of every reason the hook denies a call with, so a consumer's transcript shows which errors are the guard's.</summary>
    public const string DenyLead = "nst guard: ";

    /// <summary>A consumer agent's PreToolUse hook: prints a deny decision for a tool call whose command the guard refuses.</summary>
    /// <remarks>An agent runs a call whose hook failed, so this action fails closed itself: any error denies the call and names it.
    /// machineFile, when given, replaces the MachineFile setting, so a test can hand it a machine file of its own.</remarks>
    [NstAction("guard-hook", "a consumer agent's PreToolUse hook: read the tool call as JSON on standard input and deny a command the guard refuses")]
    public static int Hook(TextWriter output, string machineFile = "")
    {
        string? reason;
        try
        {
            var path = machineFile.Length > 0 ? machineFile : Settings.Value("MachineFile");
            // An agent writes the call as UTF-8; Console.In would decode it by the console's code page, and a cwd outside ASCII would
            // then name another folder. Strict, and no byte-order mark may swap the decoder, so a byte that is not UTF-8 refuses the call.
            using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                detectEncodingFromByteOrderMarks: false);
            reason = new Guard(Settings.Machine(Settings.Full(path)), path, CommitHook.Installed).HookReason(input.ReadToEnd());
        }
        catch (Exception e) { reason = $"nst guard failed while judging the call ({e.GetType().Name}: {e.Message}), so it refuses it."; }
        if (reason is null) return 0;
        // The default encoder escapes every non-ASCII character, so the console code page cannot rewrite the reply.
        NstCappedWriter.WriteWhole(output, new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject
            {
                ["hookEventName"] = "PreToolUse",
                ["permissionDecision"] = "deny",
                ["permissionDecisionReason"] = DenyLead + (reason.Length > HookReasonMax ? reason[..HookReasonMax] + "..." : reason),
            },
        }.ToJsonString());
        return 0;
    }

    /// <summary>Why the tool call in payload is refused: one with a command is a shell call, judged in the payload's cwd; one without runs.</summary>
    /// <remarks>A payload that is not a JSON object, or a command or cwd that is not a string, throws.</remarks>
    public string? HookReason(string payload)
    {
        var call = JsonNode.Parse(payload)!.AsObject();
        if (call["tool_input"]?["command"] is not { } command) return null;
        return Reason(command.GetValue<string>(), call["cwd"]?.GetValue<string>() ?? Environment.CurrentDirectory);
    }

    /// <summary>The hooks file a consumer agent reads: before every tool call it runs nst, program then its arguments, as guard-hook.</summary>
    /// <remarks>Exec form, so no shell parses a quoted path; onFailure block refuses the call when nst gives no verdict, because it is
    /// missing, moved, half-rebuilt or crashed, which the agent would otherwise run unjudged.</remarks>
    public static string Hooks(params IReadOnlyList<string> program) => Reply.Text(new JsonObject
    {
        ["hooks"] = new JsonObject
        {
            ["PreToolUse"] = new JsonArray(new JsonObject
            {
                ["matcher"] = "*",
                ["hooks"] = new JsonArray(new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = program[0],
                    ["args"] = new JsonArray([.. program.Skip(1).Append("guard-hook").Select(a => JsonValue.Create(a))]),
                    ["onFailure"] = "block",
                }),
            }),
        },
    });

    /// <summary>The program a consumer tab runs: program, then the machine file's GuardArguments with {hooks} as the hooks file's path.</summary>
    /// <remarks>Without GuardArguments, or with none naming {hooks}, the consumer would run unguarded, so nst refuses.</remarks>
    public static IReadOnlyList<string> Consumer(IReadOnlyList<string> program, IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string hooks) =>
        Arguments(machine, hooks) is { } args ? [.. program, .. args]
            : throw new InvalidOperationException($"nst opens no consumer tab without its guard: add GuardArguments to this machine's file ({Settings.Value("MachineFile")}), the arguments that make AgentProgram read a hooks file, with {{hooks}} where its path goes.");

    /// <summary>The machine file's GuardArguments with {hooks} as the path of the settings file the agent reads, or null without any naming {hooks}.</summary>
    public static IReadOnlyList<string>? Arguments(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string hooks) =>
        machine.TryGetValue("GuardArguments", out var args) && args.Any(a => a.Contains("{hooks}")) ? [.. args.Select(a => a.Replace("{hooks}", hooks))] : null;

    /// <summary>Writes the hooks file at path unless it already holds text; another nst may be reading it, so it is replaced whole.</summary>
    public static void Write(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Path.GetRandomFileName();
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }
}
