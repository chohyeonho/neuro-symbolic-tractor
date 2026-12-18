using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Runs the EditMode or PlayMode suite of a Unity checkout through the com.unity.pipeline server of its hidden editor,
/// starting that editor on a hidden desktop when none has the checkout open, and prints the counts and each failed test.</summary>
/// <remarks>The program, its flags and the server commands are fixed here; the inputs name only the checkout's folder and the
/// mode. The server keeps an asynchronous run's status in the checkout's Temp folder, so a PlayMode run's domain reload loses
/// nothing and no result file is read; a run longer than one call keeps going in the editor, and the same call again reads it
/// instead of starting it twice.</remarks>
[SupportedOSPlatform("windows")]
public static partial class UnityActions
{
    /// <summary>Where Unity Hub installs an editor version.</summary>
    const string HubEditors = @"C:\Program Files\Unity\Hub\Editor";

    /// <summary>The flags the hidden editor starts with: imports run inside the editor with no idle import worker kept, so the
    /// editor holds one process's memory, and -automated keeps a modal dialog from stalling the server.</summary>
    const string EditorFlags = "-refreshImportMode InProcess -desiredWorkerCount 1 -standbyWorkerCount 0 -idleWorkerShutdownDelay 5000 -automated";

    /// <summary>The desktop the editor is created on, which no one sees, so it never takes the focus from his windows.</summary>
    const string HiddenDesktop = "nst_unity_hidden";

    /// <summary>How many of the log's last lines an editor that ended early shows, enough for the lines before it stopped.</summary>
    const int LastLines = 30;

    /// <summary>At most this many error lines of the log are shown, so one repeated error cannot fill the output.</summary>
    const int ErrorLines = 40;

    /// <summary>Time kept below the cap of one tool call, so the action ends by itself and the harness never kills the editor it started.</summary>
    static readonly TimeSpan Margin = TimeSpan.FromSeconds(45);

    static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The run states the server reports while a run has not ended.</summary>
    static readonly string[] NotEnded = ["running", "no_tests", "pending", "starting", "queued"];

    sealed record Server(int Pid, int Port, string Token);

