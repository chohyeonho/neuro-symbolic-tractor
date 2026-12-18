using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The check editor is brought into edit mode, with no play mode start scene, before a commit is checked out in its check worktree:
/// an editor left in play mode, as by a project's own play bot cut off by a domain reload, takes no compile request and runs no test, and
/// EditorSceneManager.playModeStartScene left set sends the next play into another scene.</summary>
/// <remarks>Everything goes through the pipeline server's script eval: the mode and the start scene are read, ExitPlaymode is asked on the
/// editor's next update and waited on for at most ExitPlayLimit, the start scene is cleared, and the editor is watched for PlaySettle, since
/// a project script that keeps what it plays in SessionState can enter play mode again after the domain reload; then nst ends it once more,
/// and a third entry fails the turn with the scene named. nst never clears a project's own SessionState keys, since they are that script's.</remarks>
public static partial class UnityActions
{
    /// <summary>How long the editor may take to leave play mode once ExitPlaymode was asked.</summary>
    public static readonly TimeSpan ExitPlayLimit = TimeSpan.FromSeconds(60);

    /// <summary>How long the editor is watched after it left play mode, for a script that enters it again by itself.</summary>
    public static readonly TimeSpan PlaySettle = TimeSpan.FromSeconds(8);

    /// <summary>How long after ExitPlaymode was asked it is asked again while the editor still answers in play mode.</summary>
    static readonly TimeSpan ExitPlayAgain = TimeSpan.FromSeconds(15);

    /// <summary>Prints the editor's mode, playing, changing (isPlayingOrWillChangePlaymode alone) or edit, then the play mode start scene's
    /// path, empty when none, then the active scene's path, tab apart.</summary>
    const string PlayStateCode =
        "var start = UnityEditor.SceneManagement.EditorSceneManager.playModeStartScene; " +
        "return (UnityEditor.EditorApplication.isPlaying ? \"playing\" : UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode ? \"changing\" : \"edit\") " +
        "+ \"\\t\" + (start == null ? \"\" : UnityEditor.AssetDatabase.GetAssetPath(start)) + \"\\t\" + UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;";

    /// <summary>Asks the editor to leave play mode on its next update, so the eval answers before the mode changes.</summary>
    const string ExitPlayCode = "UnityEditor.EditorApplication.delayCall += () => UnityEditor.EditorApplication.ExitPlaymode(); return \"exiting\";";

    /// <summary>Clears the play mode start scene, so a play the project starts goes into its open scene.</summary>
    const string ClearStartCode = "UnityEditor.SceneManagement.EditorSceneManager.playModeStartScene = null; return \"cleared\";";

    /// <summary>The editor's mode as PlayStateCode prints it: playing, changing between modes, the start scene and the active scene.</summary>
    public sealed record PlayState(bool Playing, bool Changing, string Start, string Scene)
    {
        public bool InPlay => Playing || Changing;
    }

    /// <summary>Reads PlayStateCode's text, or null when it is not one, as when the editor gave no answer.</summary>
    public static PlayState? ParsePlayState(string? text)
    {
        if (text is null) return null;
        var said = text.TrimEnd('\r', '\n').Split('\t');
        if (said.Length < 3 || said[0] is not ("playing" or "changing" or "edit")) return null;
        return new(said[0] == "playing", said[0] == "changing", said[1].Trim(), said[2].Trim());
    }

    static string Named(string path) => path.Length == 0 ? "none" : path;

    /// <summary>Brings the editor eval talks to into edit mode with no play mode start scene, then runs checkout, returning its code; when
    /// the editor stays in play mode prints 'the check editor stayed in play mode: ...' and returns 1 without calling checkout. eval runs a
    /// script eval and gives its text, or null for no answer; a null eval, as when no editor is up, goes straight to checkout.</summary>
    public static int EditModeThenCheckout(TextWriter output, Func<string, string?>? eval, Func<DateTime> now, Action<TimeSpan> sleep, Func<int> checkout)
    {
        if (eval is not null && ToEditMode(output, eval, now, sleep) is { } stayed)
        {
            output.WriteLine($"the check editor stayed in play mode: {stayed}; the commit in the check worktree was not changed");
            return 1;
        }
        return checkout();
    }

