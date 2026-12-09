using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The producer and its consumers talk by one line typed into each other's input, and the chat shows only the owner and the producer.</summary>
public sealed class ChannelTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void Lines_between_producer_and_consumer_reach_each_others_input_and_never_the_chat_view()
    {
        // The panes of the session, by tab, and the chat view the owner reads.
        var typed = new Dictionary<string, List<string>> { [AgentPanes.ProducerTab] = [], ["consumer-1"] = [], [AgentPanes.ChatTab] = [] };
        Action<string> Pane(string tab) => line => typed[tab].Add(line);
        _ = new WindowLedger(Path.Combine(root, "window"));
        var (brief, result) = (Path.Combine(root, "order-1.brief.md"), Path.Combine(root, "order-1.result.md"));
        File.WriteAllText(brief, "also fix the second stale line\n");
        File.WriteAllText(result, "fixed\n");
        var output = new StringWriter();
        Assert.Equal(0, Tell.Send(output, "consumer-1", brief, Pane("consumer-1")));
        Assert.Equal(0, Tell.Send(output, AgentPanes.ProducerTab, result, Pane(AgentPanes.ProducerTab)));
        Assert.Equal([brief], typed["consumer-1"]);
        Assert.Equal([result], typed[AgentPanes.ProducerTab]);
        // The chat tab is the owner's: no agent line goes there.
        Assert.Equal(1, Tell.Send(output, AgentPanes.ChatTab, result, Pane(AgentPanes.ChatTab)));
        Assert.Empty(typed[AgentPanes.ChatTab]);
        // The handoff's lines go to the order log; a failed order goes to the producer's input; none reaches the chat view.
        var log = new FakePane();
        var inbox = new ProducerInbox(log, Pane(AgentPanes.ProducerTab));
        inbox.Write("order [1]: handed to consumer-1 in C:\\work\n");
        inbox.Write("consumer [1]:\nfixed\n\n");
        inbox.Write("nst: order 2: the consumer stopped\n");
        Assert.Equal([result, "nst: order 2: the consumer stopped"], typed[AgentPanes.ProducerTab]);
        Assert.Contains("consumer [1]:\nfixed", log.Shown.ToString());
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "window", "msgs")));
    }

    [Theory]
    [InlineData("{result} is done")]
    [InlineData("{missing}")]
    [InlineData("did you mean the second line?")]
    [InlineData("ok, agreed")]
    [InlineData("{result}\n{result}")]
    public void A_line_between_sessions_that_is_not_one_existing_result_path_is_refused(string line)
    {
        var result = Path.Combine(root, "order-1.result.md");
        File.WriteAllText(result, "fixed\n");
        line = line.Replace("{result}", result).Replace("{missing}", Path.Combine(root, "order-9.result.md"));
        var typed = new List<string>();
        var output = new StringWriter();
        Assert.Equal(1, Tell.Send(output, AgentPanes.ProducerTab, line, typed.Add));
        Assert.Empty(typed);
        Assert.Equal(Tell.NotReport, output.ToString().Trim());
    }

    [Fact]
    public void Order_status_prints_an_orders_state_tab_and_result_from_the_journal()
    {
        var journal = new OrderJournal(Path.Combine(root, "orders.json"));
        var order = journal.Add(WorkOrder.Parse(root, "fix the stale line", 4000));
        journal.Put(order with { State = OrderState.Done, Result = "fixed it, committed as 52997de", HandedAt = DateTimeOffset.Now });
        journal.Add(WorkOrder.Parse(root, "second task", 4000));
        var output = new StringWriter();
        Assert.Equal(0, Handoff.Status(output, journal, "1"));
        Assert.Equal($"order [1]: Done in {root}, tab consumer-1\ntask: fix the stale line\nresult: fixed it, committed as 52997de\n", output.ToString().ReplaceLineEndings("\n"));
        output = new StringWriter();
        Assert.Equal(0, Handoff.Status(output, journal, "2"));
        Assert.StartsWith("order [2]: Queued in", output.ToString());
        Assert.Contains("tab not opened yet", output.ToString());
        output = new StringWriter();
        Assert.Equal(1, Handoff.Status(output, journal, "3"));
        Assert.Contains("no order 3", output.ToString());
    }
}
