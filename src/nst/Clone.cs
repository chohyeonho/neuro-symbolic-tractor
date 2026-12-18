namespace Nst;

/// <summary>clone: fetches an outside public repository, shallow, into Home's tmp/clones and nowhere else, so a session can read it
/// with read and search or open it in Unity with the unity actions, without a shell of its own.</summary>
/// <remarks>The program and its flags are fixed here: git clone --depth 1, with --branch only for a ref given, and no credential
/// prompt, so a private or mistyped URL fails at once instead of waiting on a password; the run is cut off after CloneTimeoutMs.</remarks>
public static class Clone
{
    [NstAction("clone", "fetch an outside public repository, such as a game template to look at or open in Unity, into Home's tmp/clones/<repo name>, shallow, and print that folder's full path as the last line: url is an https git URL, such as https://github.com/<owner>/<repo> or one ending in .git; ref, when given, is the tag or branch to clone instead of the default branch; when that folder exists already nothing is cloned and its path is printed; refused in one line for a URL that is not https, a repo name holding path characters, or a ref with spaces; git runs with no credential prompt and is ended after CloneTimeoutMs; never copy from a clone into a repository without saying where it came from", 3)]
    public static int Run(TextWriter output, string url, string @ref = "")
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0 || uri.Host.Length == 0)
        {
            output.WriteLine($"refused: {url} is not an https URL of a public repository, such as https://github.com/<owner>/<repo>");
            return 1;
        }
        var path = uri.AbsolutePath.TrimEnd('/');
        var name = path[(path.LastIndexOf('/') + 1)..];
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.Length == 0 || name.StartsWith('.') || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
        {
            output.WriteLine($"refused: the repository name '{name}' of {url} is empty or holds path characters; it may hold only letters, digits, '-', '_' and '.'");
            return 1;
        }
        if (@ref.Any(char.IsWhiteSpace) || @ref.StartsWith('-'))
        {
            output.WriteLine($"refused: the ref '{@ref}' holds a space or starts with '-'; give a tag or branch name such as v1.0 or main");
            return 1;
        }

        var clones = Path.Combine(AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory), "tmp", "clones");
        var target = Path.Combine(clones, name);
        if (Directory.Exists(target))
        {
            output.WriteLine($"{target} exists already, so nothing was cloned");
            output.WriteLine(target);
            return 0;
        }
        Directory.CreateDirectory(clones);
        string[] args = @ref.Length == 0
            ? ["clone", "--depth", "1", "--", url, target]
            : ["clone", "--depth", "1", "--branch", @ref, "--", url, target];
        int code;
        string said, err;
        try
        {
            (code, said, err) = Proc.Run("git", args, clones, Settings.Positive("CloneTimeoutMs"),
                env: new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0" });
        }
        catch (InvalidOperationException e)
        {
            output.WriteLine($"the clone did not finish: {e.Message}");
            Clear(output, target);
            return 1;
        }
        foreach (var line in (said + "\n" + err).ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0)) output.WriteLine($"  {line.TrimEnd()}");
        if (code != 0)
        {
            output.WriteLine($"git clone ended {code}");
            Clear(output, target);
            return 1;
        }
        output.WriteLine(target);
        return 0;
    }

    /// <summary>Removes the folder a failed clone left half made, so the next clone of it starts again instead of taking it as done.</summary>
    static void Clear(TextWriter output, string target)
    {
        if (!Directory.Exists(target)) return;
        try
        {
            // git marks its pack files read-only, which Directory.Delete refuses on Windows.
            foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(target, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"the half-made {target} could not be removed ({e.Message}); remove it before cloning again");
        }
    }
}
