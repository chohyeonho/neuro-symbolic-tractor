using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The record an agent session keeps where the chat window reads it: a file naming the session under the agent's process id,
/// and a transcript of the owner's messages, each tool call and its result, and the answers, in the lines Transcript reads.</summary>
public sealed class SessionRecord
{
    readonly string transcript;
    string? last;

    public string Id { get; } = Guid.NewGuid().ToString();

    public string File => transcript;

    /// <summary>Writes the record of this process into files and opens an empty transcript beside it.</summary>
    public SessionRecord(AgentFiles files, int pid)
    {
        Directory.CreateDirectory(files.Sessions);
        System.IO.File.WriteAllText(Path.Combine(files.Sessions, $"{pid}.json"), new JsonObject { ["sessionId"] = Id, ["pid"] = pid, ["by"] = "nst agent" }.ToJsonString());
        transcript = Path.Combine(files.Transcripts, "nst", Id + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        System.IO.File.WriteAllText(transcript, "");
    }

    /// <summary>The owner's message.</summary>
    public void Owner(string text) => Line(new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = text } });

    /// <summary>A tool call and its result: an assistant line that asks for a tool, then the result as a tool result.</summary>
    public void Tool(ToolCall call, string result)
    {
        var id = "nst_" + Guid.NewGuid().ToString("N")[..12];
        Line(new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject
            {
                ["id"] = "msg_" + Guid.NewGuid().ToString("N"),
                ["role"] = "assistant",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = id, ["name"] = call.Action, ["input"] = new JsonObject { ["args"] = new JsonArray([.. call.Args.Select(a => JsonValue.Create(a))]) } }),
                ["stop_reason"] = "tool_use",
            },
        });
        Line(new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = result, ["is_error"] = false }) },
        });
    }

    /// <summary>The answer, then the line that says the turn ended there.</summary>
    public void Answer(string text)
    {
        Line(new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject
            {
                ["id"] = "msg_" + Guid.NewGuid().ToString("N"),
                ["role"] = "assistant",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                ["stop_reason"] = "end_turn",
            },
        });
        Line(new JsonObject { ["type"] = "system", ["subtype"] = "turn_duration" });
    }

    void Line(JsonObject line)
    {
        var uuid = Guid.NewGuid().ToString();
        line["uuid"] = uuid;
        line["parentUuid"] = last;
        last = uuid;
        System.IO.File.AppendAllText(transcript, line.ToJsonString() + "\n", new UTF8Encoding(false));
    }
}

/// <summary>An agent session nst runs in a pane: the owner's or the chat window's lines come in on the terminal, nst asks the engine and
/// runs its tool calls, and the answer prints here and goes into the session's transcript.</summary>
public static partial class AgentSession
{
    /// <summary>How long a line waits for the lines pasted with it, so a message of several lines goes to the engine as one.</summary>
    const int PasteMs = 300;

    [NstAction("agent", "run an agent session in this terminal: nst is the harness and the agent program its engine, with no tool but nst's; each message typed is one turn; as role consumer, a turn ends only once its answer went to the producer through tell", 3)]
    public static int Run(TextWriter output, string role = "")
    {
        var machine = Settings.Machine();
        if (!machine.TryGetValue("AgentProgram", out var agent) || agent.Count == 0)
        {
            output.WriteLine($"nst needs AgentProgram, the agent program and its arguments, in this machine's file ({Settings.Value("MachineFile")}).");
            return 1;
        }
        var folder = Environment.CurrentDirectory;
        var record = new SessionRecord(AgentFiles.Of(machine), Environment.ProcessId);
        return Converse(agent, folder, record, role == AgentPanes.ConsumerTab);
    }