    [NstAction("unity-editor", "start the hidden Unity editor on a checkout and wait until its pipeline server answers ready: checkout is the Unity project's folder, a full path; on a linked worktree of a Unity repository, as a worker's, no editor starts there: it answers that the repository's resident check editor is used, in the check worktree (the editor folder of the repository's Orca workspace, which nst makes from the repository's own checkout when it is missing and no sweep removes), and starts or waits on that editor instead; an editor that already has the checkout open is reused and nothing is started; the editor is the version the project names, on a hidden desktop, and takes one share of memory, the UnityEditorShareMB setting, about 4.5 GB: when the free memory and what the hidden editors nst started hold, the resident check editor among them, leave no share beside those editors and the resident check editors that are down, each promised its share, the hidden editors nst started in worktrees where no working order or worker stands are closed first, one line each, and the memory is checked again, yet the editor starts whatever the free memory when no hidden editor nst started runs on any checkout, since at least one must always be able to run, or when it is the repository's resident check editor, which always runs; no worker is counted, since a worker starts no editor; else none starts, a line saying why; one not ready within one call keeps starting, and the same call again waits on it", 8)]
    public static int Editor(TextWriter output, string checkout)
    {
        if (!OperatingSystem.IsWindows()) { output.WriteLine("unity-editor runs only on Windows, where the hidden editor starts"); return 1; }
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkout));
        if (CheckPlace(output, project) is { } check)
        {
            output.WriteLine($"{project} is a worker's worktree, which starts no editor of its own: its checks use the repository's check editor on {check.Project}, through unity-test and unity-recompile called on this worktree, one at a time");
            project = check.Project;
        }
        using var http = new HttpClient { Timeout = RequestTimeout };
        if (Open(output, http, project, "unity-editor", Deadline()) is not { } server) return 1;
        output.WriteLine($"the editor on {project} is ready: pid {server.Pid}, port {server.Port}");
        return 0;
    }

    [NstAction("unity-test", "run EditMode or PlayMode tests of a Unity checkout through its hidden editor and print the result file, the passed, failed and skipped counts and each failed test's name and message, ending 1 when any fails: checkout is the Unity project's folder, a full path; mode is EditMode or PlayMode; filter, when given, runs only the tests it names, an assembly by default; kind is Assembly, Category for a group, or TestName for a name or its namespace, each a case-insensitive part of the name; on a linked worktree of a Unity repository, as a worker's, the run goes to the repository's one resident check editor: the check editor is first brought out of play mode, ExitPlaymode asked and waited on and asked once more when the editor enters play mode again by itself, an editor that gives no answer for 30 seconds on the way, when asked for its mode or after ExitPlaymode was asked, restarted once, ended as unity-close ends it and started again as the resident check editor is, the call going on with it and saying so in one line, and its EditorSceneManager.playModeStartScene cleared, an editor that answers and stays in play mode leaving the check worktree's commit as it was and the turn ended with 'the check editor stayed in play mode: ...', then the worktree's HEAD commit is checked out, detached, in the check worktree, its packages resolved again by the check editor's Package Manager first when its Packages/manifest.json or Packages/packages-lock.json is not the last checked commit's, a line saying whether they were and a failed resolve told as package resolve failed apart from the compile, with the time it took, Client.List's errorCode and message, the Package Manager and git lines the editor log gained since the resolve was asked, and each git or path package of the manifest with the packageId and source it is registered under, or that none is (the editor starts with git on its PATH, GIT_TERMINAL_PROMPT=0 and GCM_INTERACTIVE=never, an editor already up getting them only from its next start), its scripts compiled, in full with a clean build cache when the editor still holds an earlier commit's failed compile, the errors shown being that compile's alone, each as file:line:column code message in the commit's paths, those of a file under Assets/ the commit does not hold left out and counted in one line, and the tests run there, one call at a time in the repository's queue, nothing of the worktree committed or stashed and an uncommitted change named; when a turn comes while other calls wait, the waiting unity-test calls join the same batch as the unity-recompile calls, as unity-recompile tells: each call's HEAD is merged onto the repository's integration tip into one throwaway commit, its packages resolved and its scripts compiled once, and when that compile passes the tests of each unity-test call run in turn on the merged commit with no second compile, each call's same call again reading its own share, the result file, the counts and each failed test; a call whose tests fail there is told in one line that they failed on the batch's merged commit, which holds the other calls' commits too, and it alone runs again alone on its own HEAD in its turn, which tells whether the failure is its own, while a call whose tests passed is not run again; when the batch's compile fails, a unity-test call with an error in its own files is told it with its tests not run, and one with none runs again alone; a call whose merge conflicts is told so with its files and left out, and a call that comes while a batch runs waits behind it as behind any turn; a call behind another returns at once with its place, and the same call again runs or reads it in its turn, so commit first and go on meanwhile, yet call again within three minutes (CheckTurnUnreadMs) once its turn may have come, since a call whose turn came and that is not called again by then, or whose owner's nst agent ended, leaves the queue, said in one line to the next caller and kept in the queue's queue.log, and queues again at the back with its next call; on any other checkout the editor already up is reused, else one starts on a hidden desktop, with the hidden editors nst started in worktrees where no working order or worker stands closed first when too little memory is free, and it starts whatever the free memory when no hidden editor nst started runs, as unity-editor's does; a run that outlasts one call keeps going, and the same call again reads it", 8)]
    public static int Test(TextWriter output, string checkout, string mode, string filter = "", string kind = "Assembly")
    {
        if (!OperatingSystem.IsWindows()) { output.WriteLine("unity-test runs only on Windows, where the hidden editor starts"); return 1; }
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkout));
        var (serverMode, testMode) = mode.ToLowerInvariant() switch
        {
            "editmode" => ("editor", "EditMode"),
            "playmode" => ("playmode", "PlayMode"),
            _ => ("", ""),
        };
        if (serverMode.Length == 0) { output.WriteLine($"mode is EditMode or PlayMode, not {mode}"); return 1; }
        var filterType = kind.ToLowerInvariant() switch
        {
            "assembly" => "Assembly",
            "category" => "Category",
            "testname" => "TestName",
            _ => "",
        };
        if (filterType.Length == 0) { output.WriteLine($"kind is Assembly, Category or TestName, not {kind}"); return 1; }
        filter = filter.Trim();
        // From a worker's worktree the run goes to the repository's resident check editor, in its turn.
        if (CheckPlace(output, project) is { } check)
            return Turn(output, check, "unity-test", [testMode, filter, filterType], (o, p, d) => TestOn(o, p, testMode, serverMode, filter, filterType, d));
        return Final(TestOn(output, project, testMode, serverMode, filter, filterType, Deadline()));
    }

    /// <summary>A call's code as it ends: 2, a run still going at the deadline, is 1 for the caller.</summary>
    static int Final(int code) => code == Going ? 1 : code;

    /// <summary>The code a run on the editor still going at the call's deadline ends with, so the check queue keeps its turn.</summary>
    const int Going = 2;

    /// <summary>Runs the tests on project's editor until they end or the deadline comes, starting the editor when it is not up.</summary>
    static int TestOn(TextWriter output, string project, string testMode, string serverMode, string filter, string filterType, DateTime deadline)
    {
        var what = filter.Length == 0 ? $"every {testMode} test" : $"the {testMode} tests whose {filterType} names {filter}";
        using var http = new HttpClient { Timeout = RequestTimeout };
        if (Open(output, http, project, "unity-test", deadline) is not { } server) return Held(project) || Up(project) is not null ? Going : 1;

        if (Running(http, server, project, testMode, filter, filterType)) output.WriteLine($"a run of {what} is already going in this editor; reading it");
        else
        {
            var parameters = new JsonObject { ["mode"] = serverMode, ["async-tests"] = true };
            if (filter.Length > 0) { parameters["filter"] = filter; parameters["filter-type"] = filterType; }
            var reply = Exec(http, server, "test run", parameters);
            if (reply is not null && reply["success"]?.GetValue<bool>() != true)
            {
                output.WriteLine($"the editor did not start the run of {what}: {Said(reply)}");
                return 1;
            }
            output.WriteLine($"started the run of {what} in {project}");
        }
        return Await(output, http, project, testMode, deadline);
    }

    [NstAction("unity-recompile", "make the hidden editor of a Unity checkout compile its scripts again, as after a branch switch changed them on disk, and wait until it ends, printing the errors of that compile alone, each as file:line:column code message, or completed when none came, and a compile request the editor did not take naming, when it says so, that it was in play mode and in which scene, never an earlier compile's line of the editor's log: a checkout whose editor still holds an earlier commit's failed compile is compiled again in full, with a clean build cache, and an error of a file under Assets/ that the checked-out commit does not hold is left out, their count told in one line; checkout is the Unity project's folder, a full path; on a linked worktree of a Unity repository, as a worker's, the compile runs on the repository's one resident check editor, on the worktree's HEAD commit checked out detached in the check worktree once the check editor is brought out of play mode and its play mode start scene cleared, as unity-test's is, its packages resolved again first when its Packages/manifest.json or Packages/packages-lock.json is not the last checked commit's, as unity-test's are, a failed resolve told with the same git package diagnosis, one turn at a time in the queue unity-test shares, a call behind another returning at once with its place, as unity-test's does; when a turn comes, a unity-recompile's or a unity-test's, while other unity-recompile or unity-test calls wait, they all run as one batch instead of a turn each: the check worktree checks out the repository's integration tip, origin/develop, else the branch origin/HEAD names, else origin/main, else origin/master, and merges each call's HEAD onto it in the order they came into one throwaway commit, detached, on no branch and pushed nowhere, its packages resolved and its scripts compiled once, and when the compile passes the tests of each unity-test call in the batch run in turn on that merged commit with no second compile, a unity-recompile call reading its share once the compile ends and not waiting for them; a unity-test call whose tests fail on the merged commit is told so in one line and it alone runs again alone on its own HEAD in its turn, one whose tests passed is not run again, and when the compile fails in other calls' files alone a unity-test call runs again alone, its tests not run; each error goes to the one call whose commit changed its file since the tip, an error that cannot be told to one call, in a file several calls changed or in none of theirs, has each call it may be (those several, else every call) that has no error of its own run again alone on its own HEAD in its turn, a call whose merge conflicts is told so with its files and left out of the batch, and the others pass; each call's same call again reads its own share, a batch that no process runs and none of whose calls is called again within three minutes (CheckTurnUnreadMs) leaves the turn, its calls waiting again, said in one line to the next caller and kept in queue.log, while a batch a call was cut in, no process running it and not written for that long, is taken over by the next of its calls that comes, which runs it again from the merge with the calls still in the queue, and each batch, its calls with their worktree and commit and what each was told, is written under batches in the repository's check queue folder, unity-check beside nst's machine file; a call alone in the queue, or in a repository with none of those branches, runs on its own HEAD as before; on any other checkout the editor already up is reused, else one starts on a hidden desktop, with the hidden editors nst started in worktrees where no working order or worker stands closed first when too little memory is free, and it starts whatever the free memory when no hidden editor nst started runs, as unity-editor's does", 8)]
    public static int Recompile(TextWriter output, string checkout)
    {
        if (!OperatingSystem.IsWindows()) { output.WriteLine("unity-recompile runs only on Windows, where the hidden editor starts"); return 1; }
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkout));
        if (CheckPlace(output, project) is { } check) return Turn(output, check, "unity-recompile", [], null);
        return Final(RecompileOn(output, project, Deadline()));
    }

    // RecompileOn, the compile and its errors, is in UnityCompile.cs.

    /// <summary>When a call must end by itself: one tool call's cap less the margin.</summary>
    static DateTime Deadline() => DateTime.UtcNow + TimeSpan.FromMilliseconds(Settings.Positive("EngineToolTimeoutMs")) - Margin;

    /// <summary>The ready server of the editor that has project open, reusing a living one or starting one on the hidden desktop;
    /// prints why and returns null when there is none by the deadline. action names the call to make again.</summary>
    static Server? Open(TextWriter output, HttpClient http, string project, string action, DateTime deadline)
    {
        var version = EditorVersion(project);
        if (version is null) { output.WriteLine($"{project} is not a Unity project: it has no ProjectSettings/ProjectVersion.txt naming m_EditorVersion"); return null; }
        var started = 0;
        var desktop = IntPtr.Zero;
        try
        {
            if (Up(project) is { } up) output.WriteLine($"reusing the editor already up on {project}: pid {up.Pid}, port {up.Port}");
            else if (Held(project)) output.WriteLine($"a Unity editor already has {project} open; waiting for its pipeline server");
            else
            {
                started = Start(output, project, version, out desktop);
                if (started == 0) return null;
            }
            return Ready(output, http, project, started, action, deadline);
        }
        // The hidden desktop stays open until the editor's server answers or the editor ends: a desktop goes away with its last
        // handle, and an editor whose first thread has not yet attached to it when it goes dies before it writes a log line.
        finally { if (desktop != IntPtr.Zero) CloseDesktop(desktop); }
    }

    /// <summary>Polls the run's status until it ends or the deadline comes, then prints its counts and each failed test.</summary>
    static int Await(TextWriter output, HttpClient http, string project, string testMode, DateTime deadline)
    {
        while (true)
        {
            // A PlayMode run reloads the domain, which takes the server down for a while; the port file then names it again.
            if (Up(project) is { } server && Exec(http, server, "test status", new JsonObject { ["detail"] = "failures" })?["result"] is JsonObject status)
            {
                var state = Text(status["status"]);
                if (state.Length > 0 && !NotEnded.Contains(state)) return Report(output, project, testMode, state, status);
            }
            if (DateTime.UtcNow > deadline)
            {
                output.WriteLine($"the {testMode} run is still going in the editor; call unity-test again with the same checkout and mode to read it");
                return Going;
            }
            Thread.Sleep(3000);
        }
    }

    /// <summary>Prints an ended run: its counts and each failed test's name and message, or why it ended without counts.</summary>
    static int Report(TextWriter output, string project, string testMode, string state, JsonObject status)
    {
        if (status["summary"] is not JsonObject summary)
        {
            output.WriteLine($"the {testMode} run ended {state} with no counts: {Text(status["message"])}");
            return 1;
        }
        int total = Int(summary["total"]), passed = Int(summary["passed"]), failed = Int(summary["failed"]), skipped = Int(summary["skipped"]), inconclusive = Int(summary["inconclusive"]);
        output.WriteLine($"result file: {Path.Combine(project, "Temp", "pipeline_test_status.json")}");
        output.WriteLine($"{testMode} on {project}: {total} tests, {passed} passed, {failed} failed, {skipped} skipped, {inconclusive} inconclusive ({state})");
        if (status["results"] is JsonArray results)
            foreach (var result in results.OfType<JsonObject>().Where(r => Text(r["status"]) == "Failed"))
            {
                output.WriteLine($"failed: {Text(result["fullName"])}");
                var message = string.Join(" ", Text(result["message"]).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                if (message.Length > 400) message = message[..400] + " ...";
                if (message.Length > 0) output.WriteLine($"  {message}");
            }
        if (Text(status["message"]) is { Length: > 0 } said && failed == 0 && total == 0) output.WriteLine(said);
        return total > 0 && failed == 0 && state == "completed" ? 0 : 1;
    }

    /// <summary>Whether this editor is already running the tests of testMode that filter of filterType names (the whole suite when
    /// filter is empty), started by an earlier call, so it is read and not started again.</summary>
    static bool Running(HttpClient http, Server server, string project, string testMode, string filter, string filterType)
    {
        JsonNode? request;
        try { request = JsonNode.Parse(ReadShared(Path.Combine(project, "Temp", "pipeline_test_request.json"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return false; }
        if (request is null || Text(request["mode"]) != testMode || Text(request["filter"]) != filter || request["allModes"]?.GetValue<bool>() == true) return false;
        if (filter.Length > 0 && !string.Equals(Text(request["filterType"]), filterType, StringComparison.OrdinalIgnoreCase)) return false;
        return Exec(http, server, "test status", new JsonObject { ["detail"] = "summary" })?["result"]?["status"] is { } state && Text(state) == "running";
    }

    /// <summary>Waits until the checkout's pipeline server answers ready, and returns it; prints why and returns null when it does not.</summary>
    static Server? Ready(TextWriter output, HttpClient http, string project, int started, string action, DateTime deadline)
    {
        while (true)
        {
            if (Up(project) is { } server && Get(http, server, "/api/status") is { } status)
            {
                var state = Text(status["status"]);
                if (state == "ready") return server;
                if (state == "blocked_by_dialog")
                {
                    output.WriteLine($"the editor (pid {server.Pid}) is stopped by a dialog: {Text(status["dialog"]?["title"])}: {Text(status["dialog"]?["message"])}");
                    return null;
                }
            }
            if (started != 0 && !Runs(started))
            {
                output.WriteLine($"the editor nst started (pid {started}) has ended before its pipeline server came up");
                Ended(output, project, action);
                return null;
            }
            if (DateTime.UtcNow > deadline)
            {
                output.WriteLine($"the editor on {project} is not ready yet; call {action} again with the same inputs, which waits on the same editor");
                CompileErrors(output, project);
                return null;
            }
            Thread.Sleep(5000);
        }
    }

    /// <summary>Shows why an editor nst started ended before its server came up, so the consumer reads the cause itself: another
    /// editor holding the checkout's lock file, then every error line of the editor's log and its last lines.</summary>
    static void Ended(TextWriter output, string project, string action)
    {
        if (Held(project)) output.WriteLine($"another Unity editor holds {LockFile(project)}, so the editor nst started could not open {project}; close that editor or call {action} once it has its pipeline server up");
        var log = LogFile(project);
        string text;
        try { text = ReadShared(log); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"the editor left no log nst can read at {log}: {e.Message}"); return; }
        var lines = text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var errors = lines.Where(l => (l.Contains("error", StringComparison.OrdinalIgnoreCase) || l.Contains("exception", StringComparison.OrdinalIgnoreCase)) && !l.Contains("##utp", StringComparison.Ordinal))
            .Select(l => l.Trim()).Where(l => l.Length > 0).Distinct().ToList();
        output.WriteLine(errors.Count == 0 ? $"{log} holds no error line" : $"error lines in {log} ({errors.Count}{(errors.Count > ErrorLines ? $", the first {ErrorLines} shown" : "")}):");
        foreach (var error in errors.Take(ErrorLines)) output.WriteLine($"  {error}");
        output.WriteLine($"the last {Math.Min(LastLines, lines.Length)} lines of {log}:");
        foreach (var line in lines.TakeLast(LastLines)) output.WriteLine($"  {line}");
        if (lines.Any(l => l.Contains("error CS", StringComparison.Ordinal))) NugetHint(output, project);
    }

    /// <summary>Prints the compile errors the project's editor log holds, since a project that does not compile loads no pipeline server.</summary>
    static void CompileErrors(TextWriter output, string project)
    {
        string text;
        try { text = ReadShared(LogFile(project)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        var errors = text.ReplaceLineEndings("\n").Split('\n').Where(l => l.Contains("error CS", StringComparison.Ordinal) && !l.Contains("##utp", StringComparison.Ordinal)).Distinct().Take(20).ToList();
        if (errors.Count == 0) return;
        output.WriteLine($"compile errors in {LogFile(project)}:");
        foreach (var error in errors) output.WriteLine($"  {error.Trim()}");
        NugetHint(output, project);
    }

    /// <summary>The log the hidden editor writes, one per checkout under nst's state beside the machine file, so nst always reads
    /// it: Unity's default log lies in the user's AppData, outside what nst may read, and nst writes no file into the checkout.</summary>
    static string LogFile(string project) => Path.Combine(StateDir(), "unity-logs", Path.GetFileName(project) + ".log");

    /// <summary>nst's state folder, the one that holds the machine file.</summary>
    static string StateDir() => Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!;

    /// <summary>The file an editor that has the project open keeps locked.</summary>
    static string LockFile(string project) => Path.Combine(project, "Temp", "UnityLockfile");

    /// <summary>The server of the editor that has project open, from its port file, or null when no living editor of this project wrote one.</summary>
    static Server? Up(string project)
    {
        JsonNode? port;
        try { port = JsonNode.Parse(ReadShared(Path.Combine(project, "Library", "Pipeline", ".unity-pipeline-port"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
        if (port is null) return null;
        var path = Text(port["projectPath"]);
        if (path.Length == 0 || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), project, StringComparison.OrdinalIgnoreCase)) return null;
        int pid = Int(port["pid"]), number = Int(port["port"]);
        var token = Text(port["evalToken"]);
        return pid > 0 && number > 0 && token.Length > 0 && Runs(pid) ? new Server(pid, number, token) : null;
    }

    /// <summary>Whether a Unity editor process with this id runs.</summary>
    static bool Runs(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited && process.ProcessName.Equals("Unity", StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Whether an editor holds the project's lock file, so it has the project open even before its server is up, and a second one must not start.</summary>
    static bool Held(string project)
    {
        var lockFile = LockFile(project);
        if (!File.Exists(lockFile)) return false;
        try { using var _ = new FileStream(lockFile, FileMode.Open, FileAccess.Read, FileShare.None); return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>The editor version the project was saved with, or null when it names none.</summary>
    static string? EditorVersion(string project)
    {
        var file = Path.Combine(project, "ProjectSettings", "ProjectVersion.txt");
        if (!File.Exists(file)) return null;
        foreach (var line in File.ReadLines(file))
            if (line.StartsWith("m_EditorVersion:", StringComparison.Ordinal)) return line["m_EditorVersion:".Length..].Trim() is { Length: > 0 } v ? v : null;
        return null;
    }

    /// <summary>Starts the project's editor on the hidden desktop, outside the session's job when Windows allows, writing its log
    /// under nst's state, and returns its process id, or 0 after printing why it did not start; desktop is the hidden desktop's
    /// handle, which the caller closes once the editor's server answers or the editor ends.</summary>
    static int Start(TextWriter output, string project, string version, out IntPtr desktop)
    {
        desktop = IntPtr.Zero;
        var exe = Path.Combine(HubEditors, version, "Editor", "Unity.exe");
        if (!File.Exists(exe)) { output.WriteLine($"the editor {version} that {project} names is not installed: there is no {exe}"); return 0; }
        // The first editor is never refused for memory; any other starts only into a share no running editor and no resident check
        // editor that is down holds. A refusal closes the idle editors first, which only happens when one runs, so the first editor never
        // closes anything. A worker's worktree never comes here: its checks go to the resident check editor.
        var (may, why) = StartRoom(project);
        if (may) output.WriteLine(why);
        else
        {
            // The repository's resident check editor is the one that must always run, so it starts whatever the memory and closes nothing.
            if (IsCheckProject(project)) output.WriteLine($"{why}, yet {project} is the repository's resident check editor, which always runs, so it starts");
            else
            {
                output.WriteLine($"{why}; the idle hidden editors nst started are closed first");
                // Memory an ended editor held comes back to the free list within a few seconds.
                if (CloseIdle(output, project) > 0) { Thread.Sleep(5000); (may, why) = StartRoom(project); output.WriteLine(why); }
                else output.WriteLine("no hidden editor nst started stands idle in a worktree no order or worker works in");
                if (!may) { output.WriteLine("so no editor was started"); return 0; }
            }
        }
        var log = LogFile(project);
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        var made = CreateDesktopW(HiddenDesktop, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
        if (made == IntPtr.Zero) { output.WriteLine($"cannot make the hidden desktop {HiddenDesktop} (error {Marshal.GetLastPInvokeError()})"); return 0; }
        var line = $"\"{exe}\" -projectPath \"{project}\" -logFile \"{log}\" {EditorFlags}";
        // The Package Manager clones a git package with the git on the editor's PATH, and on the hidden desktop nobody can answer a
        // prompt or a credential window, so git is put on PATH and told never to ask.
        var (environment, said) = EditorEnvironment(CurrentEnvironment(), File.Exists);
        output.WriteLine(said);
        var pid = Create(line, project, BreakawayFromJob | NewProcessGroup, environment);
        // A job that does not let its processes break away refuses the flag; the editor then starts inside it.
        var inJob = pid == 0 && Marshal.GetLastPInvokeError() == AccessDenied;
        if (inJob) pid = Create(line, project, NewProcessGroup, environment);
        if (pid == 0) { output.WriteLine($"cannot start {exe} (error {Marshal.GetLastPInvokeError()})"); CloseDesktop(made); return 0; }
        desktop = made;
        output.WriteLine($"started the hidden editor {version} on {project}: pid {pid}, desktop {HiddenDesktop}{(inJob ? " (inside this session's job, which refused breakaway)" : "")}, log {log}, flags {EditorFlags}");
        return pid;
    }

    /// <summary>Starts line in folder on the hidden desktop with environment as its whole environment block; returns its process id, or
    /// 0 with the error CreateProcessW gave kept as the last P/Invoke error.</summary>
    static int Create(string line, string folder, uint flags, IReadOnlyDictionary<string, string> environment)
    {
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = HiddenDesktop };
        var block = Marshal.StringToHGlobalUni(EnvironmentBlock(environment));
        try
        {
            var made = CreateProcessW(null, new StringBuilder(line), IntPtr.Zero, IntPtr.Zero, false, flags | UnicodeEnvironment, block, folder, ref startup, out var info);
            var error = Marshal.GetLastPInvokeError();
            if (!made) { Marshal.FreeHGlobal(block); block = IntPtr.Zero; Marshal.SetLastPInvokeError(error); return 0; }
            CloseHandle(info.Thread);
            CloseHandle(info.Process);
            return info.ProcessId;
        }
        finally { if (block != IntPtr.Zero) Marshal.FreeHGlobal(block); }
    }

    /// <summary>nst's own environment, which the editor would inherit.</summary>
    static Dictionary<string, string> CurrentEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (e.Key is string k && k.Length > 0 && !k.StartsWith('=')) env[k] = e.Value as string ?? "";
        return env;
    }

    /// <summary>A Unicode environment block: each NAME=VALUE sorted by name, case-insensitively, as Windows asks, each ended by a null,
    /// the block ended by one more, which StringToHGlobalUni adds.</summary>
    public static string EnvironmentBlock(IReadOnlyDictionary<string, string> environment) =>
        string.Concat(environment.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e => $"{e.Key}={e.Value}\0")) + (environment.Count == 0 ? "\0" : "");

    /// <summary>The places git.exe is looked for when PATH holds none, Git for Windows' own folders first.</summary>
    static IEnumerable<string> GitPlaces(IReadOnlyDictionary<string, string> env)
    {
        string? Of(string name) => env.TryGetValue(name, out var v) && v.Length > 0 ? v : null;
        foreach (var root in new[] { Of("ProgramFiles"), Of("ProgramW6432"), Of("ProgramFiles(x86)"), Of("LOCALAPPDATA") is { } local ? Path.Combine(local, "Programs") : null })
            if (root is not null) { yield return Path.Combine(root, "Git", "cmd"); yield return Path.Combine(root, "Git", "bin"); }
    }

    /// <summary>The environment the hidden editor starts with: env, with the folder of a git.exe on PATH, found on PATH or else in Git for
    /// Windows' folders, and GIT_TERMINAL_PROMPT=0 and GCM_INTERACTIVE=never, so git on the hidden desktop never waits on a prompt or a
    /// credential window; and the one line saying so. exists says whether a file is there.</summary>
    public static (Dictionary<string, string> Environment, string Said) EditorEnvironment(IReadOnlyDictionary<string, string> env, Func<string, bool> exists)
    {
        var made = new Dictionary<string, string>(env, StringComparer.OrdinalIgnoreCase);
        var path = made.TryGetValue("PATH", out var p) ? p : "";
        var onPath = path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(d => exists(Path.Combine(d, "git.exe")));
        string git;
        if (onPath is not null) git = $"git {Path.Combine(onPath, "git.exe")} is on its PATH";
        else if (GitPlaces(env).FirstOrDefault(d => exists(Path.Combine(d, "git.exe"))) is { } found)
        {
            made["PATH"] = path.Length == 0 ? found : $"{found};{path}";
            git = $"git {Path.Combine(found, "git.exe")} was not on PATH, so its folder was put first on the editor's PATH";
        }
        else git = $"no git.exe was found on PATH nor in {string.Join(", ", GitPlaces(env))}, so the editor cannot fetch a git package";
        made["GIT_TERMINAL_PROMPT"] = "0";
        made["GCM_INTERACTIVE"] = "never";
        return (made, $"the editor's environment: {git}; GIT_TERMINAL_PROMPT=0 and GCM_INTERACTIVE=never, so git never waits on a prompt or a credential window on the hidden desktop");
    }

    /// <summary>Runs a server command, and returns its reply envelope, or null when the server did not answer.</summary>
    static JsonNode? Exec(HttpClient http, Server server, string command, JsonObject parameters) =>
        Call(http, server, HttpMethod.Post, "/api/exec", new JsonObject { ["command"] = command, ["parameters"] = parameters }.ToJsonString());

    static JsonNode? Get(HttpClient http, Server server, string path) => Call(http, server, HttpMethod.Get, path, null);

    /// <summary>One request to the loopback server with its bearer token; a busy or failing reply is still read, since the server says why in its body.</summary>
    static JsonNode? Call(HttpClient http, Server server, HttpMethod method, string path, string? body)
    {
        try
        {
            using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{server.Port}{path}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);
            if (body is not null) request.Content = new StringContent(body, new UTF8Encoding(false), "application/json");
            using var response = http.Send(request);
            using var reader = new StreamReader(response.Content.ReadAsStream(), Encoding.UTF8);
            return JsonNode.Parse(reader.ReadToEnd());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>What a failed reply says: its error and details, or its busy reason.</summary>
    static string Said(JsonNode reply) =>
        string.Join(": ", new[] { Text(reply["error"]), Text(reply["errorDetails"]), Text(reply["busyReason"]) }.Where(s => s.Length > 0)) is { Length: > 0 } said ? said : reply.ToJsonString();

    /// <summary>A file another process keeps open for writing, read whole.</summary>
    static string ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var s) ? s : node is JsonValue other ? other.ToJsonString() : "";

    static int Int(JsonNode? node) =>
        node is JsonValue value && (value.TryGetValue<int>(out var n) || value.TryGetValue<string>(out var s) && int.TryParse(s, out n)) ? n : 0;

    const uint GenericAll = 0x10000000;
    const uint BreakawayFromJob = 0x01000000;
    const uint NewProcessGroup = 0x00000200;
    const uint UnicodeEnvironment = 0x00000400;
    const int AccessDenied = 5;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved3, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr attributes);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
