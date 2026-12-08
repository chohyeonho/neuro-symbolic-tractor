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

    /// <summary>A Korean word, built from its code points, since this repository holds no Hangul.</summary>
    static readonly string Korean = new([(char)0xC548, (char)0xB155]);

    /// <summary>The folder nst order runs in; with no machine file it is the agents' work folder.</summary>
    string Cwd => Directory.CreateDirectory(Path.Combine(root, "work")).FullName;

    /// <summary>The order journal nst order writes for Cwd, under the home folder the test gives it.</summary>
    string Journal => Path.Combine(root, ".nst", AgentPanes.SessionName(Cwd) + ".orders.json");

    /// <summary>Runs nst order as a separate process with root as its home, so it never reads this machine's own file.</summary>
    (int Code, string Out) Order(params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "nst"), ["order", .. args])
            { WorkingDirectory = Cwd, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = root;
        using var nst = System.Diagnostics.Process.Start(start)!;
        nst.StandardInput.Close();
        var said = nst.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        nst.StandardError.ReadToEnd();
        Assert.True(nst.WaitForExit(60000));
        return (nst.ExitCode, said.Result.Replace("\r\n", "\n"));
    }

    [Fact]
    public void Nst_order_journals_the_order_beside_the_chat_journal_and_prints_its_id()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, Korean)).FullName;
        Assert.Equal((0, "{\"id\":1}\n"), Order(folder + Path.DirectorySeparatorChar, "fix the build " + Korean + "\r\nthen test"));
        Assert.Equal((0, "{\"id\":2}\n"), Order(root, "second"));
        var records = new OrderJournal(Journal).Records();
        Assert.Equal([(1L, folder, "fix the build " + Korean + "\nthen test"), (2, root, "second")], records.Select(r => (r.Id, r.Folder, r.Task)));
        Assert.All(records, r => Assert.Equal(OrderState.Queued, r.State));
    }

    [Theory]
    [InlineData("relative", "task", "is not a full path")]
    [InlineData("{root}/missing", "task", "does not exist")]
    [InlineData("{root}", " \n\t", "the task is blank")]
    [InlineData("{root}", "a\u001bb", "U+001B")]
    [InlineData("{root}", "{long}", "over the limit")]
    public void Nst_order_refuses_an_order_it_cannot_take_and_journals_nothing(string folder, string task, string why)
    {
        var (code, said) = Order(folder.Replace("{root}", root), task == "{long}" ? new string('x', HandoffLimits.Configured().TaskMax + 1) : task);
        Assert.Equal(1, code);
        Assert.StartsWith("nst: ", said);
        Assert.Contains(why, said);
        Assert.Contains("nothing was journaled", said);
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public void Nst_order_names_a_machine_file_it_cannot_read_and_journals_nothing()
    {
        Directory.CreateDirectory(Path.Combine(root, ".nst"));
        File.WriteAllText(Path.Combine(root, ".nst", "machine.json"), "{ not json");
        var (code, said) = Order(root, "task");
        Assert.Equal(1, code);
        Assert.StartsWith("nst: machine file ", said);
        Assert.False(File.Exists(Journal));
    }
}
