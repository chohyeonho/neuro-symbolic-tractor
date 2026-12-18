using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The compile unity-recompile and unity-test ask of an editor, and the errors of that compile alone: a script eval hooks
/// UnityEditor.Compilation.CompilationPipeline's events for this request, writing each error message it reports into a file under nst's
/// state, then refreshes the assets and asks for a compile, with a clean build cache when the editor still holds a failed compile, so a
/// commit checked out after one that did not compile is compiled again instead of answered with nothing was recompiled.</summary>
/// <remarks>The editor log is shared by every commit the editor saw, so its old error lines are never read whole: when the hooks are lost,
/// as to a domain reload, only the log's lines written after the request began are read. An error in a file under Assets/ that the
/// checked-out commit does not hold, as a leftover of another order's commit, is not shown, and how many were left out is told in one line.</remarks>
public static partial class UnityActions
{
    /// <summary>How long a compile request stays the one a later call reads, so a call after one that kept its turn waits on it.</summary>
    static readonly TimeSpan CompileLimit = TimeSpan.FromMinutes(30);

    /// <summary>The file the editor writes this request's compile messages into, one per project under nst's state.</summary>
    static string CompileState(string project) => Path.Combine(StateDir(), "unity-compile", Key(project) + ".txt");

    /// <summary>The eval that hooks the compile events for request id, writing into file, then asks for the compile on the editor's next
    /// update: an AssetDatabase.Refresh of what the checkout changed on disk, and CompilationPipeline.RequestScriptCompilation, with
    /// CleanBuildCache when EditorUtility.scriptCompilationFailed says the last compile failed. Each handler writes only while its id is the
    /// domain's current one, so the hooks of an earlier request in the same domain write nothing.</summary>
    static string CollectCode(string file, string id) =>
        $"var file = @\"{file.Replace('\\', '/').Replace("\"", "\"\"")}\"; var id = \"{id}\"; " +
        "System.AppDomain.CurrentDomain.SetData(\"nst.compile\", id); " +
        "System.Action<string> put = line => { if ((System.AppDomain.CurrentDomain.GetData(\"nst.compile\") as string) == id) System.IO.File.AppendAllText(file, line.Replace(\"\\r\", \" \").Replace(\"\\n\", \" \") + \"\\n\"); }; " +
        "UnityEditor.Compilation.CompilationPipeline.compilationStarted += o => put(\"started\"); " +
        "UnityEditor.Compilation.CompilationPipeline.assemblyCompilationFinished += (path, messages) => { foreach (var m in messages) if (m.type == UnityEditor.Compilation.CompilerMessageType.Error) put(\"error\\t\" + m.message); }; " +
        "UnityEditor.Compilation.CompilationPipeline.compilationFinished += o => put(\"finished\"); " +
        "var clean = UnityEditor.EditorUtility.scriptCompilationFailed; " +
        "UnityEditor.EditorApplication.delayCall += () => { " +
        "UnityEditor.AssetDatabase.Refresh(); " +
        "UnityEditor.Compilation.CompilationPipeline.RequestScriptCompilation(clean ? UnityEditor.Compilation.RequestScriptCompilationOptions.CleanBuildCache : UnityEditor.Compilation.RequestScriptCompilationOptions.None); " +
        "put(\"asked\\t\" + (clean ? \"clean\" : \"plain\")); }; " +
        "return clean ? \"clean\" : \"plain\";";

    /// <summary>Prints busy while the editor compiles or imports, else idle and whether its last compile failed.</summary>
    const string CompileIdleCode =
        "return UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating ? \"busy\" : UnityEditor.EditorUtility.scriptCompilationFailed ? \"idle failed\" : \"idle ok\";";

    /// <summary>One compile error line as a compiler writes it, its path absolute or the project's: file(line,column): error code: text.</summary>
    static readonly Regex CompilerLine = new(@"^(?<file>.+?)\((?<line>\d+),(?<col>\d+)\)\s*:\s*error\s+(?<code>[A-Za-z]+\d+)\s*:\s*(?<text>.*)$", RegexOptions.Compiled);

    /// <summary>Compiles project's scripts on its editor until the compile ends or the deadline comes, starting the editor when it is not
    /// up, and prints the errors of this compile in the checked-out commit's files, or that the scripts compiled.</summary>
    static int RecompileOn(TextWriter output, string project, DateTime deadline) => Reported(output, project, CompileOn(output, project, deadline));

    /// <summary>Prints the report of a compile's outcome on project's checked-out commit, as CompileReport does, or returns its code when
    /// the compile still runs or was not taken.</summary>
    static int Reported(TextWriter output, string project, (int Code, List<string>? Errors) outcome) =>
        outcome.Code != 0 || outcome.Errors is not { } errors ? outcome.Code : CompileReport(output, project, HeadOf(project) ?? "", errors, TrackedFiles(project));

    /// <summary>Asks the compile of project's scripts on its editor and waits until it ends or the deadline comes, starting the editor when
    /// it is not up: returns 0 with this compile's raw error lines, none when the scripts compiled, Going when it still runs, or 1 with no
    /// lines when the editor did not take it, which it prints. The check queue's batch reads the lines itself, to tell each request its own.</summary>
    static (int Code, List<string>? Errors) CompileOn(TextWriter output, string project, DateTime deadline)
    {
        using var http = new HttpClient { Timeout = RequestTimeout };
        if (Open(output, http, project, "unity-recompile", deadline) is not { } server) return (Held(project) || Up(project) is not null ? Going : 1, null);
        var head = HeadOf(project) ?? "";
        var file = CompileState(project);
        var log = LogFile(project);
        var request = File.Exists(file) ? File.ReadLines(file).FirstOrDefault()?.Split('\t') : null;
        long offset;
        // A request of this commit not read to its end yet, as one a call before kept its turn on, is waited on instead of asked again.
        if (request is { Length: >= 5 } && request[0] == "request" && request[2] == head && long.TryParse(request[4], out var ticks)
            && DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc) < CompileLimit && long.TryParse(request[3], out offset))
            output.WriteLine($"a compile of {project} asked before is still the one read; waiting on it");
        else
        {
            var id = Guid.NewGuid().ToString("N");
            offset = File.Exists(log) ? new FileInfo(log).Length : 0;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $"request\t{id}\t{head}\t{offset}\t{DateTime.UtcNow.Ticks}\n");
            var reply = Exec(http, server, "script eval", new JsonObject { ["code"] = CollectCode(file, id), ["timeout"] = 30 });
            if (reply is null || reply["success"]?.GetValue<bool>() != true)
            {
                File.Delete(file);
                output.WriteLine($"the editor did not take the compile request: {(reply is null ? "no answer" : Said(reply))}{PlayModeCause(http, project)}");
                return (1, null);
            }
            output.WriteLine(EvalText(reply) == "clean"
                ? $"the editor of {project} still held a failed compile, so it compiles every script again with a clean build cache"
                : $"the editor of {project} is compiling its scripts");
        }
        var idle = 0;
        while (true)
        {
            var lines = File.Exists(file) ? File.ReadAllLines(file) : [];
            if (lines.Any(l => l == "finished"))
                return Ended(CollectedErrors(lines), file);
            Thread.Sleep(3000);
            // A compile that succeeds reloads the domain, which takes the server down for a while and drops the hooks; once the editor is
            // idle twice in a row after the request was taken, its own word on the last compile and the log since the request settle it.
            if (lines.Any(l => l.StartsWith("asked", StringComparison.Ordinal)) && Up(project) is { } now
                && Exec(http, now, "script eval", new JsonObject { ["code"] = CompileIdleCode, ["timeout"] = 20 }) is { } said
                && said["success"]?.GetValue<bool>() == true && EvalText(said) is { } state && state.StartsWith("idle", StringComparison.Ordinal))
            {
                if (++idle >= 2)
                {
                    if (File.Exists(file) && File.ReadAllLines(file).Any(l => l == "finished")) continue;
                    var errors = state == "idle failed" ? LogSince(log, offset).Where(l => !l.Contains("##utp", StringComparison.Ordinal) && CompilerLine.IsMatch(l.Trim())).ToList() : [];
                    if (state == "idle failed" && errors.Count == 0) errors.Add($"the editor says its compile failed, and its log {log} holds no error line written since the request");
                    return Ended(errors, file);
                }
            }
            else idle = 0;
            if (DateTime.UtcNow > deadline)
            {
                output.WriteLine($"the compile of {project} is still going in the editor; call unity-recompile again with the same checkout to read it");
                return (Going, null);
            }
        }
    }

    /// <summary>This compile's error lines, once the request's file is dropped, so the next call asks a compile of its own.</summary>
    static (int Code, List<string>? Errors) Ended(List<string> errors, string file)
    {
        try { File.Delete(file); } catch (IOException) { }
        return (0, errors);
    }

    /// <summary>The error messages the editor's hooks wrote, one per error line of the request's file.</summary>
    public static List<string> CollectedErrors(IEnumerable<string> lines) =>
        lines.Where(l => l.StartsWith("error\t", StringComparison.Ordinal)).Select(l => l["error\t".Length..]).ToList();

    /// <summary>The lines of log written after offset, its length when the request began; the whole log when it is shorter now, as
    /// when the editor started again and wrote a new one.</summary>
    public static List<string> LogSince(string log, long offset)
    {
        try
        {
            using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length >= offset) stream.Seek(offset, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd().ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The files the commit checked out in project holds, relative to project with forward slashes, as git ls-tree lists them;
    /// null when git cannot read them, so nothing is left out.</summary>
    public static HashSet<string>? TrackedFiles(string project)
    {
        var (code, said, _) = Proc.Run("git", ["-C", project, "-c", "core.quotePath=false", "ls-tree", "-r", "--name-only", "HEAD"], project, 60000);
        if (code != 0) return null;
        return said.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>This compile's error lines as file:line:column code message, the file relative to project, each once, and how many lines
    /// of files under Assets/ that tracked, the checked-out commit's files, does not hold were left out, with those files; a line that
    /// is no compiler line is kept as it is.</summary>
    public static (List<string> Shown, int Left, List<string> LeftFiles) CommitErrors(IEnumerable<string> errors, string project, ICollection<string>? tracked)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project)).Replace('\\', '/') + "/";
        var shown = new List<string>();
        var leftFiles = new List<string>();
        var left = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in errors.Select(e => e.Trim()).Where(e => e.Length > 0))
        {
            var match = CompilerLine.Match(raw);
            if (!match.Success) { if (seen.Add(raw)) shown.Add(raw); continue; }
            var path = match.Groups["file"].Value.Trim().Replace('\\', '/');
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) path = path[root.Length..];
            var line = $"{path}:{match.Groups["line"].Value}:{match.Groups["col"].Value} {match.Groups["code"].Value} {match.Groups["text"].Value.Trim()}";
            if (!seen.Add(line)) continue;
            if (tracked is not null && path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !tracked.Contains(path))
            {
                left++;
                if (!leftFiles.Contains(path, StringComparer.OrdinalIgnoreCase)) leftFiles.Add(path);
                continue;
            }
            shown.Add(line);
        }
        return (shown, left, leftFiles);
    }

    /// <summary>Prints this compile's outcome for the commit head of project: its errors in the commit's files and the count left out,
    /// ending 1, or completed, ending 0, when none came.</summary>
    public static int CompileReport(TextWriter output, string project, string head, IEnumerable<string> errors, ICollection<string>? tracked)
    {
        var commit = head.Length >= 7 ? head[..7] : "its checkout";
        var (shown, left, leftFiles) = CommitErrors(errors, project, tracked);
        void Left()
        {
            if (left > 0) output.WriteLine($"left out {left} error line{(left == 1 ? "" : "s")} of files under Assets/ that {commit} does not hold: {string.Join(", ", leftFiles.Take(10))}{(leftFiles.Count > 10 ? $" and {leftFiles.Count - 10} more" : "")}");
        }
        if (shown.Count > 0)
        {
            output.WriteLine($"the compile of {commit} in {project} failed: {shown.Count} error{(shown.Count == 1 ? "" : "s")} in its files{(shown.Count > ErrorLines ? $", the first {ErrorLines} shown" : "")}:");
            foreach (var line in shown.Take(ErrorLines)) output.WriteLine($"  {line}");
            Left();
            NugetHint(output, project);
            return 1;
        }
        if (left > 0)
        {
            Left();
            output.WriteLine($"the compile of {commit} in {project} failed, yet only in files {commit} does not hold, left on disk in the checkout; no error lies in its own files");
            return 1;
        }
        output.WriteLine($"the scripts of {commit} in {project} compiled (completed)");
        return 0;
    }
}
