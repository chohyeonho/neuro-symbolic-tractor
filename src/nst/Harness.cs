using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>One tool call the model asked for: an nst action, run, which runs one allowed shape of git, gh or dotnet, or worker,
/// which hands a task to a worker; its arguments; and, for write, the text that goes on standard input.</summary>
public sealed record ToolCall(string Action, IReadOnlyList<string> Args, string? Input);

/// <summary>What one turn of the loop did: each tool call and its result, then the model's answer.</summary>
public sealed record Step(ToolCall? Call, string Text);

/// <summary>nst as the harness: it owns the loop and the only tools. The model asks for a tool by a line of the form
/// TOOL {"action":..., "args":[...]}; nst runs it and sends back RESULT lines; a reply with no TOOL line is the answer.</summary>
/// <remarks>The engine has no tool of its own, so grep, cat, sed or a shell do not exist for the model: it finds, reads and changes
/// files through nst's actions, and a worker is another engine nst starts with these same tools and no others.</remarks>
public sealed partial class Harness(EngineStarter start, Func<ToolCall, string, (int Code, string Text)> runAction, Guard guard, int maxRounds, int workerDepth = 1)
{
    /// <summary>The line a tool call starts with.</summary>
    public const string ToolLead = "TOOL ";

    /// <summary>The programs the run tool reaches, each only in the shapes the guard's allowlist names.</summary>
    public static readonly string[] Programs = ["git", "gh", "dotnet"];

    /// <summary>The actions that run or set up the harness itself, so no model calls them: the session, its panes and its installs.</summary>
    public static readonly string[] HarnessOnly = ["up", "chat", "consumer", "agent", "agent-ask", "install", "herdr-install", "herdr-session", "model-install", "commit-hook"];

    /// <summary>Names a model may reach for out of habit, each with the nst tool that does the job.</summary>
    static readonly Dictionary<string, string> Instead = new(StringComparer.OrdinalIgnoreCase)
    {
        ["grep"] = "search", ["rg"] = "search", ["findstr"] = "search", ["Select-String"] = "search", ["Grep"] = "search", ["Glob"] = "search", ["find"] = "search",
        ["cat"] = "read", ["type"] = "read", ["head"] = "read", ["tail"] = "read", ["Get-Content"] = "read", ["Read"] = "read", ["less"] = "read",
        ["sed"] = "edit", ["awk"] = "edit", ["Edit"] = "edit", ["Write"] = "write", ["Set-Content"] = "write", ["mv"] = "move",
        ["Bash"] = "run", ["PowerShell"] = "run", ["sh"] = "run", ["cmd"] = "run", ["Agent"] = "worker", ["Task"] = "worker",
    };

    /// <summary>The names of the nst actions a model may call: every action but those that run the harness itself.</summary>
    public static IReadOnlyList<string> ActionNames() => [.. Tools().Select(t => t.Name)];

    /// <summary>Each action a model may call, with its parameters as usage writes them and its help, from the action model.</summary>
    static IEnumerable<(string Name, string Usage)> Tools() =>
        JsonNode.Parse(Actions.Model)!.AsArray().Select(a => (Name: (string)a!["name"]!, Action: a!))
            .Where(t => !HarnessOnly.Contains(t.Name))
            .Select(t => (t.Name, string.Join(' ', t.Action["parameters"]!.AsArray().Select(p => (bool)p!["optional"]! ? $"[{(string)p["name"]!}]" : $"<{(string)p["name"]!}>").Prepend(t.Name)) + "  " + (string)t.Action["help"]!));

