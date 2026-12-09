using Xunit;

namespace Nst.Tests;

/// <summary>Chat's main is the producer nst up starts, and each nst up brings back the same one with its earlier lines.</summary>
public sealed class MainSessionTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void The_first_up_records_the_main_the_next_resumes_it_and_a_replaced_main_is_recorded()
    {
        var files = new AgentFiles(Path.Combine(root, "sessions"), Path.Combine(root, "transcripts"));
        var main = Path.Combine(root, "nst-000000000000.main.json");
        // The first up records the session it starts.
        var first = AgentSession.Main(main, files, 1);
        Assert.Contains(first.Id, File.ReadAllText(main));
        first.Owner("is this the nst producer main?");
        first.Answer("yes, the producer main");
        // The next up resumes that session, with its earlier lines, and the record stays.
        var again = AgentSession.Main(main, files, 2);
        Assert.Equal(first.Id, again.Id);
        Assert.Equal([("owner", "is this the nst producer main?"), ("answer", "yes, the producer main")], again.Earlier());
        Assert.Contains("message: is this the nst producer main?", AgentSession.Resumed(again.Earlier()));
        again.Owner("and the order?");
        Assert.Equal(3, again.Earlier().Count);
        // A main whose transcript is gone is replaced, and the record names the new one.
        File.Delete(again.File);
        var replaced = AgentSession.Main(main, files, 3);
        Assert.NotEqual(first.Id, replaced.Id);
        Assert.Contains(replaced.Id, File.ReadAllText(main));
        Assert.Empty(replaced.Earlier());
        Assert.Equal("", AgentSession.Resumed(replaced.Earlier()));
    }

    [Fact]
    public void The_producer_starts_knowing_its_role_what_nst_is_and_the_principle_lines()
    {
        var prompt = Harness.SystemPrompt(AgentPanes.ProducerTab);
        Assert.StartsWith(Harness.Global(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), prompt);
        Assert.Contains("\nYou are the NST producer main", "\n" + prompt);
        Assert.All(Actions.About.Concat(PrincipleLines.Shown(Actions.Principles)), line => Assert.Contains(line, prompt));
        Assert.DoesNotContain("producer main", Harness.SystemPrompt());
        Assert.Contains("Call the owner Sam,", Harness.SystemPrompt(AgentPanes.ProducerTab, "Sam"));
        Assert.DoesNotContain("Call the owner", Harness.SystemPrompt(AgentPanes.ProducerTab));
    }
}