    /// <summary>Runs the session in this terminal: each message typed, with the lines pasted with it, is one turn of the harness.</summary>
    static int Converse(IReadOnlyList<string> agent, string folder, SessionRecord record, bool consumer)
    {
        var harness = Configured(agent, consumer);
        var (inCode, outCode) = (Console.InputEncoding, Console.OutputEncoding);
        try
        {
            Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var screen = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            using var keys = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            screen.WriteLine($"nst agent in {folder}: session {record.Id}; type a message and press Enter.");
            using var engine = Start(agent)(folder);
            var lines = new BlockingCollection<string>();
            var reader = new Thread(() => { while (keys.ReadLine() is { } l) lines.Add(Typed(l)); lines.CompleteAdding(); }) { IsBackground = true };
            reader.Start();
            Report(screen, "idle");
            foreach (var first in lines.GetConsumingEnumerable())
            {
                var message = new StringBuilder(first);
                while (lines.TryTake(out var more, PasteMs)) message.Append('\n').Append(more);
                var text = message.ToString().Trim();
                if (text.Length == 0) continue;
                Report(screen, "working");
                using var idle = new Finally(() => Report(screen, "idle"));
                record.Owner(text);
                try
                {
                    var answer = harness.Ask(engine, text, folder, step =>
                    {
                        if (step.Call is { } call && step.Text.Length == 0) screen.WriteLine($"> {call.Action} {string.Join(' ', call.Args)}");
                        else if (step.Call is { } done) { record.Tool(done, step.Text); screen.WriteLine(Shown(step.Text)); }
                    });
                    record.Answer(answer);
                    screen.WriteLine(answer);
                }
                catch (InvalidOperationException e)
                {
                    record.Answer("nst: " + e.Message);
                    screen.WriteLine("nst: " + e.Message);
                }
            }
            return 0;
        }
        finally { (Console.InputEncoding, Console.OutputEncoding) = (inCode, outCode); }
    }

    /// <summary>A typed or pasted line without the terminal's control sequences, such as the bracketed-paste marks a pane wraps text in.</summary>
    public static string Typed(string line) => ControlSequence().Replace(line, "");

    [GeneratedRegex(@"\x1b\[[0-9;?]*[~A-Za-z]|\x1b")]
    private static partial Regex ControlSequence();

    /// <summary>Tells the Herdr pane this session runs in, if any, whether its agent is idle or working, so Herdr will send it prompts;
    /// says on screen when Herdr refused.</summary>
    static void Report(TextWriter screen, string state)
    {
        if (Environment.GetEnvironmentVariable("HERDR_BIN_PATH") is not { Length: > 0 } herdr
            || Environment.GetEnvironmentVariable("HERDR_PANE_ID") is not { Length: > 0 } pane) return;
        try
        {
            var (code, said, error) = Proc.Run(herdr, ["pane", "report-agent", "--source", "nst", "--agent", "claude", "--state", state, pane], null, 10000);
            if (code != 0) screen.WriteLine($"nst: Herdr did not take this pane's state {state}: {(said + error).Trim()}");
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            screen.WriteLine($"nst: Herdr did not take this pane's state {state}: {e.Message}");
        }
    }

    sealed class Finally(Action done) : IDisposable { public void Dispose() => done(); }

    /// <summary>A tool result as the pane shows it: its first lines only, since the whole result is in the transcript.</summary>
    static string Shown(string result)
    {
        var lines = result.ReplaceLineEndings("\n").Split('\n');
        return lines.Length <= 6 ? result : string.Join('\n', lines.Take(6)) + $"\n  ... {lines.Length - 6} more lines";
    }

    /// <summary>The harness with this machine's guard and the configured round cap, running nst actions as nst processes.</summary>
    public static Harness Configured(IReadOnlyList<string> agent, bool consumer = false) =>
        new(Start(agent), Harness.RunNst, new Guard(Settings.Machine(), Settings.Value("MachineFile"), CommitHook.Installed), Settings.Positive("EngineMaxRounds"))
            { TurnCheck = consumer ? (passed, reply, request) => Harness.ConsumerEnd(passed, reply, request, Settings.Positive("NoteMaxLines"), Settings.Positive("NoteMaxChars")) : null };

    /// <summary>Starts engines of agent, each with nst's system prompt and no tool of its own.</summary>
    public static EngineStarter Start(IReadOnlyList<string> agent) => folder => new ProcessEngine(agent, folder, Harness.SystemPrompt());

    [NstAction("agent-ask", "ask the agent one question in folder through nst's harness, the same engine and tools a session gets, and print each tool call and the answer", 3)]
    public static int Ask(TextWriter output, string folder, string question)
    {
        var machine = Settings.Machine();
        if (!machine.TryGetValue("AgentProgram", out var agent) || agent.Count == 0) { output.WriteLine("nst needs AgentProgram in this machine's file"); return 1; }
        var place = Path.GetFullPath(folder);
        using var engine = Start(agent)(place);
        var answer = Configured(agent).Ask(engine, question, place, step =>
        {
            if (step.Call is { } call && step.Text.Length > 0) output.WriteLine(Shown(step.Text));
            else if (step.Call is { } asked) output.WriteLine($"> {asked.Action} {string.Join(' ', asked.Args)}");
        });
        output.WriteLine(answer);
        return 0;
    }
}
