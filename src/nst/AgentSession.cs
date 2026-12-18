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
        // A session id given with no transcript yet is the one whoever opened this terminal chose, as Orca's consumer tabs do, so they
        // find the session by it; anything else that names no transcript starts a session of its own.
        Id = resumed || resume is not null && Guid.TryParse(resume, out _) ? resume! : Guid.NewGuid().ToString();
        System.IO.File.WriteAllText(Path.Combine(files.Sessions, $"{pid}.json"), new JsonObject { ["sessionId"] = Id, ["pid"] = pid, ["by"] = "nst agent" }.ToJsonString());
        transcript = Of(files, Id);
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        if (!resumed) TranscriptFile.Create(transcript);
        // A resumed transcript goes on from its last line, so its chain of lines stays whole.
        else
        {
            var records = Records(transcript, out var broken, out var first);
            last = records.Select(r => r["uuid"] is JsonValue u && u.TryGetValue<string>(out var s) ? s : null).LastOrDefault(u => u is not null);
            // A broken line, as a piece of a line two writers wrote over each other, is skipped and named once, so the session still
            // starts on its other lines instead of ending on the first byte of that piece.
            if (broken > 0)
                try { Console.Error.WriteLine($"nst: the transcript {transcript} holds {broken} line(s) that are not a JSON record, the first at line {first}; they are skipped"); }
                catch (IOException) { }
        }
    }

    /// <summary>The lines of the transcript file that are JSON objects, in order, with how many other lines that are not blank it holds
    /// and the number of the first of them, 0 when none.</summary>
    static List<JsonObject> Records(string file, out int broken, out int first)
    {
        var records = new List<JsonObject>();
        (broken, first) = (0, 0);
        var n = 0;
        foreach (var raw in TranscriptFile.Lines(file))
        {
            n++;
            if (string.IsNullOrWhiteSpace(raw)) continue;
            JsonNode? node;
            try { node = JsonNode.Parse(raw); }
            catch (System.Text.Json.JsonException) { node = null; }
            if (node is JsonObject o) records.Add(o);
            else if (broken++ == 0) first = n;
        }
        return records;
    }

    /// <summary>The transcript file of session id.</summary>
    public static string Of(AgentFiles files, string id) => Path.Combine(files.Transcripts, "nst", id + ".jsonl");

    /// <summary>The owner's messages and the answers in the transcript so far, in order, as (who, text): "owner" or "answer".</summary>
    public IReadOnlyList<(string Who, string Text)> Earlier()
    {
        var lines = new List<(string, string)>();
        foreach (var record in Records(transcript, out _, out _))
        {
            if (record["message"] is not JsonObject m) continue;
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
        // A line the transcript would not take waits here and goes in front of the next one, so the session never ends on a file
        // another process holds and its chain of lines stays whole.
        held.Append(line.ToJsonString()).Append('\n');
        try
        {
            TranscriptFile.Append(transcript, held.ToString());
            held.Clear();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { Console.Error.WriteLine($"nst: the transcript {transcript} took no line ({e.Message}); it is kept and written with the next one"); }
            catch (IOException) { }
        }
    }

    /// <summary>The lines not yet written to the transcript, as when another process held it through every try.</summary>
    readonly StringBuilder held = new();
}

/// <summary>An agent session nst runs in a pane: the owner's or the chat window's lines come in on the terminal, nst asks the engine and
/// runs its tool calls, and the answer prints here and goes into the session's transcript.</summary>
public static partial class AgentSession
{
    /// <summary>How long a line waits for the lines pasted with it, so a message of several lines goes to the engine as one.</summary>
    const int PasteMs = 300;

