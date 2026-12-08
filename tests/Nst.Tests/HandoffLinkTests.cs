using Xunit;

namespace Nst.Tests;

/// <summary>The parts of the handoff the contract tests fake: its settings, nst order, the real consumer tabs and the loop nst chat runs.</summary>
public sealed class HandoffLinkTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void The_longest_task_fits_a_windows_command_line_even_with_every_character_quoted()
    {
        var limits = HandoffLimits.Configured();
        Assert.True(limits.ConsumerMax > 0 && limits.HandTries > 0 && limits.ResultMs > 0);
        // A task travels in a herdr call as a chat message does: the exe's path, the session and pane, and the text.
        Assert.True(2 * limits.TaskMax + 1000 < 32767);
    }
}
