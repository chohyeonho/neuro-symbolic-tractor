using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>nst install and nst up write the machine-file keys nst knows and give the line to add for each key only the owner knows;
/// nst up says every pane must restart when the running session was started with an older machine file.</summary>
public sealed class MachineSetupTests : IDisposable
{
    /// <summary>This test's own folder, its name stamped with the time, so nothing outside it is written.</summary>
    readonly string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "nst-machine-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6])).FullName;

    public void Dispose() => HerdrTests.Delete(root);

    const string AgentProgramLine = "  \"AgentProgram\": [\"<the engine program nst agent runs>\", \"<each of its arguments>\"]";
    const string ProtectedReposLine = "  \"ProtectedRepos\": [\"<the full path of each repository no consumer may delete>\"]";
    const string AiCreditLine = "  \"AiCredit\": [\"<a pattern each AI credit line in a commit message matches>\"]";

    static IReadOnlyList<string> Lines(string said) => said.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData(null)]
    public void An_empty_machine_file_gets_the_keys_nst_knows_and_the_owner_the_exact_line_for_each_other_key(string? text)
    {
        var file = Path.Combine(root, "machine.json");
        if (text is not null) File.WriteAllText(file, text);
        var home = Directory.CreateDirectory(Path.Combine(root, "home")).FullName;
        var output = Path.Combine(home, "out");
        using var said = new StringWriter();
        Assert.False(MachineSetup.Complete(file, said, home));
        var machine = Settings.Machine(file);
        Assert.Equal(["~/.nst/agents/sessions"], machine["AgentSessionFolder"]);
        Assert.Equal(["~/.nst/agents/transcripts"], machine["AgentTranscriptFolder"]);
        // Home is the folder nst ran in, Output a folder out under it that git ignores, and WorkRoots Home alone.
        Assert.Equal([home], machine["Home"]);
        Assert.Equal([output], machine["Output"]);
        Assert.Equal([home], machine["WorkRoots"]);
        Assert.Equal("*\n", File.ReadAllText(Path.Combine(output, ".gitignore")));
        Assert.Equal(5, machine.Count);
        Assert.Equal(
            [$"nst: wrote AgentSessionFolder, AgentTranscriptFolder into this machine's file ({file})",
                $"nst: set Home to {home}, the folder nst ran in; to change it, edit \"Home\" in {file}",
                $"nst: set Output to {output}, a folder out under Home that git ignores; to change it, edit \"Output\" in {file}",
                $"nst: set WorkRoots to {home}, Home alone; to change it, edit \"WorkRoots\" in {file}",
                $"nst: this machine's file ({file}) lacks what only you know; add each of these lines to its object, then run this again:",
                AgentProgramLine, ProtectedReposLine, AiCreditLine],
            Lines(said.ToString()));
        // Each line, added as it is given, makes the file whole.
        var whole = File.ReadAllText(file).TrimEnd().TrimEnd('}').TrimEnd() + ",\n" + string.Join(",\n", [AgentProgramLine, ProtectedReposLine, AiCreditLine]) + "\n}\n";
        File.WriteAllText(file, whole);
        using var again = new StringWriter();
        Assert.True(MachineSetup.Complete(file, again, home));
        Assert.Equal("", again.ToString());
        Assert.Equal(whole, File.ReadAllText(file));
    }

    [Fact]
    public void A_key_the_machine_file_has_is_kept_as_it_is_and_only_the_missing_ones_are_written()
    {
        var file = Path.Combine(root, "machine.json");
        File.WriteAllText(file, """{ "AgentProgram": ["C:/tools/claude.exe", "--permission-mode", "bypassPermissions"], "AgentSessionFolder": ["D:/sessions"], "ProtectedRepos": ["~/work"], "AiCredit": ["x"], "WorkRoots": ["~/work"] }""");
        using var said = new StringWriter();
        Assert.True(MachineSetup.Complete(file, said, root));
        var machine = Settings.Machine(file);
        Assert.Equal(["C:/tools/claude.exe", "--permission-mode", "bypassPermissions"], machine["AgentProgram"]);
        Assert.Equal(["D:/sessions"], machine["AgentSessionFolder"]);
        Assert.Equal(["~/.nst/agents/transcripts"], machine["AgentTranscriptFolder"]);
        Assert.Equal(["~/work"], machine["WorkRoots"]);
        Assert.Equal(["AgentProgram", "AgentSessionFolder", "ProtectedRepos", "AiCredit", "WorkRoots", "AgentTranscriptFolder", "Home", "Output"],
            ((JsonObject)Settings.Json(File.ReadAllText(file))!).Select(k => k.Key));
        Assert.Equal([$"nst: wrote AgentTranscriptFolder into this machine's file ({file})",
                $"nst: set Home to {root}, the folder nst ran in; to change it, edit \"Home\" in {file}",
                $"nst: set Output to {Path.Combine(root, "out")}, a folder out under Home that git ignores; to change it, edit \"Output\" in {file}"],
            Lines(said.ToString()));
    }

    [Fact]
    public void A_machine_file_nst_cannot_read_is_named_and_left_as_it_is()
    {
        var file = Path.Combine(root, "machine.json");
        File.WriteAllText(file, "{ not json");
        Assert.Contains(file, Assert.Throws<InvalidOperationException>(() => MachineSetup.Complete(file, TextWriter.Null)).Message);
        Assert.Equal("{ not json", File.ReadAllText(file));
    }

    /// <summary>Runs the built nst with args under home, without a terminal, and returns its exit code and what it printed.</summary>
    static (int Code, string Out) Run(string home, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "nst"), args)
            { WorkingDirectory = home, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = home;
        using var nst = System.Diagnostics.Process.Start(start)!;
        nst.StandardInput.Close();
        var said = nst.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        nst.StandardError.ReadToEnd();
        Assert.True(nst.WaitForExit(60000));
        return (nst.ExitCode, said.Result.Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData("install")]
    [InlineData("up")]
    public void Nst_install_and_nst_up_on_an_empty_machine_file_write_what_nst_knows_and_refuse_with_the_lines_to_add(string action)
    {
        var file = Path.GetFullPath(AgentPanesTests.InHome(root, "MachineFile"));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "");
        var (code, said) = Run(root, action);
        Assert.Equal(1, code);
        var home = Path.GetFullPath(root);
        Assert.Equal(
            [$"nst: wrote AgentSessionFolder, AgentTranscriptFolder into this machine's file ({file})",
                $"nst: set Home to {home}, the folder nst ran in; to change it, edit \"Home\" in {file}",
                $"nst: set Output to {Path.Combine(home, "out")}, a folder out under Home that git ignores; to change it, edit \"Output\" in {file}",
                $"nst: set WorkRoots to {home}, Home alone; to change it, edit \"WorkRoots\" in {file}",
                $"nst: this machine's file ({file}) lacks what only you know; add each of these lines to its object, then run this again:",
                AgentProgramLine, ProtectedReposLine, AiCreditLine],
            Lines(said));
        Assert.Equal(["AgentSessionFolder", "AgentTranscriptFolder", "Home", "Output", "WorkRoots"], Settings.Machine(file).Keys);
        // Nothing past the refusal ran: no nst was published, and no session was recorded.
        Assert.False(Directory.Exists(AgentPanesTests.InHome(root, "NstBin")));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.machine.sha256"));
    }

    [Fact]
    public void A_session_started_with_an_older_machine_file_or_before_nst_recorded_one_must_restart_every_pane()
    {
        var file = Path.Combine(root, "machine.json");
        File.WriteAllText(file, """{ "AiCredit": ["x"] }""");
        var stamp = MachineSetup.StampOf(file, "nst-s");
        Assert.Equal(Path.Combine(root, "nst-s.machine.sha256"), stamp);
        var before = MachineSetup.Older(file, stamp, "nst-s", "herdr");
        Assert.Equal($"nst: the agents' session nst-s was started before nst recorded which machine file it read, not {file} as it is now; every pane must restart to read it: stop the session with herdr --session nst-s session stop nst-s, then run nst up again", before);
        MachineSetup.Record(file, stamp);
        Assert.Null(MachineSetup.Older(file, stamp, "nst-s", "herdr"));
        File.WriteAllText(file, """{ "AiCredit": ["x", "y"] }""");
        Assert.Contains("nst-s was started with an older machine file, not", MachineSetup.Older(file, stamp, "nst-s", "herdr"));
        Assert.Contains("every pane must restart", MachineSetup.Older(file, stamp, "nst-s", "herdr"));
    }
}
