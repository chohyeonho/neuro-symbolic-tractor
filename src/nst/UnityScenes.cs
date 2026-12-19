using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The check editor's open scenes are put back as its commit holds them before a test run: the Test Framework refuses to start
/// while a loaded scene has unsaved changes, since it would stop on a save prompt, and the pipeline server then answers 'test run' with
/// 'Cannot run tests: there are unsaved changes'. A scene of the check editor becomes dirty by itself, as when a project script marks it
/// on load or a checkout changed it on disk while it was open, and the check worktree is a throwaway checkout of a commit, so its changes
/// are dropped, never saved: saving would write into the commit being checked.</summary>
/// <remarks>Only the resident check editor is touched; an editor on any other checkout is someone's own, whose unsaved scene is his.
/// The eval only reads which scenes are dirty and, when one is, asks for the drop on the editor's next update, as ResolveCode and
/// ExitPlayCode do, so the eval answers before the scenes change: a scene opened inside the eval itself held the editor's main thread
/// past the eval's own timeout, and the pipeline server, which answers on that thread, then answered neither the eval nor the 'test run'
/// after it. nst then waits until the server answers ready and the drop's outcome, kept in SessionState, is written.</remarks>
public static partial class UnityActions
{
    /// <summary>The SessionState key the scene drop writes its outcome under: pending until it ran, then DropUnsavedCode's old text.</summary>
    const string ScenesKey = "nst.scenes.dropped";

    /// <summary>How long nst waits for the drop asked on the editor's next update to have run and the server to answer ready again.</summary>
    static readonly TimeSpan SceneDropLimit = TimeSpan.FromSeconds(120);

    /// <summary>Prints clean when no loaded scene is dirty; else marks the outcome pending, asks on the editor's next update for the
    /// dirty scenes' changes to be dropped by an empty scene and the scenes that were open opened again from disk, the first single and the
    /// rest additive, falling back to the empty scene when one is dirty again at once, and prints dropping and the dirty scenes, tab apart.
    /// The drop writes discarded, the dirty scenes, what is open now and 'dirty again' when the fallback was taken, tab apart, under
    /// ScenesKey.</summary>
    const string DropUnsavedCode =
        "var dirty = new System.Collections.Generic.List<string>(); var open = new System.Collections.Generic.List<string>(); " +
        "for (var i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) { var s = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i); " +
        "if (s.isDirty) dirty.Add(s.path.Length == 0 ? \"(untitled)\" : s.path); if (s.path.Length > 0) open.Add(s.path); } " +
        "if (dirty.Count == 0) return \"clean\"; " +
        "UnityEditor.SessionState.SetString(\"" + ScenesKey + "\", \"pending\"); " +
        "UnityEditor.EditorApplication.delayCall += () => { " +
        "UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single); " +
        "var now = \"an empty scene\"; " +
        "for (var j = 0; j < open.Count; j++) UnityEditor.SceneManagement.EditorSceneManager.OpenScene(open[j], j == 0 ? UnityEditor.SceneManagement.OpenSceneMode.Single : UnityEditor.SceneManagement.OpenSceneMode.Additive); " +
        "if (open.Count > 0) now = string.Join(\", \", open); " +
        "var again = false; for (var k = 0; k < UnityEngine.SceneManagement.SceneManager.sceneCount; k++) if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(k).isDirty) again = true; " +
        "if (again) { UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single); now = \"an empty scene\"; } " +
        "UnityEditor.SessionState.SetString(\"" + ScenesKey + "\", \"discarded\\t\" + string.Join(\", \", dirty) + \"\\t\" + now + \"\\t\" + (again ? \"dirty again\" : \"\")); }; " +
        "return \"dropping\\t\" + string.Join(\", \", dirty);";

    /// <summary>Prints the drop's outcome as the drop wrote it under ScenesKey, or none when no drop was asked.</summary>
    const string DroppedReadCode = "return UnityEditor.SessionState.GetString(\"" + ScenesKey + "\", \"none\");";

    /// <summary>Drops every loaded scene's changes by an empty scene, unsaved, on the editor's next update, for a scene that turns dirty
    /// again as soon as it is opened.</summary>
    const string EmptySceneCode =
        "UnityEditor.EditorApplication.delayCall += () => UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single); return \"empty\";";

    /// <summary>The line the drop's outcome is told by, or null when nothing was dirty: text is DropUnsavedCode's answer or the outcome
    /// the drop wrote; null text, as no answer, says the scenes could not be checked, with why when it is known, since the run's own
    /// refusal then tells whether one is dirty.</summary>
    public static string? DroppedScenesLine(string? text, string why = "")
    {
        if (text is null) return $"the check editor did not say whether a loaded scene has unsaved changes{(why.Length > 0 ? $" ({why})" : "")}; the test run goes on";
        var said = text.TrimEnd('\r', '\n').Split('\t');
        if (said[0] == "clean") return null;
        if (said[0] != "discarded" || said.Length < 3) return $"the check editor gave no list of unsaved scenes ({text.Trim()}); the test run goes on";
        var again = said.Length > 3 && said[3] == "dirty again";
        return $"the check editor had unsaved changes in {said[1]}, which the Test Framework refuses to run over, so nst dropped them without saving, since the check worktree is a throwaway checkout of the commit, and opened {said[2]}"
            + (again ? ", as the scenes turned dirty again as soon as they were opened from disk, which a script of the project does on load" : " from disk");
    }