    [NstAction("agent", "run an agent session in this terminal: nst is the harness and the agent program its engine, with no tool but nst's; each message typed is one turn; role producer or consumer gives the session its role; role research is a consumer that only researches, run on SonnetProgram, while every other role runs AgentProgram; a consumer given resume, a session id, goes on with that session and its earlier lines; a producer given resume, a chat window folder kept in nst's shape, such as skim's reply_window, takes his lines from that window and replies into it, with wait, lines, say and the reply form all on that window, so it runs in any terminal, such as an Orca tab, without Herdr's chat tab, and opens a new session each time, since whoever starts it on that window, such as skim's switch, keeps its lifecycle", 3)]
    public static int Run(TextWriter output, string role = "", string resume = "")
    {
        // The producer's recall of one line runs here, in an nst process of its own, so the session's process never keeps its model.
        if (role == AgentRestart.RecallRole) return AgentRestart.Child(output, resume);
        // A producer given a window runs on it; resume names a session only for a consumer.
        string? window = null;
        if (role == AgentPanes.ProducerTab && resume.Length > 0)
        {
            window = Path.GetFullPath(Settings.Full(resume)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!Directory.Exists(Path.Combine(window, "msgs"))) { output.WriteLine($"{window} holds no chat window (no msgs folder)"); return 1; }
            resume = "";
        }
        var machine = Settings.Machine();
        // A research consumer is a consumer in all but its engine.
        var research = role is AgentPanes.ResearchRole or AgentPanes.ResearchWorkerRole;
        if (role == AgentPanes.ResearchRole) role = AgentPanes.ConsumerTab;
        // A worker the producer opened in a tab of its own runs as its in-process worker would, on SonnetProgram when it only researches.
        if (role == AgentPanes.ResearchWorkerRole) role = AgentPanes.WorkerRole;
        // Every process under this session, each action, the engine and any shell beneath it, knows its role, so a consumer's never
        // changes his decision list.
        OwnHand.Take(role);
        if (MachineSetup.Engine(machine, sonnet: research) is not { } agent)
        {
            output.WriteLine($"nst needs AgentProgram, the agent program and its arguments, in this machine's file ({Settings.Value("MachineFile")}).");
            return 1;
        }
        var folder = Environment.CurrentDirectory;
        var files = AgentFiles.Of(machine);
        // The producer is chat's main: each nst up brings back the same one, recorded beside the machine file. One given a window is
        // new each time, since whoever starts it on that window switches to a new one when it chooses to.
        var main = role == AgentPanes.ProducerTab && window is null
            ? Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, AgentPanes.SessionName(AgentPanes.Home(machine, folder)) + ".main.json")
            : null;
        // A session that restarted itself to give its memory back goes on here with the session its last process left in its note.
        var on = window ?? (resume.Length > 0 ? resume : folder);
        var restarted = main is null && !IsWorker(role) ? AgentRestart.Take(files, role, on) : null;
        // A consumer reopened for its order goes on with the session it had.
        var record = main is null ? new SessionRecord(files, Environment.ProcessId, restarted ?? (resume.Length > 0 ? resume : null)) : Main(main, files, Environment.ProcessId);
        // Every nst action the session runs is its own nst process, which reads and posts to the window it was given.
        if (window is not null) Environment.SetEnvironmentVariable(HisLines.WindowVariable, window);
        // In Orca the tab keeps its title, producer-main for the producer, whoever opened it, nst or skim's switch through producer-line.
        OrcaTitle.Keep(role == AgentPanes.ProducerTab ? OrcaTitle.ProducerMain : null);
        return Converse(agent, folder, record, role, window, OrcaSeat.Inbox(files, record.Id), on);
    }

    [NstAction("producer-line", "print, as its only line, the command line that starts nst agent producer on a chat window kept in nst's shape, such as skim's reply_window, so a program that opens a terminal for the producer, such as skim's switch in Orca, runs it by asking nst instead of keeping a copy: window is the chat window folder, a full path; folder, a full path, is the folder the line moves to first and the producer works in, the current folder when left out; shell is the shell that runs the line, powershell when left out, or pwsh, cmd, bash and the like", 3)]
    public static int ProducerLine(TextWriter output, string window, string folder = "", string shell = "powershell")
    {
        var given = Path.GetFullPath(Settings.Full(window)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(Path.Combine(given, "msgs"))) { output.WriteLine($"{given} holds no chat window (no msgs folder)"); return 1; }
        var place = folder.Length > 0 ? Path.GetFullPath(folder) : Environment.CurrentDirectory;
        if (!Directory.Exists(place)) { output.WriteLine($"{place} is not a folder"); return 1; }
        try { output.WriteLine(AgentPanes.Line(shell, AgentPanes.NstProgram("agent", AgentPanes.ProducerTab, given), place)); }
        catch (InvalidOperationException e) { output.WriteLine(e.Message); return 1; }
        return 0;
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
    static int Converse(IReadOnlyList<string> agent, string folder, SessionRecord record, string role, string? given = null, string? inbox = null, string? on = null)
    {
        var harness = Configured();
        // The producer's engine gets, with each line of the owner's, the wiki's theory sections the line touches first, then the
        // episodes that line and its last answer recall. Each runs in an nst process of its own, so the model, the episodes and the
        // index it loads go back to the system when it ends instead of staying in this session's process for hours.
        if (role == AgentPanes.ProducerTab)
            harness = harness.Remembering((line, act) => FromOwner(line) ? AgentRestart.Recall("handed", line, act) : "",
                line => FromOwner(line) ? AgentRestart.Recall("grounds", line) : "", Recall.DecisionList());
        // and the first pass of an episode for that line, so keeping one is a single remember call with only what needs judgment.
        if (role == AgentPanes.ProducerTab) harness = harness.Drafting((line, act, at) => AgentRestart.Recall("draft", line, act, at));
        // and, first of all, his ticks in the decision list that changed since its last turn, read by nst from the file itself.
        if (role == AgentPanes.ProducerTab) harness = harness.Watching(() => Decide.Ticks(Recall.DecisionList()));
        // and, at the top of every round's results, each line of his in its chat window that no answer has named yet.
        if (role == AgentPanes.ProducerTab) { var window = given ?? HisLines.Own(folder); harness = harness.Hearing(() => HisLines.Heard(window)); }
        // A consumer takes the message after its opening as the work to do now: a turn on it that called no tool goes back to it once
        // or twice, so it never answers its task with a readiness line and stops.
        if (role is AgentPanes.ConsumerTab or AgentPanes.ConsumerMainRole) harness = harness.Checked(ConsumerTurn);
        var (inCode, outCode) = (Console.InputEncoding, Console.OutputEncoding);
        try
        {
            Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var screen = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            using var keys = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            screen.WriteLine($"nst agent in {folder}: session {record.Id}; type a message and press Enter.");
            if (given is not null) screen.WriteLine($"It takes his lines from the chat window {given} and replies there.");
            // A resumed session shows its earlier lines here; its engine goes on in the claude session of the same id, which holds them,
            // or, when claude holds none, gets them from nst's transcript with its first message.
            var all = record.Earlier();
            var earlier = all.TakeLast(EarlierMax).ToList();
            foreach (var (who, said) in earlier) screen.WriteLine($"{who}: {said}");
            // The session's own engine learns its role; workers it starts get the plain prompt.
            using var engine = new ClaudeEngine(agent, folder, Harness.SystemPrompt(role, Settings.Machine().TryGetValue("OwnerName", out var owner) && owner.Count == 1 ? owner[0] : null), record.Id,
                Carried(all, Settings.Positive("EarlierChars")));
            // Each line keeps the time it came in, the time he wrote it, so the engine gets it with his line.
            // A line of his from the window given keeps that message's id, Re, so the answer to it is posted as its reply.
            var lines = new BlockingCollection<(DateTime At, string Text, string? Re)>();
            // Once the session decided to restart, no line comes into this process any more: a line of the window's stays unanswered
            // there and is read again by the next process, and any other, a tell, a worker's answer or a line typed here, goes into the
            // session's inbox, which the next process takes, so a restart loses no line.
            var gate = new object();
            var stopping = false;
            void Put((DateTime At, string Text, string? Re) item)
            {
                lock (gate)
                {
                    if (!stopping) { lines.Add(item); return; }
                    if (item.Re is null && inbox is not null) OrcaSeat.Drop(inbox, item.Text);
                }
            }
            // With a window, the terminal's input may end while the window goes on, so only a session without one ends with it.
            // A line of his typed here has each file it names outside nst's places copied where every session can read it.
            var reader = new Thread(() =>
            {
                while (keys.ReadLine() is { } l) { var typed = Typed(l); Put((DateTime.Now, FromOwner(typed) ? Attachments.Brought(typed, DateTime.Now) : typed, null)); }
                if (given is null) lines.CompleteAdding();
            }) { IsBackground = true };
            // A window's line taken while a typed message's pasted lines were looked for waits here for the next take: the next turn,
            // or the running producer turn's next round.
            var later = new Queue<(DateTime At, string Text, string? Re)>();
            // A message is its first line and the lines pasted with it; a window's message is whole as it came, and one taken while
            // the pasted lines were looked for waits for its own turn.
            (DateTime At, string Text, string? Re) Joined((DateTime At, string Text, string? Re) first)
            {
                if (first.Re is not null) return (first.At, first.Text.Trim(), first.Re);
                var message = new StringBuilder(Kept(first.Text) ?? "");
                while (lines.TryTake(out var more, PasteMs))
                {
                    if (more.Re is not null) { later.Enqueue(more); break; }
                    if (Kept(more.Text) is { } piece) message.Append('\n').Append(piece);
                }
                return (first.At, message.ToString().Trim(), null);
            }
            // A consumer main is never handed the line of an order the journal holds cancelled or done, read just before it is handed:
            // each order line a turn takes is looked at alone, so one taken together with another order's line is skipped too. The skip
            // shows in its tab and goes into the session's order log, and null is returned in its place; any other line, a cancel notice
            // too, is returned as it came.
            string? Kept(string piece)
            {
                if (role != AgentPanes.ConsumerMainRole || Skip(folder, piece) is not { } skip) return piece;
                screen.WriteLine(skip);
                return null;
            }
            // The window's lines of his that wait in lines or are being worked on, so the window is never read into them twice.
            var pending = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
            // The window's lines handed to the running turn, which go back to the window's reading when it ends without their reply.
            var handed = new List<string>();
            // The producer hears in the middle of a turn every line that came, his and any other, a skim or consumer main's tell, a
            // worker's answer or an nst: line: each is recorded once as taken and handed to the running turn, so none waits for the turn
            // to end. A line held in later goes first, and a window line whose reply was posted meanwhile ends here, as between turns.
            IEnumerable<(DateTime At, string Text, string? Re)> Came()
            {
                while (true)
                {
                    (DateTime At, string Text, string? Re) one;
                    if (later.TryDequeue(out var held)) one = held;
                    else if (lines.TryTake(out var first)) one = Joined(first);
                    else yield break;
                    if (one.Re is not null && given is not null && !Unanswered(given, one.Re)) { pending.TryRemove(one.Re, out _); continue; }
                    yield return one;
                }
            }
            IReadOnlyList<Harness.OwnerLine> Arrived() => MidTurn(Came(), handed, record.Owner);
            reader.Start();
            // Text handed to this session whole, as an Orca tab's agent is handed its task, comes in as one message, line ends kept.
            if (inbox is not null)
                new Thread(() =>
                {
                    while (true)
                    {
                        // The inbox is read only while the session takes lines, so a line left there for the next process stays there.
                        try { lock (gate) if (!stopping) foreach (var text in OrcaSeat.Take(inbox)) lines.Add((DateTime.Now, text, null)); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        Thread.Sleep(WindowPollMs);
                    }
                }) { IsBackground = true, Name = "session inbox" }.Start();
            // A producer on a window in an Orca tab is the whole session there, as skim's producer was: it hands its orders to consumer
            // tabs in Orca, opens each worker in a tab of its own, and hears a consumer's tell through the session's inbox.
            if (role == AgentPanes.ProducerTab && given is not null && Environment.GetEnvironmentVariable(OrcaSeat.HandleVariable) is { Length: > 0 } handle
                && InOrca(folder, handle, given, line => Put((DateTime.Now, line, null)), screen) is { } hire)
                harness = harness.Hiring(hire);
            // A repository's consumer main in Orca opens each of its consumer workers in a worktree tab of its own and goes on at once; a
            // worker's answer comes to it as a line. So does a plain consumer whose folder is a repository's own checkout, not a
            // worktree, so a worker never runs in his checkout.
            else if ((role == AgentPanes.ConsumerMainRole || role == AgentPanes.ConsumerTab && OwnCheckout(folder)) && OrcaSeat.InOrca)
                harness = harness.Hiring(ConsumerWorkers(folder, record.Id, line => Put((DateTime.Now, line, null)),
                    role == AgentPanes.ConsumerMainRole ? null : $"consumer-{record.Id[..Math.Min(8, record.Id.Length)]}"));
            // A producer given a window takes from it each line of his no reply has answered, oldest first, as a message of its own.
            if (given is not null)
                new Thread(() =>
                {
                    while (true)
                    {
                        try
                        {
                            foreach (var h in HisLines.Open(given, DateTime.Now))
                                if (pending.TryAdd(h.Id, true)) Put((h.At, h.Text, h.Id));
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
                        Thread.Sleep(WindowPollMs);
                    }
                }) { IsBackground = true }.Start();
            // A new session's engine opens holding what nst with no arguments prints, so it knows what nst is before it answers anyone;
            // the opening turn is nst's, not a task, so no turn check applies to it.
            if (earlier.Count == 0 && !IsWorker(role)) Open(Configured(), engine, folder, record, screen, role);
            // An engine that ended cannot answer again, so the session ends with it, and the next nst up opens it anew.
            if (!engine.Alive) return 1;
            Report(screen, "idle");
            var turns = 0;
            while (true)
            {
                // Between turns, a session whose process grew past AgentRestartMB ends to start again on the same session, when no line
                // waits for it here; a worker does not, since its process ending is how nst knows its answer came.
                if (turns > 0 && !IsWorker(role) && AgentRestart.Over(out var mb, out var cap))
                {
                    lock (gate) stopping = lines.Count == 0 && later.Count == 0;
                    if (stopping)
                    {
                        var why = $"its process held {mb} MB of private memory after {turns} turns, over AgentRestartMB {cap} MB";
                        AgentRestart.Leave(AgentFiles.Of(Settings.Machine()), role, on ?? folder, record.Id, why);
                        screen.WriteLine($"nst: this session {record.Id} restarts on a new process to give its memory back: {why}. Its lines, its inbox and its orders go on there.");
                        return AgentRestart.RestartCode;
                    }
                }
                (DateTime At, string Text, string? Re) next;
                // Every line a turn takes goes through Kept, a held one as each line Joined puts together, so a cancelled or done
                // order's line is skipped wherever it stands in the turn, and a turn left with no line is not started.
                if (later.TryDequeue(out var held)) next = held.Re is null ? (held.At, (Kept(held.Text) ?? "").Trim(), null) : held;
                else if (lines.TryTake(out var first, Timeout.Infinite)) next = Joined(first);
                else break;
                var (at, text, re) = next;
                // A line of the window's ends here when its reply was posted while it waited, as by a say in an earlier turn.
                if (re is not null && given is not null && !Unanswered(given, re)) { pending.TryRemove(re, out _); continue; }
                if (text.Length == 0) continue;
                turns++;
                Report(screen, "working");
                // The window's lines this turn took go back to its reading when the turn ends, so one left without its reply comes again.
                using var release = new Finally(() =>
                {
                    if (re is not null) pending.TryRemove(re, out _);
                    foreach (var id in handed) pending.TryRemove(id, out _);
                    handed.Clear();
                });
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
                    // The producer's end-of-turn text goes to his window only as the reply to a line of his the turn took that no reply
                    // has answered yet, as by a say in this turn or an earlier one: the line that opened the turn, else the newest one
                    // he wrote while it ran. A turn opened by a line nst or a consumer sent, a sweep note, a tell's result path, a
                    // web-ask answer path or a worker's answer, with no such line of his, posts nothing he sees: its text stays in this
                    // tab and the transcript, since what is for him goes by say.
                    if (role == AgentPanes.ProducerTab && given is not null)
                    {
                        screen.WriteLine(EndOfTurn(given, re, handed, answer) ? Note(answer) : answer);
                    }
                    // Without a window, the chat tab prints the answers to his own messages; an answer to any other line stays here.
                    else screen.WriteLine(answer);
                }
                catch (InvalidOperationException e)
                {
                    record.Answer("nst: " + e.Message);
                    screen.WriteLine("nst: " + e.Message);
                    // An engine that ended leaves the line unanswered for the next session; a line of the window's whose turn failed
                    // otherwise gets why as its reply, so he sees it and it is not taken again and again.
                    if (!engine.Alive) return 1;
                    if (re is not null && given is not null) Replied(given, re, "nst: " + e.Message);
                }
            }
            return 0;
        }
        finally { (Console.InputEncoding, Console.OutputEncoding) = (inCode, outCode); }
    }

    /// <summary>Opens a new session: the engine's first message carries what nst with no arguments prints, each step shows on
    /// screen and goes into the record, and the answer it gives is returned. harness comes with no turn check, as Configured gives it.</summary>
    public static string Open(Harness harness, IEngine engine, string folder, SessionRecord? record, TextWriter screen, string role = "")
    {
        try
        {
            var answer = harness.Ask(engine, Harness.FirstAct(role), folder, step =>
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

    /// <summary>The line written instead of handing a consumer main in folder text, when text is the line of an order the agents'
    /// session's journal holds cancelled or done, after writing it into that session's order log; null for any other text.</summary>
    static string? Skip(string folder, string text)
    {
        try
        {
            var session = AgentPanes.SessionName(AgentPanes.Home(Settings.Machine(), folder));
            if (OrcaChain.Skipped(text, new OrderJournal(OrderJournal.Of(session))) is not { } skip) return null;
            try { new OrderLog(OrderLog.Of(session)).Write(skip + "\n"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return skip;
        }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>How often a producer given a window looks in it for lines of his.</summary>
    const int WindowPollMs = 500;

    /// <summary>Whether the line of his with id id in window still waits for its reply.</summary>
    static bool Unanswered(string window, string id)
    {
        try { return HisLines.Open(window, DateTime.Now).Any(h => h.Id == id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return true; }
    }

    /// <summary>Posts answer in window as the producer's reply to the line of his with id id, unless a reply to it is there already,
    /// as when the turn posted one with say.</summary>
    public static void Replied(string window, string id, string answer)
    {
        if (answer.Trim().Length == 0 || !Unanswered(window, id)) return;
        new WindowLedger(window).Post("out", HisLines.Producer, answer.ReplaceLineEndings("\n").Trim('\n'), id);
    }

    /// <summary>The id of the line of his in window a turn's end-of-turn text answers: the line that opened the turn, re, while no
    /// reply answers it, else the newest of the lines handed to the turn while it ran that no reply answers; null when every line of
    /// his the turn took is answered, as by say, or the turn took none, as one opened by an nst line, so the text is posted nowhere he sees.</summary>
    public static string? ReplyTo(string window, string? re, IReadOnlyList<string> handed)
    {
        if (re is not null && Unanswered(window, re)) return re;
        for (var i = handed.Count - 1; i >= 0; i--)
            if (handed[i] != re && Unanswered(window, handed[i])) return handed[i];
        return null;
    }

    /// <summary>Posts a producer turn's end-of-turn text answer in window as the reply to the line of his ReplyTo names, and says
    /// whether it posted it; with no such line nothing is posted, and the text stays in the tab and the transcript.</summary>
    public static bool EndOfTurn(string window, string? re, IReadOnlyList<string> handed, string answer)
    {
        if (answer.Trim().Length == 0 || ReplyTo(window, re, handed) is not { } to) return false;
        Replied(window, to, answer);
        return true;
    }

    /// <summary>Whether role is a producer's worker in a tab of its own.</summary>
    static bool IsWorker(string role) => role == AgentPanes.WorkerRole;

    /// <summary>What a consumer's turn that called no tool is sent back with: the message is the work to do now; null lets any other turn end.</summary>
    /// <remarks>A message of a worktree sweep's notes alone hands no work, so a turn on it may end with no tool (order 247).</remarks>
    public static string? ConsumerTurn(IReadOnlyList<ToolCall> calls, string reply, string message) =>
        calls.Count > 0 || OrcaWorkerRecords.OnlySweepNotes(message) ? null
            : "nst: the message you answered is the work handed to you to do now, not a readiness check, and you called no tool on it. Start it at once with your tools and carry it to its end: when it is done, write the result document and send its full path to the producer with tell.";

    /// <summary>Sets up the producer on window in the Orca terminal handle as the agents' session of folder: it takes the session's
    /// seat, takes each line its inbox gets into take, and runs the handoff over Orca's consumer tabs; returns how it opens a worker in
    /// a tab of its own, or null, after saying why, when Herdr's chat tab already runs that session's handoff.</summary>
    static Func<string, string, bool, string>? InOrca(string folder, string handle, string window, Action<string> take, TextWriter screen)
    {
        var machine = Settings.Machine();
        var session = AgentPanes.SessionName(AgentPanes.Home(machine, folder));
        try
        {
            // Two handoffs on one journal would hand an order twice.
            if (Herdr.Pinned().Running(session) && Herdr.Pinned().Tabs(session).Any(t => t.Label == AgentPanes.ChatTab))
            {
                screen.WriteLine($"nst: Herdr's chat tab runs the handoff of {session}, so this producer hands no order to Orca tabs");
                return null;
            }
        }
        // No Herdr, or none it can reach, runs no chat tab.
        catch (Exception) { }
        OrcaSeat.Take(session, handle, window);
        var orca = OrcaCli.Of(machine);
        var files = AgentFiles.Of(machine);
        var startMs = Settings.Positive("HerdrTimeoutMs");
        // Each order goes to its repository's consumer main; a consumer main's tell of an order's result document marks that order done
        // as the line reaches the producer.
        var mains = new OrcaTabs(orca, session, OrcaTabs.Program(machine), files, startMs);
        // A worker whose main's process ended while it worked, and a consumer worker's tab no record names, are cleared on the chain's steps.
        var chain = new OrcaChain(orca, mains, new OrderJournal(OrderJournal.Of(session)), take,
            Settings.Positive("OrderHandTries"), () => OrcaWorkerRecords.FromProducer(orca, files, session, mains, take), session);
        new Thread(() =>
        {
            while (true)
            {
                try
                {
                    foreach (var line in OrcaSeat.Taken(session))
                    {
                        try { chain.Heard(line); }
                        catch (InvalidOperationException e) { screen.WriteLine("nst: " + e.Message); }
                        take(line);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                Thread.Sleep(WindowPollMs);
            }
        }) { IsBackground = true, Name = "inbox" }.Start();
        chain.Start();
        screen.WriteLine($"It hands each order to its repository's consumer main in Orca and opens each worker in an Orca tab of its own; session {session}.");
        // The worker tabs keep a tab file of their own, so the chain's thread and a worker's never write over each other's.
        var workers = new OrcaTabs(orca, session + "-workers", OrcaTabs.Program(machine), files, startMs);
        return (place, task, research) => OrcaWorkers.Producers(orca, workers, place, task, research, Settings.Positive("OrderResultMs"), take, session);
    }

    /// <summary>How a consumer main in Orca opens a worker: a worktree tab of its own under the main, its tabs kept in a file of that
    /// main's session id alone; the answer goes to deliver.</summary>
    static Func<string, string, bool, string> ConsumerWorkers(string folder, string id, Action<string> deliver, string? own = null)
    {
        var machine = Settings.Machine();
        var session = AgentPanes.SessionName(AgentPanes.Home(machine, folder));
        var orca = OrcaCli.Of(machine);
        var files = AgentFiles.Of(machine);
        var workers = new OrcaTabs(orca, $"{session}-{id}-workers", OrcaTabs.Program(machine), files, Settings.Positive("HerdrTimeoutMs"));
        // A plain consumer's workers are its own, never its repository's main's, so neither sweeps the other's.
        var parent = own ?? OrcaChain.MainLabel(OrcaPlaces.Checkout(folder) ?? folder);
        // The workers an earlier process of this main hired and left with their lines undelivered come to this one once their agents end.
        new Thread(() =>
        {
            try { OrcaWorkerRecords.Sweep(orca, files, session, p => p == parent, p => p == parent ? deliver : null); }
            catch (Exception) { }
        }) { IsBackground = true, Name = "worker records" }.Start();
        // A consumer main sweeps the finished worker worktrees every SweepMs as the producer does, on a thread of its own so no turn waits
        // on it, so an ended order's worker worktree leaves Orca's list though no producer runs or the producer is an older nst; its notes
        // come to it as the producer's come to the producer, a kept worktree's once, and the sweep lock keeps two sweeps from running at once.
        if (own is null)
            new Thread(() =>
            {
                string? said = null;
                while (true)
                {
                    try
                    {
                        // Only the notes of worktrees whose worker this main hired come to it, whichever process's sweep found them.
                        foreach (var note in OrcaWorkerRecords.Finished(orca, files, session, mine: p => p == parent)) deliver(note);
                        said = null;
                    }
                    catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                    {
                        if (e.Message != said) deliver("nst: this consumer main's worktree sweep failed: " + ChatWindow.Line(e.Message));
                        said = e.Message;
                    }
                    Thread.Sleep(OrcaWorkerRecords.SweepMs);
                }
            }) { IsBackground = true, Name = "worktree sweep" }.Start();
        // The worker belongs to the order its worker call names, the first line of its task, when that order is handed to this main,
        // and to none otherwise, so that order's cancel or end ends the worker too and no other order's does.
        return (place, task, research) => OrcaWorkers.Consumers(orca, workers, place, task, research, Settings.Positive("OrderResultMs"), deliver, session, parent,
            WorkerOrder.Of(session, parent, task));
    }

    /// <summary>Whether folder is a repository's own checkout and not a worktree of it: its root's .git is a folder.</summary>
    static bool OwnCheckout(string folder) =>
        OrcaPlaces.Checkout(folder) is { } main && OrcaPlaces.Same(main, folder) && Directory.Exists(Path.Combine(main, ".git"));

    /// <summary>The lines a producer's running turn is handed from came, in the order they came: each line of his as he wrote it, and
    /// each other line, a tell's result path, a consumer main's or a worker's nst: line, as the turn would be opened with it, a result
    /// path with its document read from disk; none is put off to a turn of its own. Each is given to record once, and a window line's
    /// id goes into handed, so its reply is looked for when the turn ends; an empty line is dropped.</summary>
    public static IReadOnlyList<Harness.OwnerLine> MidTurn(IEnumerable<(DateTime At, string Text, string? Re)> came, List<string> handed, Action<string> record)
    {
        var taken = new List<Harness.OwnerLine>();
        foreach (var (at, said, re) in came)
        {
            if (said.Length == 0) continue;
            if (re is not null) handed.Add(re);
            record(said);
            taken.Add(FromOwner(said) ? new(at, said) : new(at, Tell.Handed(said), His: false));
        }
        return taken;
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
        // The agent asked answers as a worker does, so its actions change his decision list no more than a worker's.
        OwnHand.Acting.Value = AgentPanes.WorkerRole;
        var answer = Configured().Ask(engine, question, place, step =>
        {
            if (step.Call is { } call && step.Text.Length > 0) output.WriteLine(Shown(step.Text));
            else if (step.Call is { } asked) output.WriteLine($"> {asked.Action} {string.Join(' ', asked.Args)}");
        });
        output.WriteLine(answer);
        return 0;
    }
}