    /// <summary>The system prompt every engine nst starts gets: the protocol and the tools, the same for the main session and its workers;
    /// a producer or a consumer session gets its role first, the producer with what nst is and its first principle lines.</summary>
    public static string SystemPrompt(string role = "", string? owner = null)
    {
        var text = new StringBuilder();
        // The owner's global line comes first, read word for word from his own file at start, so that file stays its only home.
        if (Global(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) is { Length: > 0 } global) text.AppendLine(global).AppendLine();
        if (role == AgentPanes.ProducerTab)
        {
            text.AppendLine("You are the NST producer main of this agents' session. The owner writes to you in the chat window, and your answer is shown to him there; answer him as the producer, never as a general helper.");
            if (owner is { Length: > 0 }) text.AppendLine($"Call the owner {owner}, the form of address the machine file gives, and no other title.");
            text.AppendLine("You hand work to consumer agents with order, look an order up yourself with order-status before you answer about it, and hear a consumer's finished work as one line in your input: the full path of its result document, which you read and then tell the owner about in your own words.");
            text.AppendLine("You decide producer matters yourself, such as adding a git shape to Allow.git or ordering a failed order again, do it, and tell the owner afterwards what you did; never call it the producer's call and ask him to choose, and never stop to wait for him on it.");
            text.AppendLine("An order whose consumer ends without a result document is sent back to it by nst, and you hear of that and of every failure as an nst: order line in your input; look at what a consumer did with consumer-tab rather than asking the owner to look, order the work again with the result document required when it failed, and tell the owner in chat what you did.");
            text.AppendLine("nst up never hands out by itself an order left from an earlier session; list those with orders-left, then hand each again with order-again or end it with order-cancel and its reason yourself, and tell the owner what you did.");
            text.AppendLine("When the owner asks for a consumer whose tab closed, open it again with consumer-reopen and its order id, which resumes that consumer in its folder under its label with its earlier lines, an order of an earlier session too, which consumer-reopen and order-status find by themselves and name. When this session holds the same order id, give the earlier session's name as the second argument, as in consumer-reopen 3 nst-2dcc83ffbe42: order-status then reads that session's order, consumer-reopen opens it under the label its reply prints as tab, and consumer-tab with the same two arguments reads that tab; never tell him there is no way.");
            text.AppendLine("You start holding only this prompt; when the owner names a word, a project or a fact, look it up then yourself, with search and read, in the word dictionary first, reading only the lines you need; never ask him for a path or a fact you can find. In Korean call a consumer \"\uC18C\uBE44\", and write plain text with no markdown marks such as **.");
            foreach (var line in Actions.About) text.AppendLine(line);
            text.AppendLine("The principles you work by:");
            foreach (var line in PrincipleLines.Shown(Actions.Principles)) text.AppendLine(line);
            text.AppendLine();
        }
        else if (role == AgentPanes.ConsumerTab)
        {
            text.AppendLine("You are a consumer agent of this agents' session: you do the one task the producer handed you, in your folder.");
            text.AppendLine("When the task is done, write your result to a result document, send its full path and nothing else to the producer with tell, and end with a short note for your own memory, written to no one.");
            text.AppendLine();
        }
        text.AppendLine("You are an agent inside nst, a harness.");
        text.AppendLine("You act only through nst's tools. To call one, write a line of the form");
        text.AppendLine("TOOL {\"action\":\"<name>\",\"args\":[\"<arg>\", ...]}");
        text.AppendLine("You may write several TOOL lines in one reply; nst runs them in order and answers with one RESULT block per call.");
        text.AppendLine("A reply with no TOOL line is your answer to the person and ends the turn.");
        text.AppendLine("For write, put the file's whole text in \"input\": TOOL {\"action\":\"write\",\"args\":[\"<file>\"],\"input\":\"<text>\"}.");
        text.AppendLine();
        text.AppendLine("Tools (nst actions; args in this order, optional ones may be left out):");
        foreach (var (_, usage) in Tools()) text.AppendLine("- " + usage);
        text.AppendLine($"- {Bare}  nst with no arguments: what nst is and the principles it works by; a new session opens already holding its output");
        text.AppendLine("- run <program> <arg>...  run git, gh or dotnet in one of the shapes nst allows");
        text.AppendLine($"- {Look} <file>  see a picture (PNG, JPEG, GIF or WebP), given its full path: it comes to you with the results; when a message names a picture file, look at it before you answer about it");
        text.AppendLine("- worker <folder> <task>  hand a task to a worker: another agent with these same tools, in folder; its answer comes back as the result. Several worker lines in one reply run in parallel.");
        text.AppendLine();
        text.AppendLine("Paths: give full paths. Search before you read, read before you edit.");
        return text.ToString();
    }

