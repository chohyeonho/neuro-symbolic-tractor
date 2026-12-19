using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The check editor's open scenes are put back as its commit holds them before a test run: the Test Framework refuses to start
/// while a loaded scene has unsaved changes, since it would stop on a save prompt, and the pipeline server then answers 'test run' with
/// 'Cannot run tests: there are unsaved changes'. A scene of the check editor becomes dirty by itself, as when a project script marks it
/// on load or a checkout changed it on disk while it was open, and the check worktree is a throwaway checkout of a commit, so its changes
/// are dropped, never saved: saving would write into the commit being checked.</summary>
/// <remarks>Only the resident check editor is touched; an editor on any other checkout is someone's own, whose unsaved scene is his.</remarks>
public static partial class UnityActions
{
    /// <summary>When a loaded scene is dirty, drops its changes by an empty scene and opens the scenes that were open again from disk,
    /// the first single and the rest additive, falling back to the empty scene when one is dirty again at once; prints clean when none
    /// was dirty, else discarded, the dirty scenes, what is open now and 'dirty again' when the fallback was taken, tab apart.</summary>
    const string DropUnsavedCode =
        "var dirty = new System.Collections.Generic.List<string>(); var open = new System.Collections.Generic.List<string>(); " +
        "for (var i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) { var s = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i); " +
        "if (s.isDirty) dirty.Add(s.path.Length == 0 ? \"(untitled)\" : s.path); if (s.path.Length > 0) open.Add(s.path); } " +
        "if (dirty.Count == 0) return \"clean\"; " +
        "UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single); " +
        "var now = \"an empty scene\"; " +
        "for (var j = 0; j < open.Count; j++) UnityEditor.SceneManagement.EditorSceneManager.OpenScene(open[j], j == 0 ? UnityEditor.SceneManagement.OpenSceneMode.Single : UnityEditor.SceneManagement.OpenSceneMode.Additive); " +
        "if (open.Count > 0) now = string.Join(\", \", open); " +
        "var again = false; for (var k = 0; k < UnityEngine.SceneManagement.SceneManager.sceneCount; k++) if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(k).isDirty) again = true; " +
        "if (again) { UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single); now = \"an empty scene\"; } " +
        "return \"discarded\\t\" + string.Join(\", \", dirty) + \"\\t\" + now + \"\\t\" + (again ? \"dirty again\" : \"\");";

    /// <summary>Drops every loaded scene's changes by an empty scene, unsaved, for a scene that turns dirty again as soon as it is opened.</summary>
    const string EmptySceneCode =
        "UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single); return \"empty\";";

    /// <summary>The line DropUnsavedCode's text is told by, or null when nothing was dirty; one that is not its text, as no answer, says
    /// the scenes could not be checked, since the run's own refusal then tells whether one is dirty.</summary>
    public static string? DroppedScenesLine(string? text)
    {
        if (text is null) return "the check editor did not say whether a loaded scene has unsaved changes; the test run goes on";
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

    /// <summary>On the check editor, puts its loaded scenes back as the commit holds them before a test run, printing what it dropped.</summary>
    static void DropUnsavedScenes(TextWriter output, HttpClient http, string project)
    {
        if (DroppedScenesLine(EvalOn(http, project, DropUnsavedCode)) is { } line) output.WriteLine(line);
    }

    /// <summary>The server command exec for a test run on project: on the check editor a 'test run' refused for unsaved scene changes,
    /// as by a scene a project script dirties again after nst opened it, is asked once more after an empty scene drops them unsaved.</summary>
    static JsonNode? TestExec(TextWriter output, HttpClient http, string project, string command, JsonObject parameters)
    {
        if (Up(project) is not { } up) return null;
        // A JsonObject takes one parent, so the first ask sends a copy and the second may send parameters itself.
        var reply = Exec(http, up, command, (JsonObject)parameters.DeepClone());
        if (command != "test run" || !IsCheckProject(project) || !RefusedForUnsaved(reply)) return reply;
        output.WriteLine($"the check editor refused the test run for unsaved scene changes ({Said(reply!)}), so nst opened an empty scene without saving and asks once more");
        EvalOn(http, project, EmptySceneCode);
        return Up(project) is { } again ? Exec(http, again, command, parameters) : null;
    }
}
