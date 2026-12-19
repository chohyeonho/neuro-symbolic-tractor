namespace Nst;

/// <summary>Every hidden editor nst starts or reuses is kept silent, so no game sound a test or a scene plays reaches the owner: nst sets
/// the editor's own master mute, UnityEditor.EditorUtility.audioMasterMute, the Game view's Mute Audio, by the same script eval
/// UnityScenes.cs uses. It is the AudioManager's master group mute held natively by the editor, so it lives in the editor alone and
/// is never the project's ProjectSettings/AudioManager.asset Global Volume, a tracked file whose volume the built game would keep.</summary>
/// <remarks>It is set each time an editor's pipeline server answers ready, which every start and every reuse waits on, and once more
/// right before each 'test run', so a domain reload or a play mode entry between them leaves no run heard.</remarks>
public static partial class UnityActions
{
    /// <summary>Sets the editor's master audio mute and prints what it was and what the editor reports it is now, tab apart.</summary>
    const string MuteCode =
        "var was = UnityEditor.EditorUtility.audioMasterMute; UnityEditor.EditorUtility.audioMasterMute = true; " +
        "return (was ? \"true\" : \"false\") + \"\\t\" + (UnityEditor.EditorUtility.audioMasterMute ? \"true\" : \"false\");";

    /// <summary>The line the mute is told by, or null when quiet and the editor was muted already: text is MuteCode's answer, null
    /// when the eval gave none, with why.</summary>
    public static string? MutedLine(string? text, string why, bool quiet)
    {
        if (text is null) return $"the editor's master audio could not be muted ({why}); nst mutes it again before the next test run";
        var said = text.TrimEnd('\r', '\n').Split('\t');
        if (said.Length < 2) return $"the editor gave no mute state to EditorUtility.audioMasterMute ({text.Trim()})";
        if (said[1] != "true") return $"the editor still reports audioMasterMute {said[1]} after nst set it true, so its sound may be heard";
        if (said[0] == "true") return quiet ? null : "the editor's master audio is muted: audioMasterMute true";
        return "muted the editor's master audio, the Game view's Mute Audio: audioMasterMute was false and is now true";
    }

    /// <summary>Mutes project's editor and prints how it went; quiet prints nothing when it was muted already.</summary>
    static void Mute(TextWriter output, HttpClient http, string project, bool quiet)
    {
        var (text, why) = EvalWhy(http, project, MuteCode);
        if (MutedLine(text, why, quiet) is { } line) output.WriteLine(line);
    }
}
