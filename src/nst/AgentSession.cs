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

    public string Id { get; }

    public string File => transcript;

    /// <summary>Writes the record of this process into files and opens an empty transcript beside it, or, given resume, the session
    /// whose transcript is there, kept with its earlier lines.</summary>
    public SessionRecord(AgentFiles files, int pid, string? resume = null)
    {
        Directory.CreateDirectory(files.Sessions);
        var resumed = resume is not null && System.IO.File.Exists(Of(files, resume));
        Id = resumed ? resume! : Guid.NewGuid().ToString();
        System.IO.File.WriteAllText(Path.Combine(files.Sessions, $"{pid}.json"), new JsonObject { ["sessionId"] = Id, ["pid"] = pid, ["by"] = "nst agent" }.ToJsonString());
        transcript = Of(files, Id);
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        if (!resumed) System.IO.File.WriteAllText(transcript, "");
        // A resumed transcript goes on from its last line, so its chain of lines stays whole.
        else last = System.IO.File.ReadLines(transcript).Select(l => JsonNode.Parse(l)?["uuid"]?.GetValue<string>()).LastOrDefault(u => u is not null);
    }

    /// <summary>The transcript file of session id.</summary>
    public static string Of(AgentFiles files, string id) => Path.Combine(files.Transcripts, "nst", id + ".jsonl");

    /// <summary>The owner's messages and the answers in the transcript so far, in order, as (who, text): "owner" or "answer".</summary>
    public IReadOnlyList<(string Who, string Text)> Earlier()
    {
        var lines = new List<(string, string)>();
        foreach (var raw in System.IO.File.ReadLines(transcript))
        {
            if (JsonNode.Parse(raw)?["message"] is not JsonObject m) continue;
            var role = m["role"]?.GetValue<string>();
            if (role == "user" && m["content"] is JsonValue said) lines.Add(("owner", said.GetValue<string>()));
            else if (role == "assistant" && m["content"] is JsonArray parts && parts.FirstOrDefault() is JsonObject part
                && part["type"]?.GetValue<string>() == "text") lines.Add(("answer", part["text"]?.GetValue<string>() ?? ""));
        }
        return lines;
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

    [NstAction("agent", "run an agent session in this terminal: nst is the harness and the agent program its engine, with no tool but nst's; each message typed is one turn; role producer or consumer gives the session its role; role research is a consumer that only researches, run on SonnetProgram, while every other role runs AgentProgram; a consumer given resume, a session id, goes on with that session and its earlier lines", 3)]
    public static int Run(TextWriter output, string role = "", string resume = "")
    {
        var machine = Settings.Machine();
        // A research consumer is a consumer in all but its engine.
        var research = role == AgentPanes.ResearchRole;
        if (research) role = AgentPanes.ConsumerTab;
        if (MachineSetup.Engine(machine, sonnet: research) is not { } agent)
        {
            output.WriteLine($"nst needs AgentProgram, the agent program and its arguments, in this machine's file ({Settings.Value("MachineFile")}).");
            return 1;
        }
        var folder = Environment.CurrentDirectory;
        var files = AgentFiles.Of(machine);
        // The producer is chat's main: each nst up brings back the same one, recorded beside the machine file.
        var main = role == AgentPanes.ProducerTab
            ? Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, AgentPanes.SessionName(AgentPanes.Home(machine, folder)) + ".main.json")
            : null;
        // A consumer reopened for its order goes on with the session it had.
        var record = main is null ? new SessionRecord(files, Environment.ProcessId, resume.Length > 0 ? resume : null) : Main(main, files, Environment.ProcessId);
        return Converse(agent, folder, record, role);
    }

    /// <summary>How many earlier lines a resumed session shows on its screen.</summary>
    const int EarlierMax = 40;

    /// <summary>The session's earlier lines as the engine gets them when claude holds no session of its id: the newest lines whose
    /// text fits in max characters, oldest first, under a line saying what they are; empty when there are none.</summary>
    /// <remarks>nst keeps every session's transcript, so a session an earlier engine ran goes on holding its work, not blank.</remarks>
    public static string Carried(IReadOnlyList<(string Who, string Text)> earlier, int max)
    {
        var kept = new List<string>();
        var used = 0;
        foreach (var (who, text) in earlier.Reverse())
        {
            var line = $"{(who == "owner" ? "message" : "your answer")}: {text}\n";
            if (used + line.Length > max) break;
            kept.Add(line);
            used += line.Length;
        }
        if (kept.Count == 0) return "";
        kept.Reverse();
        var cut = kept.Count < earlier.Count ? $" (the newest {kept.Count} of {earlier.Count})" : "";
        return $"nst opened this session again in a new engine. Its earlier lines{cut}, oldest first:\n{string.Concat(kept)}\nThe message now:\n";
    }

    /// <summary>The main's session record: the session file main names, resumed with its earlier lines, or a new one that main then names.</summary>
    /// <remarks>The file changes only when the main is replaced, as when the transcript of the session it names is gone.</remarks>
    public static SessionRecord Main(string main, AgentFiles files, int pid)
    {
        var named = System.IO.File.Exists(main) ? JsonNode.Parse(System.IO.File.ReadAllText(main))?["id"]?.GetValue<string>() : null;
        var record = new SessionRecord(files, pid, named);
        if (record.Id != named) System.IO.File.WriteAllText(main, new JsonObject { ["id"] = record.Id }.ToJsonString());
        return record;
    }

    /// <summary>Runs the session in this terminal: each message typed, with the lines pasted with it, is one turn of the harness.</summary>
    static int Converse(IReadOnlyList<string> agent, string folder, SessionRecord record, string role)
    {
        var harness = Configured();
        // The producer's engine gets, with each line of the owner's, the wiki's theory sections the line touches first, then the
        // episodes that line and its last answer recall.
        if (role == AgentPanes.ProducerTab)
            harness = harness.Remembering((line, act) => FromOwner(line) ? Recall.Handed(line, act, Feeling.None, new EpisodeStore()) : "",
                line => FromOwner(line) ? Recall.Grounds(line) : "", Recall.DecisionList());
        // and the first pass of an episode for that line, so keeping one is a single remember call with only what needs judgment.
        if (role == AgentPanes.ProducerTab) harness = harness.Drafting((line, act, at) => new EpisodeStore().FirstPass(line, act, at));
        // and, first of all, his ticks in the decision list that changed since its last turn, read by nst from the file itself.
        if (role == AgentPanes.ProducerTab) harness = harness.Watching(() => Decide.Ticks(Recall.DecisionList()));
        // and, at the top of every round's results, each line of his in its chat window that no answer has named yet.
        if (role == AgentPanes.ProducerTab) { var window = HisLines.Own(folder); harness = harness.Hearing(() => HisLines.Heard(window)); }
        var (inCode, outCode) = (Console.InputEncoding, Console.OutputEncoding);
        try
        {
            Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var screen = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            using var keys = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            screen.WriteLine($"nst agent in {folder}: session {record.Id}; type a message and press Enter.");
            // A resumed session shows its earlier lines here; its engine goes on in the claude session of the same id, which holds them,
            // or, when claude holds none, gets them from nst's transcript with its first message.
            var all = record.Earlier();
            var earlier = all.TakeLast(EarlierMax).ToList();
            foreach (var (who, said) in earlier) screen.WriteLine($"{who}: {said}");
            // The session's own engine learns its role; workers it starts get the plain prompt.
            using var engine = new ClaudeEngine(agent, folder, Harness.SystemPrompt(role, Settings.Machine().TryGetValue("OwnerName", out var owner) && owner.Count == 1 ? owner[0] : null), record.Id,
                Carried(all, Settings.Positive("EarlierChars")));
            // Each line keeps the time it came in, the time he wrote it, so the engine gets it with his line.
            var lines = new BlockingCollection<(DateTime At, string Text)>();
            var reader = new Thread(() => { while (keys.ReadLine() is { } l) lines.Add((DateTime.Now, Typed(l))); lines.CompleteAdding(); }) { IsBackground = true };
            // A message is its first line and the lines pasted with it.
            (DateTime At, string Text) Joined((DateTime At, string Text) first)
            {
                var message = new StringBuilder(first.Text);
                while (lines.TryTake(out var more, PasteMs)) message.Append('\n').Append(more.Text);
                return (first.At, message.ToString().Trim());
            }
            // Messages taken during a turn that are not his wait here for turns of their own, since their answers go elsewhere.
            var later = new Queue<(DateTime At, string Text)>();
            // The producer hears his lines in the middle of a turn: each is recorded as taken and handed to the running turn.
            IReadOnlyList<Harness.OwnerLine> Arrived()
            {
                var his = new List<Harness.OwnerLine>();
                while (lines.TryTake(out var first))
                {
                    var (at, said) = Joined(first);
                    if (said.Length == 0) continue;
                    if (!FromOwner(said)) { later.Enqueue((at, said)); continue; }
                    record.Owner(said);
                    his.Add(new(at, said));
                }
                return his;
            }
            reader.Start();
            // A new session's engine opens holding what nst with no arguments prints, so it knows what nst is before it answers anyone;
            // the opening turn is nst's, not a task, so no turn check applies to it.
            if (earlier.Count == 0) Open(Configured(), engine, folder, record, screen);
            // An engine that ended cannot answer again, so the session ends with it, and the next nst up opens it anew.
            if (!engine.Alive) return 1;
            Report(screen, "idle");
            while (true)
            {
                (DateTime At, string Text) next;
                if (later.TryDequeue(out var held)) next = held;
                else if (lines.TryTake(out var first, Timeout.Infinite)) next = Joined(first);
                else break;
                var (at, text) = next;
                if (text.Length == 0) continue;
                Report(screen, "working");
                using var idle = new Finally(() => Report(screen, "idle"));
                record.Owner(text);
                try
                {
                    var answer = harness.Ask(engine, role == AgentPanes.ProducerTab ? Tell.Handed(text) : text, folder, step =>
                    {
                        if (step.Call is { } call && step.Text.Length == 0) screen.WriteLine($"> {call.Action} {string.Join(' ', call.Args)}");
                        else if (step.Call is { } done) { record.Tool(done, step.Text); screen.WriteLine(Shown(step.Text)); }
                    }, FromOwner(text) ? at : null, role == AgentPanes.ProducerTab ? Arrived : null);
                    record.Answer(answer);
                    // The producer's answers are read in chat: the chat window prints those to the owner's messages, and one to
                    // a line nst or a consumer sent goes there from here; its own tab keeps a short note of each.
                    if (role == AgentPanes.ProducerTab)
                    {
                        if (!FromOwner(text) && Chat(folder) is { } chat) chat.Write($"{AgentPanes.ProducerTab} [nst]:\n{answer}");
                        screen.WriteLine(Note(answer));
                    }
                    else screen.WriteLine(answer);
                }
                catch (InvalidOperationException e)
                {
                    record.Answer("nst: " + e.Message);
                    screen.WriteLine("nst: " + e.Message);
                    if (!engine.Alive) return 1;
                }
            }
            return 0;
        }
        finally { (Console.InputEncoding, Console.OutputEncoding) = (inCode, outCode); }
    }

    /// <summary>Opens a new session: the engine's first message carries what nst with no arguments prints, each step shows on
    /// screen and goes into the record, and the answer it gives is returned. harness comes with no turn check, as Configured gives it.</summary>
    public static string Open(Harness harness, IEngine engine, string folder, SessionRecord? record, TextWriter screen)
    {
        try
        {
            var answer = harness.Ask(engine, Harness.FirstAct(), folder, step =>
            {
                if (step.Call is { } call && step.Text.Length == 0) screen.WriteLine($"> {call.Action} {string.Join(' ', call.Args)}".TrimEnd());
                else if (step.Call is { } done) { record?.Tool(done, step.Text); screen.WriteLine(Shown(step.Text)); }
            });
            record?.Answer(answer);
            screen.WriteLine(answer);
            return answer;
        }
        catch (InvalidOperationException e)
        {
            screen.WriteLine("nst: " + e.Message);
            return "nst: " + e.Message;
        }
    }

    /// <summary>Whether a message the producer took is the owner's, from chat, and not a line nst or a consumer sent it: an nst line or a report path.</summary>
    public static bool FromOwner(string text) => !text.StartsWith("nst: ", StringComparison.Ordinal) && !Tell.Report(text);

    /// <summary>The note the producer's tab keeps of an answer that went to chat: its first line, cut short.</summary>
    public static string Note(string answer)
    {
        var first = answer.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return "(in chat) " + (first.Length > NoteChars ? first[..NoteChars] + " ..." : first);
    }

    /// <summary>How much of an answer's first line the producer's tab keeps.</summary>
    const int NoteChars = 100;

    /// <summary>The chat window of the agents' session folder belongs to, or null when it has none.</summary>
    static WindowLedger? Chat(string folder)
    {
        var window = WindowLedger.Folder(AgentPanes.SessionName(AgentPanes.Home(Settings.Machine(), folder)));
        return Directory.Exists(window) ? new WindowLedger(window) : null;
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

    /// <summary>The harness with the configured round cap, running nst actions as nst processes; a worker it starts runs
    /// AgentProgram, or SonnetProgram when it only researches, whatever engine the session itself runs.</summary>
    /// <remarks>Without AgentProgram it refuses with an InvalidOperationException; every caller has checked it first.</remarks>
    public static Harness Configured()
    {
        var machine = Settings.Machine();
        var (agent, sonnet) = (MachineSetup.Engine(machine, sonnet: false), MachineSetup.Engine(machine, sonnet: true));
        if (agent is null || sonnet is null) throw new InvalidOperationException($"nst needs AgentProgram in this machine's file ({Settings.Value("MachineFile")})");
        return new(Start(agent), Harness.RunNst, Settings.Positive("EngineMaxRounds")) { Researching = Start(sonnet) };
    }

    /// <summary>Starts engines of agent, each with nst's system prompt and no tool of its own.</summary>
    public static EngineStarter Start(IReadOnlyList<string> agent) => folder => new ClaudeEngine(agent, folder, Harness.SystemPrompt());

    /// <summary>The argument with which the asker says agent-ask judges: writes an order, picks the next act from several reports, or tidies rules or the wiki.</summary>
    public const string JudgeFlag = "--judge";

    [NstAction("agent-ask", "ask the agent one question in folder through nst's harness, the same tools a session gets, and print each tool call and the answer; it answers and leaves no output, so it runs SonnetProgram, unless judge is --judge, said when it judges: writing an order, picking the next act from several reports, or tidying rules or the wiki, which runs AgentProgram", 3)]
    public static int Ask(TextWriter output, string folder, string question, string judge = "")
    {
        if (judge.Length > 0 && judge != JudgeFlag) { output.WriteLine($"nst: judge is {JudgeFlag} when the question judges, or left out; not {judge}"); return 1; }
        var machine = Settings.Machine();
        if (MachineSetup.Engine(machine, sonnet: judge != JudgeFlag) is not { } agent) { output.WriteLine("nst needs AgentProgram in this machine's file"); return 1; }
        var place = Path.GetFullPath(folder);
        using var engine = Start(agent)(place);
        var answer = Configured().Ask(engine, question, place, step =>
        {
            if (step.Call is { } call && step.Text.Length > 0) output.WriteLine(Shown(step.Text));
            else if (step.Call is { } asked) output.WriteLine($"> {asked.Action} {string.Join(' ', asked.Args)}");
        });
        output.WriteLine(answer);
        return 0;
    }
}