    /// <summary>The owner's global instructions for every engine session, the text of home's .claude/CLAUDE.md read word for word; empty when there is none.</summary>
    public static string Global(string home)
    {
        var file = Path.Combine(home, ".claude", "CLAUDE.md");
        return File.Exists(file) ? File.ReadAllText(file).Trim() : "";
    }

    /// <summary>The tool that runs nst with no arguments.</summary>
    public const string Bare = "nst";

    /// <summary>The message nst opens a new session with: it carries what nst with no arguments prints, so the engine holds what nst
    /// is and the principles it works by from its first message, with no call to fetch them.</summary>
    public static string FirstAct() =>
        "nst opened this session. This is what nst with no arguments prints; you hold it from here, so you need not run it:\n" + BareOutput() + "\nAnswer in one short line that you are ready.";

    /// <summary>What nst with no arguments prints, read from the actions that own that text, as one block with \n line ends.</summary>
    static string BareOutput()
    {
        var output = new StringWriter();
        if (Actions.Run([], output) != 0) throw new InvalidOperationException("nst with no arguments failed, so the session opens without it: " + output.ToString().Trim());
        return output.ToString().ReplaceLineEndings("\n").TrimEnd();
    }

    /// <summary>The tool that hands the model a picture to see.</summary>
    public const string Look = "look";

    /// <summary>The places a picture may be looked at in: the work roots and the current folder, as for read.</summary>
    public Func<IReadOnlyList<string>> PicturePlaces { get; init; } = FileActions.Places;

    /// <summary>The pictures looked at in this round, which go to the engine with the round's results.</summary>
    readonly List<Picture> looked = [];

    IReadOnlyList<Picture> Seen()
    {
        lock (looked)
        {
            var seen = looked.ToList();
            looked.Clear();
            return seen;
        }
    }

    (int Code, string Text) Looked(ToolCall call)
    {
        if (call.Args.Count != 1) return (1, $"{Look} takes one arg: the picture file's full path");
        var (code, text, picture) = Picture(call.Args[0], PicturePlaces(), Settings.Positive("PictureMaxBytes"));
        if (picture is not null) lock (looked) looked.Add(picture);
        return (code, text);
    }

    /// <summary>The picture in file, a PNG, JPEG, GIF or WebP of at most max bytes in one of places, with the line its RESULT says;
    /// any other file is refused, naming why, with no picture.</summary>
    public static (int Code, string Text, Picture? Picture) Picture(string file, IReadOnlyList<string> places, int max)
    {
        string full;
        try { full = FileActions.Place(places, file); }
        catch (InvalidOperationException e) { return (1, e.Message, null); }
        if (!File.Exists(full)) return (1, $"{full} is no file", null);
        var length = new FileInfo(full).Length;
        if (length > max) return (1, $"{full} is {length} bytes, more than the {max} a picture may be", null);
        var bytes = File.ReadAllBytes(full);
        return Image.MediaType(bytes) is { } type
            ? (0, $"{full}: {type}, {bytes.Length} bytes; the picture comes with this message", new Picture(type, bytes))
            : (1, $"{full} is no PNG, JPEG, GIF or WebP picture", null);
    }

    /// <summary>This harness with check as its turn check in place of its own.</summary>
    public Harness Checked(Func<IReadOnlyList<ToolCall>, string, string, string?>? check) => new(start, runAction, guard, maxRounds, workerDepth) { TurnCheck = check };

    /// <summary>This harness, with its turn check, handing the engine before each line what grounds gives, then what recalled gives;
    /// decisions is the full path of the list where the owner ticks an option to decide, which the weighing line names.</summary>
    public Harness Remembering(Func<string, string, string> recalled, Func<string, string>? grounds = null, string decisions = "") =>
        new(start, runAction, guard, maxRounds, workerDepth) { TurnCheck = TurnCheck, Recalled = recalled, Grounds = grounds, Decisions = decisions };

    /// <summary>Checks a turn about to end, given the calls in it that passed, its last reply, and the message that began it:
    /// a line saying why refuses the end, and null lets it end.</summary>
    public Func<IReadOnlyList<ToolCall>, string, string, string?>? TurnCheck { get; init; }