    /// <summary>Whether a reply to 'test run' refuses it for unsaved scene changes.</summary>
    public static bool RefusedForUnsaved(JsonNode? reply) =>
        reply is not null && reply["success"]?.GetValue<bool>() != true && Said(reply).Contains("unsaved changes", StringComparison.OrdinalIgnoreCase);

    /// <summary>A script eval on project's editor: its text, or null with why: no editor up, no answer, or what a refusing reply said.</summary>
    static (string? Text, string Why) EvalWhy(HttpClient http, string project, string code)
    {
        if (Up(project) is not { } server) return (null, "no editor of the check worktree has its pipeline server up");
        var reply = Exec(http, server, "script eval", new JsonObject { ["code"] = code, ["timeout"] = 20 });
        if (reply is null) return (null, $"its pipeline server, pid {server.Pid} port {server.Port}, gave no answer to the script eval within {RequestTimeout.TotalSeconds:0}s");
        return reply["success"]?.GetValue<bool>() == true ? (EvalText(reply), "") : (null, $"the script eval failed: {Said(reply)}");
    }

    /// <summary>Whether project's pipeline server answers ready now.</summary>
    static bool AnswersReady(HttpClient http, string project) =>
        Up(project) is { } server && Get(http, server, "/api/status") is { } status && Text(status["status"]) == "ready";

    /// <summary>On the check editor, puts its loaded scenes back as the commit holds them before a test run, printing what it dropped;
    /// logFrom is the editor log's length when the call began, whose later lines are printed when the editor does not answer.</summary>
    static void DropUnsavedScenes(TextWriter output, HttpClient http, string project, long logFrom)
    {
        var (text, why) = EvalWhy(http, project, DropUnsavedCode);
        if (text is null) { output.WriteLine(DroppedScenesLine(null, why)); LogTail(output, project, logFrom); return; }
        if (!text.StartsWith("dropping", StringComparison.Ordinal)) { if (DroppedScenesLine(text) is { } line) output.WriteLine(line); return; }
        var until = DateTime.UtcNow + SceneDropLimit;
        string? outcome = null;
        while (DateTime.UtcNow < until)
        {
            Thread.Sleep(2000);
            if (!AnswersReady(http, project)) continue;
            if (EvalWhy(http, project, DroppedReadCode).Text is { } read && read.StartsWith("discarded", StringComparison.Ordinal)) { outcome = read; break; }
        }
        if (outcome is not null) { output.WriteLine(DroppedScenesLine(outcome)); return; }
        var dirty = text.Split('\t') is { Length: > 1 } parts ? parts[1] : "a loaded scene";
        output.WriteLine($"the check editor had unsaved changes in {dirty}, and nst asked to drop them without saving, yet the drop had not run with the editor answering ready {SceneDropLimit.TotalSeconds:0}s later; the test run goes on");
        LogTail(output, project, logFrom);
    }

    /// <summary>How many of the lines the editor log gained since a call began are printed when the editor does not answer.</summary>
    const int LogTailLines = 30;

    /// <summary>Prints the last lines project's editor log gained since logFrom, its length when the call began, so an editor that gave
    /// no answer says itself what held it.</summary>
    static void LogTail(TextWriter output, string project, long logFrom)
    {
        var log = LogFile(project);
        var since = File.Exists(log) ? LogSince(log, logFrom) : [];
        if (since.Count == 0) { output.WriteLine($"the editor log {log} gained no line since this call began"); return; }
        output.WriteLine($"the editor log {log} gained {since.Count} lines since this call began{(since.Count > LogTailLines ? $", the last {LogTailLines}" : "")}:");
        foreach (var line in since.TakeLast(LogTailLines)) output.WriteLine($"  {line.TrimEnd('\r')}");
    }

    /// <summary>The editor log's length now, where a call's own lines begin.</summary>
    static long LogLength(string project)
    {
        try { return File.Exists(LogFile(project)) ? new FileInfo(LogFile(project)).Length : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The server command exec for a test run on project: on the check editor a 'test run' refused for unsaved scene changes,
    /// as by a scene a project script dirties again after nst opened it, is asked once more after an empty scene drops them unsaved; a
    /// 'test run' that gets no answer has the editor log's lines since the call began printed.</summary>
    static JsonNode? TestExec(TextWriter output, HttpClient http, string project, string command, JsonObject parameters, long logFrom)
    {
        if (Up(project) is not { } up)
        {
            if (command == "test run") { output.WriteLine($"no editor of {project} has its pipeline server up for 'test run'"); LogTail(output, project, logFrom); }
            return null;
        }
        // A JsonObject takes one parent, so the first ask sends a copy and the second may send parameters itself.
        var reply = Exec(http, up, command, (JsonObject)parameters.DeepClone());
        if (reply is null && command == "test run") { output.WriteLine($"the pipeline server, pid {up.Pid} port {up.Port}, gave no answer to 'test run' within {RequestTimeout.TotalSeconds:0}s"); LogTail(output, project, logFrom); }
        if (command != "test run" || !IsCheckProject(project) || !RefusedForUnsaved(reply)) return reply;
        output.WriteLine($"the check editor refused the test run for unsaved scene changes ({Said(reply!)}), so nst opened an empty scene without saving and asks once more");
        EvalWhy(http, project, EmptySceneCode);
        var until = DateTime.UtcNow + SceneDropLimit;
        while (DateTime.UtcNow < until && !AnswersReady(http, project)) Thread.Sleep(2000);
        Thread.Sleep(2000);
        return Up(project) is { } again ? Exec(http, again, command, parameters) : null;
    }
}
