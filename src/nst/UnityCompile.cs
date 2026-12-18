using System.Diagnostics;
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
        Server? server = null;
        var log = LogFile(project);
        var hooks = new CompileHooks(
            Editor: () => (server = Open(output, http, project, "unity-recompile", deadline)) is { } up
                ? ((CompileEditor?)new CompileEditor(up.Pid, Born(up.Pid)), 0) : (null, Held(project) || Up(project) is not null ? Going : 1),
            Runs: EditorRuns,
            Serving: () => Up(project) is { } now ? new CompileEditor(now.Pid, Born(now.Pid)) : null,
            Ask: (file, id) =>
            {
                var reply = server is null ? null : Exec(http, server, "script eval", new JsonObject { ["code"] = CollectCode(file, id), ["timeout"] = 30 });
                return reply is not null && reply["success"]?.GetValue<bool>() == true
                    ? (true, EvalText(reply) ?? "") : (false, $"{(reply is null ? "no answer" : Said(reply))}{PlayModeCause(http, project)}");
            },
            Idle: () => Up(project) is { } now && Exec(http, now, "script eval", new JsonObject { ["code"] = CompileIdleCode, ["timeout"] = 20 }) is { } said
                && said["success"]?.GetValue<bool>() == true ? EvalText(said) : null,
            LogLength: () => File.Exists(log) ? new FileInfo(log).Length : 0,
            LogSince: offset => LogSince(log, offset),
            Now: () => DateTime.UtcNow,
            Sleep: Thread.Sleep);
        return CompileWait(output, project, HeadOf(project) ?? "", CompileState(project), log, deadline, hooks);
    }

    /// <summary>An editor process a compile request is asked of: its id and when it started, in UTC ticks, 0 when that was not read.</summary>
    public sealed record CompileEditor(int Pid, long Born);

    /// <summary>What a compile wait runs through, so it can be tried without an editor: Editor, the editor that has the project open
    /// now, started and waited on when none is up, or none with the code the call then ends with, having said why; Runs, whether that
    /// editor process still runs; Serving, the editor whose pipeline server is up now, null when none is, as during a domain reload;
    /// Ask, which sends the compile request of an id that writes into a file and gives whether the editor took it and its word, clean
    /// or plain, or why it did not; Idle, the editor's word on whether it compiles, null when it gives none; LogLength and LogSince,
    /// the editor log's length and its lines after an offset; Now, the UTC clock; and Sleep, the wait between two looks.</summary>
    public sealed record CompileHooks(
        Func<(CompileEditor? Editor, int Code)> Editor,
        Func<CompileEditor, bool> Runs,
        Func<CompileEditor?> Serving,
        Func<string, string, (bool Taken, string Said)> Ask,
        Func<string?> Idle,
        Func<long> LogLength,
        Func<long, List<string>> LogSince,
        Func<DateTime> Now,
        Action<TimeSpan> Sleep,
        Func<string, DateTime>? Sign = null,
        TimeSpan? Stall = null);

    /// <summary>The setting, in the machine file or else Directory.Build.props, of how long a call waits on one compile request with
    /// no sign of progress from the editor before it asks it again once, and then ends.</summary>
    public const string StallSetting = "CompileStallMs";

    /// <summary>How long one compile request may go with no sign from the editor: the machine file's CompileStallMs when it is a
    /// positive whole number, else the setting's own, ten minutes, the tool's cap.</summary>
    static TimeSpan CompileStall()
    {
        try
        {
            if (Settings.Machine().TryGetValue(StallSetting, out var set) && set.Count > 0
                && int.TryParse(set[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms) && ms > 0)
                return TimeSpan.FromMilliseconds(ms);
        }
        catch (InvalidOperationException) { }
        return TimeSpan.FromMilliseconds(Settings.Positive(StallSetting));
    }

    /// <summary>The last sign the editor gave of a request, in UTC: when the request's file, which its hooks write, or the editor's
    /// log was last written, whichever is later.</summary>
    static DateTime LastSign(string file, string log)
    {
        var last = DateTime.MinValue;
        foreach (var path in new[] { file, log })
        {
            try { if (File.Exists(path) && File.GetLastWriteTimeUtc(path) is var at && at > last) last = at; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return last;
    }

    /// <summary>A compile request as the first line of its file keeps it: its id, the commit, the editor log's length and the time
    /// when it was asked, the editor it was asked of, and which ask of the same compile it is, 1 or 2. A line an nst from before
    /// requests kept their editor wrote names no editor, pid 0.</summary>
    sealed record CompileAsk(string Id, string Head, long Offset, DateTime At, int Pid, long Born, int Try)
    {
        public string Line => $"request\t{Id}\t{Head}\t{Offset}\t{At.Ticks}\t{Pid}\t{Born}\t{Try}";

        public static CompileAsk? Parse(string? line)
        {
            var f = line?.Split('\t');
            if (f is not { Length: >= 5 } || f[0] != "request" || !long.TryParse(f[3], out var offset) || !long.TryParse(f[4], out var ticks)) return null;
            var pid = 0;
            long born = 0;
            var tries = 1;
            if (f.Length >= 7) { int.TryParse(f[5], out pid); long.TryParse(f[6], out born); }
            if (f.Length >= 8 && int.TryParse(f[7], out var t) && t > 0) tries = t;
            return new(f[1], f[2], offset, new DateTime(ticks, DateTimeKind.Utc), pid, born, tries);
        }

        /// <summary>Whether editor is the process this request was asked of: its id, and its start when both were read.</summary>
        public bool Of(CompileEditor editor) => Pid == editor.Pid && (Born == 0 || editor.Born == 0 || Born == editor.Born);
    }

    /// <summary>The lines of a request's file, none when it is missing, or null when it cannot be read this moment, as while the editor writes it.</summary>
    static string[]? RequestLines(string file)
    {
        try { return File.Exists(file) ? File.ReadAllLines(file) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>When the process pid started, in UTC ticks, or 0 when it is gone or cannot be read.</summary>
    static long Born(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return process.StartTime.ToUniversalTime().Ticks; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return 0; }
    }

    /// <summary>Whether the editor process a request was asked of still runs: a Unity process of its id, started when it was.</summary>
    static bool EditorRuns(CompileEditor editor)
    {
        if (!Runs(editor.Pid)) return false;
        var born = Born(editor.Pid);
        return editor.Born == 0 || born == 0 || born == editor.Born;
    }

    /// <summary>How many times one call asks a compile again of a new editor before it leaves the rest to the next call.</summary>
    const int CompileAsks = 3;

    /// <summary>The compile of head in project through hooks, as CompileOn runs it on the real editor: a request kept in file by a
    /// call before is waited on only when the editor up now is the process it was asked of; one whose editor is gone or was replaced,
    /// found at the start or while waiting, is forgotten and asked again of the editor now up, said in one line, so a wait never
    /// outlasts the editor that took its request. A request another call forgot meanwhile, as unity-close does when it ends the check
    /// editor, ends the wait as still going, so this call asks nothing of an editor whose turn may be another's by then.</summary>
    public static (int Code, List<string>? Errors) CompileWait(TextWriter output, string project, string head, string file, string log, DateTime deadline, CompileHooks hooks)
    {
        var stall = hooks.Stall ?? CompileStall();
        // Which ask of the same compile the next request is: the second after one that gave no sign within the stall time.
        var tries = 1;
        for (var asks = 0; ;)
        {
            var (editor, none) = hooks.Editor();
            if (editor is null) return (none, null);
            var request = CompileAsk.Parse(RequestLines(file)?.FirstOrDefault());
            if (request is not null && (request.Head != head || hooks.Now() - request.At >= CompileLimit)) request = null;
            if (request is not null && request.Pid == 0)
            {
                output.WriteLine($"the compile request of {project} kept from an earlier call names no editor, as one written by an nst from before requests kept their editor, so it is forgotten and asked again of the editor now up (pid {editor.Pid})");
                request = null;
            }
            else if (request is not null && !request.Of(editor))
            {
                output.WriteLine($"the editor (pid {request.Pid}) that took the compile request of {project} is gone or was replaced, so the request is forgotten and asked again of the editor now up (pid {editor.Pid})");
                request = null;
            }
            if (request is not null) output.WriteLine($"a compile of {project} asked before is still the one read; waiting on it");
            else
            {
                if (++asks > CompileAsks)
                {
                    output.WriteLine($"the editor of {project} was replaced {CompileAsks} times while this call waited on its compile; call unity-recompile again with the same checkout to ask it of the editor then up");
                    return (Going, null);
                }
                request = new(Guid.NewGuid().ToString("N"), head, hooks.LogLength(), hooks.Now(), editor.Pid, editor.Born, tries);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, request.Line + "\n");
                var (taken, said) = hooks.Ask(file, request.Id);
                if (!taken)
                {
                    File.Delete(file);
                    output.WriteLine($"the editor did not take the compile request: {said}");
                    return (1, null);
                }
                output.WriteLine(said == "clean"
                    ? $"the editor of {project} still held a failed compile, so it compiles every script again with a clean build cache"
                    : $"the editor of {project} is compiling its scripts");
            }
            var idle = 0;
            while (true)
            {
                var lines = RequestLines(file);
                // The file gone, or holding another request, was forgotten by another call: this one asks nothing more of the editor.
                if (lines is not null && CompileAsk.Parse(lines.FirstOrDefault())?.Id != request.Id)
                {
                    output.WriteLine($"the compile request of {project} this call waited on was forgotten by another call, as unity-close forgets it when it ends the check editor; call unity-recompile again with the same checkout to ask it of the editor then up");
                    return (Going, null);
                }
                lines ??= [];
                if (lines.Any(l => l == "finished"))
                    return Ended(CollectedErrors(lines), file);
                if (!hooks.Runs(new(request.Pid, request.Born)) || hooks.Serving() is { } serving && !request.Of(serving))
                {
                    try { File.Delete(file); } catch (IOException) { }
                    output.WriteLine($"the editor (pid {request.Pid}) that took the compile request of {project} is gone or was replaced while this call waited on it, so the request is forgotten and asked again of the editor now up");
                    tries = 1;
                    break;
                }
                hooks.Sleep(TimeSpan.FromSeconds(3));
                // A compile that succeeds reloads the domain, which takes the server down for a while and drops the hooks; once the editor is
                // idle twice in a row after the request was taken, its own word on the last compile and the log since the request settle it.
                if (lines.Any(l => l.StartsWith("asked", StringComparison.Ordinal)) && hooks.Idle() is { } state && state.StartsWith("idle", StringComparison.Ordinal))
                {
                    if (++idle >= 2)
                    {
                        if (RequestLines(file) is { } last && last.Any(l => l == "finished")) continue;
                        var errors = state == "idle failed" ? hooks.LogSince(request.Offset).Where(l => !l.Contains("##utp", StringComparison.Ordinal) && CompilerLine.IsMatch(l.Trim())).ToList() : [];
                        if (state == "idle failed" && errors.Count == 0) errors.Add($"the editor says its compile failed, and its log {log} holds no error line written since the request");
                        return Ended(errors, file);
                    }
                }
                else idle = 0;
                // A request the editor gives no sign of, neither a line of its hooks nor of its log, within the stall time is asked again
                // once, and a second one that goes the same way ends the call, so no turn or batch waits on it for CompileLimit.
                var sign = hooks.Sign?.Invoke(file) ?? LastSign(file, log);
                if (sign < request.At) sign = request.At;
                if (hooks.Now() - sign > stall)
                {
                    try { File.Delete(file); } catch (IOException) { }
                    if (request.Try >= 2)
                    {
                        output.WriteLine($"the compile request of {project}, asked a second time, again got no sign of progress from the editor (pid {request.Pid}) within {Minutes(stall)} ({StallSetting}), neither a line of its compile nor of its log, so this call ends with no compile read; the editor may be stopped by a dialog or hung, and the next call asks the compile anew");
                        return (1, null);
                    }
                    output.WriteLine($"the compile request of {project} got no sign of progress from the editor (pid {request.Pid}) within {Minutes(stall)} ({StallSetting}), neither a line of its compile nor of its log, so it is forgotten and asked again once");
                    tries = 2;
                    break;
                }
                if (hooks.Now() > deadline)
                {
                    output.WriteLine($"the compile of {project} is still going in the editor; call unity-recompile again with the same checkout to read it");
                    return (Going, null);
                }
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