    /// <summary>What nst hands the engine before a line that begins a turn, under the ground, given that line and the session's last
    /// act, such as the episodes the line recalls; empty hands nothing. The engine gets it with the line, so no model chooses to look.</summary>
    public Func<string, string, string>? Recalled { get; init; }

    /// <summary>What nst hands the engine first, above the recalled text, given the line that begins a turn: the ground the line is
    /// weighed by, such as the theory it touches, which seldom goes stale while a remembered means does; empty hands nothing. When it
    /// gives text, Weighing follows it at once.</summary>
    public Func<string, string>? Grounds { get; init; }

    /// <summary>The full path of the list where the owner decides by ticking an option, which Weighing names; empty when not given.</summary>
    public string Decisions { get; init; } = "";

    /// <summary>The line that goes under the ground handed with a line, saying how the line is weighed against it: a judgment changes
    /// only on his tick in the list at decisions or on a checked new fact.</summary>
    public static string Weighing(string decisions) =>
        $"A judgment that stands on the ground above changes only on his tick of an option in {(decisions.Length > 0 ? decisions : "his decision list")} or on a checked new fact; weigh the line below by that ground before you act on it.\n";

    /// <summary>The last answer this harness's session gave, the act a recall reads beside the next line.</summary>
    string lastAct = "";

    /// <summary>How many times one turn's end is refused before it ends anyway.</summary>
    public const int TurnRefusals = 2;

