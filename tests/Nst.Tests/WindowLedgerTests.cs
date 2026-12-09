using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>The split chat tab's pane: the owner's lines come from the window folder the input pane writes, and the chat window's output goes back into it for the view pane.</summary>
public sealed class WindowLedgerTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("nst-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string Msgs => Path.Combine(root, "msgs");

    /// <summary>Writes a message as skim window input writes one.</summary>
    void Typed(long ns, string kind, string who, string text) =>
        File.WriteAllText(Path.Combine(Msgs, $"{ns:D20}-{kind}-1.json"), new JsonObject { ["kind"] = kind, ["who"] = who, ["text"] = text }.ToJsonString());

    List<JsonObject> Posted() => Directory.GetFiles(Msgs, "*.json").Order(StringComparer.Ordinal)
        .Select(f => (JsonObject)JsonNode.Parse(File.ReadAllText(f))!).Where(m => (string?)m["kind"] is "out" or "mark" && m.ContainsKey("id")).ToList();

    [Fact]
    public void SplitTabSendsOwnersLinesAndShowsAnswersThroughTheWindowFolder()
    {
        var pane = new WindowLedger(root, pollMs: 10);
        Typed(1, "mark", "window", "not a line of his");
        Typed(2, "in", "생산 → 소비", "a line the producer passed on");
        Typed(3, "in", "owner", "first line\nends with \\");
        Typed(4, "in", "owner", "second");
        // Each line of a message comes as ChatInput reads it, and it joins them back into the message as typed.
        var input = new ChatInput(1000);
        Assert.Null(input.Feed(pane.ReadLine()!));
        Assert.Equal("first line\nends with \\", input.Feed(pane.ReadLine()!));
        Assert.Equal("second", input.Feed(pane.ReadLine()!));
        // A window started again takes no line twice.
        Typed(5, "in", "owner", "third");
        Assert.Equal("third", new WindowLedger(root, pollMs: 10).ReadLine());
        // A line the owner sent to the producer with the input's target is his too.
        Typed(6, "prod", "owner", "to the producer");
        Assert.Equal("to the producer", pane.ReadLine());
        // An answer shows under who answered, and a reason as a mark.
        pane.Write("producer [1]:\nthe answer\n\n");
        pane.Write("nst: message 2: a reason\n");
        var posted = Posted();
        Assert.Equal(["out", "mark"], posted.Select(m => (string?)m["kind"]));
        // The producer shows by its window word alone, with no message number.
        Assert.Equal(["\uC0DD\uC0B0", "nst"], posted.Select(m => (string?)m["who"]));
        Assert.Equal(["the answer", "nst: message 2: a reason"], posted.Select(m => (string?)m["text"]));
    }
}
