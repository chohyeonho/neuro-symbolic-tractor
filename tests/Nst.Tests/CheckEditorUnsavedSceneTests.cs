using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The check editor's unsaved scenes, which the Test Framework refuses to run over, are dropped and told in one line.</summary>
public class CheckEditorUnsavedSceneTests
{
    [Fact]
    public void A_clean_editor_says_nothing()
    {
        Assert.Null(UnityActions.DroppedScenesLine("clean"));
    }

    [Fact]
    public void Dropped_scenes_are_named_with_what_is_open_now()
    {
        var line = UnityActions.DroppedScenesLine("discarded\tAssets/Scenes/VN/VNMain.unity\tAssets/Scenes/VN/VNMain.unity\t");
        Assert.NotNull(line);
        Assert.Contains("unsaved changes in Assets/Scenes/VN/VNMain.unity", line);
        Assert.Contains("without saving", line);
        Assert.EndsWith("from disk", line);
    }

    [Fact]
    public void A_scene_dirty_again_is_said_to_be_left_for_an_empty_scene()
    {
        var line = UnityActions.DroppedScenesLine("discarded\tAssets/Scenes/VN/VNMain.unity\tan empty scene\tdirty again");
        Assert.Contains("opened an empty scene", line);
        Assert.Contains("turned dirty again", line);
    }

    [Fact]
    public void No_answer_lets_the_run_go_on()
    {
        Assert.Contains("the test run goes on", UnityActions.DroppedScenesLine(null));
    }

    [Fact]
    public void The_refusal_for_unsaved_changes_is_told_apart()
    {
        var refused = JsonNode.Parse("{\"success\":false,\"error\":\"Parameter Validation Failed\",\"errorDetails\":\"Invalid Command Arguments: Cannot run tests: there are unsaved changes (Assets/Scenes/VN/VNMain.unity). The Test Framework would stop on a save prompt.\"}");
        var other = JsonNode.Parse("{\"success\":false,\"error\":\"busy\"}");
        var started = JsonNode.Parse("{\"success\":true,\"result\":{\"note\":\"unsaved changes\"}}");
        Assert.True(UnityActions.RefusedForUnsaved(refused));
        Assert.False(UnityActions.RefusedForUnsaved(other));
        Assert.False(UnityActions.RefusedForUnsaved(started));
        Assert.False(UnityActions.RefusedForUnsaved(null));
    }
}