    /// <summary>The check a consumer's turn gets: its report must reach the producer's input through tell, and the text it leaves
    /// in its own tab is a short note for its own memory, of at most maxLines lines and maxChars characters, addressed to no
    /// reader and not restating the request.</summary>
    public static string? ConsumerEnd(IReadOnlyList<ToolCall> passed, string reply, string request, int maxLines, int maxChars)
    {
        if (!passed.Any(c => c.Action == "tell" && c.Args.Count == 2 && c.Args[0] == AgentPanes.ProducerTab))
            return "nst refuses to end this turn: a consumer reports to the producer's input, not only in this tab; write your answer to a result document, then send its full path and nothing else with TOOL {\"action\":\"tell\",\"args\":[\"producer\",\"<full path>\"]}, then end the turn.";
        var note = reply.Trim();
        var lines = note.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length > maxLines || note.Length > maxChars)
            return $"nst refuses this tab text: it is {lines.Length} lines and {note.Length} characters, over a note's {maxLines} lines and {maxChars} characters; the report went as a document, so end with a short note for your own memory only.";
        if (Addressed().IsMatch(note))
            return "nst refuses this tab text: it is written to a reader, but nobody reads this tab; end with a short note for your own memory, such as \"order 1 fixed, path sent, waiting\".";
        if (Restates(note, request))
            return "nst refuses this tab text: it repeats the request it was given; end with a short note for your own memory of what you did.";
        return null;
    }

    [GeneratedRegex(@"\b(you|your|yours|yourself)\b|\bthe (producer|owner)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Addressed();

    /// <summary>Whether note holds RestateWords words of request in a row.</summary>
    static bool Restates(string note, string request)
    {
        static string[] Words(string s) => s.ToLowerInvariant().Split((char[])[' ', '\t', '\r', '\n', '.', ',', ':', ';', '!', '?', '"', '\''], StringSplitOptions.RemoveEmptyEntries);
        var (asked, said) = (Words(request), " " + string.Join(' ', Words(note)) + " ");
        for (var i = 0; i + RestateWords <= asked.Length; i++)
            if (said.Contains(" " + string.Join(' ', asked, i, RestateWords) + " ", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>How many words of the request in a row count as restating it.</summary>
    const int RestateWords = 6;

    /// <summary>A line of the owner's that came in, with the time he wrote it.</summary>
    public sealed record OwnerLine(DateTime At, string Text);

    /// <summary>A line of the owner's as the engine gets it, after the time he wrote it, so an answer can name which line it answers.</summary>
    public static string Stamped(string text, DateTime at) => $"At {at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)} the owner wrote:\n{text}";

    /// <summary>Asks the model in engine text, running every tool it calls in folder until it answers; each step goes to show.</summary>
    /// <remarks>After maxRounds rounds of tool calls without an answer the turn stops, so a model that loops cannot run forever.
    /// at, when text is a line of the owner's, is the time he wrote it. arrived, when given, returns the lines of his that came in
    /// since it was last called; each goes at the top of the next round's results, so the engine reads it during the turn, not after it.</remarks>
    public string Ask(IEngine engine, string text, string folder, Action<Step>? show = null, DateTime? at = null, Func<IReadOnlyList<OwnerLine>>? arrived = null)
    {
        var line = at is { } written ? Stamped(text, written) : text;
        var ground = Grounds?.Invoke(text) is { Length: > 0 } grounds ? grounds + Weighing(Decisions) : "";
        var before = ground + (Recalled?.Invoke(text, lastAct) ?? "");
        var handed = before.Length > 0 ? $"{before}\nThe line:\n{line}" : line;
        var reply = engine.Turn(handed);
        var passed = new List<ToolCall>();
        var refused = 0;
        for (var round = 0; round < maxRounds; round++)
        {
            var (calls, unread) = Calls(reply);
            if (calls.Count == 0 && unread.Count == 0)
            {
                // A turn the check refuses goes back to the model with why, a bounded number of times, so it never ends silently.
                if (TurnCheck?.Invoke(passed, reply, text) is { } why && refused++ < TurnRefusals)
                {
                    show?.Invoke(new(null, why));
                    reply = engine.Turn(why);
                    continue;
                }
                show?.Invoke(new(null, reply));
                return lastAct = reply;
            }
            var results = new string[calls.Count];
            // Workers in one reply run side by side; every other call runs in order, since an edit may need the read before it.
            var workers = Enumerable.Range(0, calls.Count).Where(i => calls[i].Action == "worker").ToList();
            Parallel.ForEach(workers, i => results[i] = Result(calls[i], folder, show));
            for (var i = 0; i < calls.Count; i++) if (calls[i].Action != "worker") results[i] = Result(calls[i], folder, show);
            for (var i = 0; i < calls.Count; i++) if (results[i].StartsWith($"RESULT {calls[i].Action} exit 0", StringComparison.Ordinal)) passed.Add(calls[i]);
            var back = string.Join("\n\n", results.Concat(unread.Select(u => $"RESULT refused\n{u}")));
            // His lines that came in during the turn go first, so he is heard in the next round, not only after the turn ends.
            if (arrived?.Invoke() is { Count: > 0 } his)
                back = string.Join("\n\n", his.Select(h => "This came in while this turn ran.\n" + Stamped(h.Text, h.At))) + "\n\n" + back;
            reply = engine.Turn(back, Seen());
        }
        var stopped = $"nst stopped the turn after {maxRounds} rounds of tool calls without an answer.";
        show?.Invoke(new(null, stopped));
        return stopped;
    }

    /// <summary>The tool calls in reply, one per TOOL line, and why each TOOL line that is not a well-formed call was not read.</summary>
    public static (List<ToolCall> Calls, List<string> Unread) Calls(string reply)
    {
        var (calls, unread) = (new List<ToolCall>(), new List<string>());
        foreach (var raw in reply.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(ToolLead, StringComparison.Ordinal)) continue;
            try
            {
                if (Settings.Json(line[ToolLead.Length..]) is not JsonObject call || call["action"] is not JsonValue action || action.GetValueKind() != JsonValueKind.String)
                    throw new JsonException("a call is an object with a string action");
                var args = call["args"] is JsonArray list ? list.Select(a => a is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : throw new JsonException("every arg is a string")).ToList() : [];
                var input = call["input"] is JsonValue i && i.GetValueKind() == JsonValueKind.String ? i.GetValue<string>() : null;
                calls.Add(new(action.GetValue<string>(), args, input));
            }
            catch (JsonException e) { unread.Add($"nst could not read the tool line ({e.Message}): {Cut(line, 200)}"); }
        }
        return (calls, unread);
    }

    /// <summary>Runs call in folder and returns its RESULT block.</summary>
    string Result(ToolCall call, string folder, Action<Step>? show)
    {
        show?.Invoke(new(call, ""));
        string text;
        int code;
        try { (code, text) = Run(call, folder, show); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { (code, text) = (1, e.Message); }
        var block = $"RESULT {call.Action} exit {code}\n{text.TrimEnd()}";
        show?.Invoke(new(call, block));
        return block;
    }

    (int Code, string Text) Run(ToolCall call, string folder, Action<Step>? show)
    {
        if (call.Action == "worker")
        {
            if (workerDepth <= 0) return (1, "a worker cannot start workers of its own; do the task yourself");
            if (call.Args.Count != 2) return (1, "worker takes two args: the folder and the task");
            var place = Path.GetFullPath(call.Args[0]);
            if (!Directory.Exists(place)) return (1, $"{place} is not a folder");
            using var engine = start(place);
            var inner = new Harness(start, runAction, guard, maxRounds, workerDepth - 1);
            return (0, "worker answered:\n" + inner.Ask(engine, call.Args[1], place, step => show?.Invoke(step with { Text = "  [worker] " + step.Text })));
        }
        if (call.Action == "run") return RunProgram(call.Args, folder);
        if (call.Action == Look) return Looked(call);
        if (call.Action == Bare) return call.Args.Count == 0 ? runAction(call, folder) : (1, $"{Bare} as a tool takes no args: it is nst with no arguments; for an action call it by its name");
        if (ActionNames().Contains(call.Action)) return runAction(call, folder);
        return (1, Instead.TryGetValue(call.Action, out var use)
            ? $"there is no tool {call.Action} in nst; use {use}"
            : $"there is no tool {call.Action} in nst; the tools are {string.Join(", ", ActionNames())}, run and worker");
    }

    /// <summary>Runs args, a program then its arguments, with no shell, when the program is git, gh or dotnet and the guard's
    /// allowlist has the shape; anything else is refused, naming the nst tool to use instead where there is one.</summary>
    public (int Code, string Text) RunProgram(IReadOnlyList<string> args, string folder)
    {
        if (args.Count == 0) return (1, "run takes the program and its arguments");
        var program = args[0];
        if (!Programs.Contains(program))
            return (1, Instead.TryGetValue(program, out var use) ? $"run reaches only {string.Join(", ", Programs)}; for {program} use the nst tool {use}" : $"run reaches only {string.Join(", ", Programs)}, not {program}");
        // The guard reads a shell line, so each argument is quoted as one word; it runs below as an argument list, never through a shell.
        if (args.Any(a => a.Contains('"') || a.Any(char.IsControl))) return (1, "run takes no argument with a double quote or a control character");
        var line = string.Join(' ', args.Select(a => a.Length == 0 || a.Any(char.IsWhiteSpace) || a.IndexOfAny(['\'', '$', '`', ';', '&', '|', '<', '>', '(', ')']) >= 0 ? $"\"{a}\"" : a));
        if (guard.Reason(line, folder) is { } reason) return (1, Guard.DenyLead + reason);
        var (code, output, error) = Proc.Run(program, [.. args.Skip(1)], folder, Settings.Positive("EngineToolTimeoutMs"), new UTF8Encoding(false));
        return (code, Cut((output + error).TrimEnd(), Actions.MaxOutputChars - Actions.ReasonChars));
    }

    static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + $"\n... {text.Length - max} more characters left out";

    /// <summary>Runs an nst action as its own nst process in folder, the call's input on its standard input, under the trusted caps.</summary>
    public static (int Code, string Text) RunNst(ToolCall call, string folder)
    {
        var program = AgentPanes.NstProgram(call.Action == Bare ? [] : [call.Action, .. call.Args]);
        var info = new ProcessStartInfo(program[0], program.Skip(1))
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(info) ?? throw new InvalidOperationException("nst did not start");
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (call.Input is { } input) p.StandardInput.Write(input);
        p.StandardInput.Close();
        if (!p.WaitForExit(Settings.Positive("EngineToolTimeoutMs"))) { p.Kill(entireProcessTree: true); return (1, $"nst {call.Action} timed out"); }
        Task.WaitAll(o, e);
        return (p.ExitCode, (o.Result + e.Result).TrimEnd());
    }
}