    /// <summary>Brings the editor into edit mode and clears its play mode start scene, doing nothing when it is in edit mode with none set;
    /// ends play mode once more when the editor enters it again by itself within PlaySettle. Returns null once it is in edit mode, else why
    /// it stayed in play mode.</summary>
    public static string? ToEditMode(TextWriter output, Func<string, string?> eval, Func<DateTime> now, Action<TimeSpan> sleep)
    {
        var state = ParsePlayState(eval(PlayStateCode));
        if (state is null)
        {
            output.WriteLine("the check editor did not say whether it is in play mode, so the checkout goes on as in edit mode");
            return null;
        }
        if (!state.InPlay && state.Start.Length == 0) return null;
        var exits = 0;
        while (true)
        {
            if (state.InPlay)
            {
                if (exits == 2) return $"it went into play mode again by itself each time nst ended it, {exits} times (scene {Named(state.Scene)}, playModeStartScene {Named(state.Start)})";
                exits++;
                output.WriteLine($"the check editor was in play mode (scene {Named(state.Scene)}, playModeStartScene {Named(state.Start)}), so nst asked UnityEditor.EditorApplication.ExitPlaymode() before the checkout");
                var asked = now();
                var until = asked + ExitPlayLimit;
                eval(ExitPlayCode);
                while (true)
                {
                    sleep(TimeSpan.FromSeconds(1));
                    // Leaving play mode reloads the domain, so an eval meanwhile may get no answer; only an answer counts.
                    var seen = ParsePlayState(eval(PlayStateCode));
                    if (seen is { InPlay: false }) { state = seen; break; }
                    if (now() > until) return $"UnityEditor.EditorApplication.ExitPlaymode() was asked and it was still in play mode {ExitPlayLimit.TotalSeconds:0}s later (scene {Named((seen ?? state).Scene)})";
                    if (seen is not null && now() - asked >= ExitPlayAgain) { eval(ExitPlayCode); asked = now(); }
                }
                output.WriteLine("the check editor is in edit mode");
            }
            if (state.Start.Length > 0)
                output.WriteLine(eval(ClearStartCode) == "cleared"
                    ? $"cleared EditorSceneManager.playModeStartScene, which was {state.Start}"
                    : $"EditorSceneManager.playModeStartScene, {state.Start}, was not cleared: the editor did not take it");
            if (exits == 0) return null;
            PlayState? again = null;
            var watch = now() + PlaySettle;
            while (now() < watch)
            {
                sleep(TimeSpan.FromSeconds(1));
                if (ParsePlayState(eval(PlayStateCode)) is { InPlay: true } s) { again = s; break; }
            }
            if (again is null) return null;
            output.WriteLine($"the check editor went into play mode again by itself after nst ended it (scene {Named(again.Scene)}, playModeStartScene {Named(again.Start)}): a script of the project enters it again, as one that keeps what it plays in SessionState over a domain reload; nst does not clear the project's own SessionState{(exits < 2 ? ", and ends play mode once more" : "")}");
            state = again;
        }
    }

    /// <summary>The script eval on project's editor through http, its text, or null when no editor is up or it gave no answer; the server is
    /// looked up for every call, since a domain reload names it again.</summary>
    static string? EvalOn(HttpClient http, string project, string code)
    {
        if (Up(project) is not { } server) return null;
        var reply = Exec(http, server, "script eval", new JsonObject { ["code"] = code, ["timeout"] = 20 });
        return reply is not null && reply["success"]?.GetValue<bool>() == true ? EvalText(reply) : null;
    }

    /// <summary>' because the check editor was in play mode (scene ...)' when project's editor says it is in play mode, else empty, for a
    /// request it did not take.</summary>
    static string PlayModeCause(HttpClient http, string project) =>
        ParsePlayState(EvalOn(http, project, PlayStateCode)) is { InPlay: true } s
            ? $" because {(IsCheckProject(project) ? "the check editor" : "the editor")} was in play mode (scene {Named(s.Scene)}, playModeStartScene {Named(s.Start)})"
            : "";
}
