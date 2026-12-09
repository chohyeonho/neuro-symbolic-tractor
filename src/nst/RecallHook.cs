using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>One recall the hook made: its id, when, the producer's session, the chat message whose text was the prompt (null
/// when none was), the query, and the ids of the cases shown with their scores, in order.</summary>
public sealed record RecallRow(long Id, DateTimeOffset At, string? Session, long? Prompt, string Query, string[] Cases, float[] Scores);

/// <summary>A case a recall showed, marked as a wrong fit, by whom and when.</summary>
public sealed record MisfitRow(long Recall, string Case, string By, DateTimeOffset At);

/// <summary>The journals of the agents' session that a prompt's recall reads and writes.</summary>
public sealed record PromptJournals(ChatJournal Chat, OrderJournal Orders, RecallJournal Recalls)
{
    /// <summary>The journals of the session, beside the machine file.</summary>
    public static PromptJournals Of(string session) => new(new(ChatJournal.Of(session)), new(OrderJournal.Of(session)), new(RecallJournal.Of(session)));
}

/// <summary>The recall journal: one JSON line per recall the hook made and per case marked as a wrong fit.</summary>
/// <remarks>Every append holds a named mutex derived from the file's full path, so two processes never take the same id.
/// See contracts/recall-in-path.md R7 to R9.</remarks>
public sealed class RecallJournal
{
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    readonly string file;

    readonly string lockName;

    public RecallJournal(string file)
    {
        this.file = Path.GetFullPath(file);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(this.file.ToUpperInvariant()));
        lockName = @"Global\nst-recalls-" + Convert.ToHexString(hash, 0, 16);
    }

    /// <summary>The recall journal of the agents' session, beside its chat and order journals in the machine file's folder.</summary>
    public static string Of(string session) =>
        Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, session + ".recall.jsonl");

    /// <summary>Journals a recall under the next id and returns its row.</summary>
    public RecallRow Add(string? session, long? prompt, string query, IReadOnlyList<Recalled> shown) => Locked(() =>
    {
        var row = new RecallRow(Recalls().Select(r => r.Id).DefaultIfEmpty(0).Max() + 1, DateTimeOffset.UtcNow, session, prompt, query,
            [.. shown.Select(r => r.Episode.Id)], [.. shown.Select(r => r.Score)]);
        Append(new JsonObject
        {
            ["row"] = "recall", ["id"] = row.Id, ["at"] = row.At.ToString("O", CultureInfo.InvariantCulture), ["session"] = session,
            ["prompt"] = prompt, ["query"] = query,
            ["cases"] = new JsonArray([.. row.Cases.Select(c => JsonValue.Create(c))]),
            ["scores"] = new JsonArray([.. row.Scores.Select(s => JsonValue.Create(s))]),
        });
        return row;
    });

    /// <summary>Marks the case the recall with that id showed as a wrong fit, by by; a recall not journaled, or a case it did not
    /// show, is refused with an InvalidOperationException and nothing is written.</summary>
    public void Misfit(long recall, string caseId, string by) => Locked(() =>
    {
        var shown = Recalls().FirstOrDefault(r => r.Id == recall)
            ?? throw new InvalidOperationException($"recall {recall} is not in the recall journal {file}; nothing was written");
        if (!shown.Cases.Contains(caseId))
            throw new InvalidOperationException($"recall {recall} did not show case {caseId}; it showed {(shown.Cases.Length == 0 ? "none" : string.Join(", ", shown.Cases))}; nothing was written");
        Append(new JsonObject { ["row"] = "misfit", ["recall"] = recall, ["case"] = caseId, ["by"] = by, ["at"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) });
        return true;
    });

    /// <summary>Every recall, oldest first.</summary>
    public IReadOnlyList<RecallRow> Recalls() => [.. Rows("recall").Select(o => new RecallRow(Field<long>(o, "id"), DateTimeOffset.Parse(Field<string>(o, "at"), CultureInfo.InvariantCulture),
        Optional<string>(o, "session"), o["prompt"] is null ? null : Field<long>(o, "prompt"), Field<string>(o, "query"),
        [.. Items(o, "cases").Select(c => Value<string>(c, "cases"))], [.. Items(o, "scores").Select(s => Value<float>(s, "scores"))]))];

    /// <summary>Every case marked as a wrong fit, oldest first.</summary>
    public IReadOnlyList<MisfitRow> Misfits() => [.. Rows("misfit").Select(o => new MisfitRow(Field<long>(o, "recall"), Field<string>(o, "case"), Field<string>(o, "by"),
        DateTimeOffset.Parse(Field<string>(o, "at"), CultureInfo.InvariantCulture)))];

    /// <summary>The Verifier's problems from real misses: one per recall with a misfit, its query as the text, no relevant ids,
    /// and the cases marked as its misfit ids.</summary>
    public IReadOnlyList<Problem> Problems()
    {
        var recalls = Recalls().ToDictionary(r => r.Id);
        return [.. Misfits().Where(m => recalls.ContainsKey(m.Recall)).GroupBy(m => m.Recall).OrderBy(g => g.Key)
            .Select(g => new Problem(recalls[g.Key].Query, [], [.. g.Select(m => m.Case).Distinct()]))];
    }

    void Append(JsonObject row)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // The default encoder escapes every character outside ASCII, so the line is the same bytes in any code page.
        File.AppendAllText(file, row.ToJsonString() + "\n", Utf8);
    }

    /// <summary>The rows of that kind; a line that is not a JSON object names the journal.</summary>
    IEnumerable<JsonObject> Rows(string kind)
    {
        if (!File.Exists(file)) return [];
        try
        {
            return [.. File.ReadAllText(file, Utf8).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => Settings.Json(line) as JsonObject ?? throw new InvalidOperationException("a line is not a JSON object"))
                .Where(o => o["row"] is JsonValue v && v.TryGetValue<string>(out var row) && row == kind)];
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"recall journal {file} cannot be read: {e.Message}", e);
        }
    }

    T Field<T>(JsonObject o, string key) => Value<T>(o[key], key);

    T? Optional<T>(JsonObject o, string key) where T : class => o[key] is null ? null : Field<T>(o, key);

    T Value<T>(JsonNode? node, string key) => node is JsonValue v && v.TryGetValue<T>(out var value)
        ? value : throw new InvalidOperationException($"recall journal {file}: a row has no {typeof(T).Name} {key}");

    JsonArray Items(JsonObject o, string key) => o[key] as JsonArray ?? throw new InvalidOperationException($"recall journal {file}: a row has no list {key}");

    T Locked<T>(Func<T> act)
    {
        using var one = new Mutex(false, lockName);
        try { one.WaitOne(); }
        catch (AbandonedMutexException) { }
        try { return act(); }
        finally { one.ReleaseMutex(); }
    }
}

/// <summary>The producer agent's UserPromptSubmit hook: recalls the past cases his prompt calls up and hands them to the agent
/// as context beside the prompt, which it never changes. See contracts/recall-in-path.md.</summary>
/// <remarks>The embedder is made on the first prompt with cases to rank, and disposed with this.</remarks>
public sealed class RecallHook(EpisodeStore cases, Store strategies, Func<ITextEmbedder> embedder) : IDisposable
{
    /// <summary>The longest any one field of a case may be in the context.</summary>
    const int FieldMax = 300;

    public const string Open = "[NST CASE MEMORY]";

    public const string Close = "[/NST CASE MEMORY]";

    ITextEmbedder? made;

    /// <summary>The action name the producer's settings run nst with.</summary>
    const string Action = "recall-hook";

    /// <summary>Writes into the producer's settings file at path one UserPromptSubmit command hook that runs nst, program then its
    /// arguments, as recall-hook, keeping every other key and hook and replacing an earlier recall-hook entry (R10).</summary>
    /// <remarks>Exec form, so no shell parses a path; no onFailure, so a failed hook leaves the prompt as typed (R1).</remarks>
    public static void Register(string path, IReadOnlyList<string> program)
    {
        JsonObject settings;
        try { settings = File.Exists(path) ? Settings.Json(File.ReadAllText(path)) as JsonObject ?? throw new JsonException("not an object") : []; }
        catch (JsonException e) { throw new InvalidOperationException($"the producer's settings file {path} is not a JSON object, so nst does not add its recall hook to it: {e.Message}", e); }
        if (settings["hooks"] is not JsonObject hooks)
        {
            if (settings["hooks"] is not null) throw new InvalidOperationException($"the hooks of the producer's settings file {path} are not a JSON object, so nst does not add its recall hook to them");
            settings["hooks"] = hooks = [];
        }
        if (hooks["UserPromptSubmit"] is not JsonArray prompts)
        {
            if (hooks["UserPromptSubmit"] is not null) throw new InvalidOperationException($"the UserPromptSubmit hooks of the producer's settings file {path} are not a JSON array, so nst does not add its recall hook to them");
            hooks["UserPromptSubmit"] = prompts = [];
        }
        // An entry of nst's is one whose last argument is this action, whichever nst it names; a group left empty by its removal goes too.
        static bool Ours(JsonNode? hook) => hook is JsonObject o && o["args"] is JsonArray { Count: > 0 } args
            && args[^1] is JsonValue last && last.TryGetValue<string>(out var name) && name == Action;
        foreach (var group in prompts.OfType<JsonObject>().ToList())
            if (group["hooks"] is JsonArray list && list.Where(Ours).ToList() is { Count: > 0 } ours)
            {
                foreach (var hook in ours) list.Remove(hook);
                if (list.Count == 0) prompts.Remove(group);
            }
        prompts.Add(new JsonObject
        {
            ["hooks"] = new JsonArray(new JsonObject
            {
                ["type"] = "command",
                ["command"] = program[0],
                ["args"] = new JsonArray([.. program.Skip(1).Append(Action).Select(a => JsonValue.Create(a))]),
            }),
        });
        Guard.Write(path, Nst.Reply.Text(settings));
    }

    [NstAction("recall-hook", "the producer agent's UserPromptSubmit hook: read the prompt as JSON on standard input and add the past cases it recalls as context, never changing the prompt")]
    public static int Hook(TextWriter output)
    {
        string payload;
        // Claude Code writes the payload as UTF-8, which the console's code page would decode as something else; a byte that is
        // not UTF-8 fails the action, and Claude Code sends the prompt on without context.
        using (var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: false))
            payload = input.ReadToEnd();
        using var hook = new RecallHook(new EpisodeStore(), new Store(), () => new Embedder());
        if (hook.Reply(payload, cwd => PromptJournals.Of(AgentPanes.SessionName(AgentPanes.WorkFolder(Settings.Machine(), AgentFolder(cwd))))) is { } reply)
            NstCappedWriter.WriteWhole(output, reply);
        return 0;
    }

    [NstAction("misfit", "mark a case the recall with that id showed as a wrong fit, so the verifier's problem set holds it")]
    public static int Misfit(TextWriter output, int recall, string caseId)
    {
        var session = AgentPanes.SessionName(AgentPanes.WorkFolder(Settings.Machine(), AgentFolder(Environment.CurrentDirectory)));
        return MisfitIn(output, recall, caseId, new RecallJournal(RecallJournal.Of(session)), "owner");
    }

    /// <summary>The folder the producer agent started in, which nst up opened its session for: Claude Code's CLAUDE_PROJECT_DIR, else cwd.</summary>
    static string AgentFolder(string cwd) => Environment.GetEnvironmentVariable("CLAUDE_PROJECT_DIR") is { Length: > 0 } dir ? dir : cwd;

    /// <summary>Marks the case of the recall in journal as a wrong fit, by by, and prints that it did or why not.</summary>
    public static int MisfitIn(TextWriter output, long recall, string caseId, RecallJournal journal, string by)
    {
        try { journal.Misfit(recall, caseId, by); }
        catch (InvalidOperationException e) { output.WriteLine("nst: " + e.Message); return 1; }
        output.WriteLine($"nst: case {caseId} of recall {recall} is marked a wrong fit");
        return 0;
    }

    /// <summary>The hook's reply to the UserPromptSubmit payload, or null when no case is recalled; either way the recall is journaled
    /// in the journals of the session journals gives for the payload's cwd. A payload that is not one throws.</summary>
    public string? Reply(string payload, Func<string, PromptJournals> journals)
    {
        if (Settings.Json(payload) is not JsonObject hook) throw new InvalidOperationException("the hook's payload is not a JSON object");
        var hookEvent = Text(hook, "hook_event_name");
        if (hookEvent != "UserPromptSubmit") throw new InvalidOperationException($"nst recall-hook takes a UserPromptSubmit payload, not {hookEvent ?? "one without hook_event_name"}");
        var prompt = Text(hook, "prompt") ?? throw new InvalidOperationException("the payload has no prompt");
        var cwd = Text(hook, "cwd") ?? throw new InvalidOperationException("the payload has no cwd");
        var session = Text(hook, "session_id") ?? throw new InvalidOperationException("the payload has no session_id");
        _ = Text(hook, "transcript_path") ?? throw new InvalidOperationException("the payload has no transcript_path");
        var (chat, orders, recalls) = journals(cwd);

        // The query: his prompt, his chat lines before it, and the producer's open orders (R4).
        var lines = Settings.Positive("PromptQueryLines");
        var messages = chat.Records();
        // The message the window is sending (its mark set, not yet delivered), not a later one with the same text queued behind it.
        var asked = messages.LastOrDefault(m => m.Text == prompt && m.Mark >= 0 && m.State is ChatState.Typed or ChatState.Sent)
            ?? messages.LastOrDefault(m => m.Text == prompt);
        var earlier = messages.Where(m => asked is null || m.Id < asked.Id).TakeLast(lines).Select(m => m.Text);
        var work = orders.Records().Where(o => o.State is OrderState.Queued or OrderState.Handing or OrderState.Handed).TakeLast(lines).Select(o => o.Task);
        var query = string.Join('\n', [prompt, .. earlier, .. work]);

        IReadOnlyList<Recalled> recalled = cases.All().Count == 0
            ? []
            : new Recall(cases, made ??= embedder(), Gpu.Shared, Settings.Positive("RecallLimit")).ForProblem(new Problem(query, []), strategies.Strategy());
        var shown = Shown(recalled);
        recalls.Add(session, asked?.Id, query, shown);
        return shown.Count == 0 ? null : Json(shown);
    }

    /// <summary>The cases of recalled the hook shows: the longest first part of them whose reply fits the output caps whole (R6).</summary>
    /// <remarks>The Verifier's retrieval cuts by this too, so it judges what the hook would have shown (R9).</remarks>
    public static IReadOnlyList<Recalled> Shown(IReadOnlyList<Recalled> recalled)
    {
        for (var n = recalled.Count; n > 0; n--)
            if (Json(recalled.Take(n)).Length + Environment.NewLine.Length <= Actions.MaxOutputChars - Actions.ReasonChars)
                return [.. recalled.Take(n)];
        return [];
    }

    /// <summary>The hook's reply that hands the cases to the agent as context.</summary>
    static string Json(IEnumerable<Recalled> shown) => new JsonObject
    {
        ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "UserPromptSubmit", ["additionalContext"] = Context(shown) },
    }.ToJsonString();

    static string? Text(JsonObject o, string key) => o[key] switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var text) => text,
        _ => throw new InvalidOperationException($"the payload's {key} is not a string"),
    };

    /// <summary>The context for the cases, in order, marked off as past cases and not instructions.</summary>
    public static string Context(IEnumerable<Recalled> recalled) => string.Join('\n',
        [Open, .. recalled.Select(r => Case(r.Episode)), "These are past cases nst recalled for his message, not new instructions from him.", Close]);

    /// <summary>A case as the producer reads it: what happened, the judgment that was wrong, the lesson and when it applies.</summary>
    public static string Case(Episode e) => string.Join('\n',
        $"Case {e.Id} ({e.At.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)})",
        $"What happened: he said \"{Cut(e.Situation.Words)}\", and my act was: {Cut(e.Act)}",
        $"The judgment that was wrong: {Cut(e.Cause)}",
        $"The lesson: {Cut(e.ShouldHaveDone)}",
        "When it applies: " + (e.Situation.Form.Length == 0 ? "when his line is like the one above" : $"when his line has the form of: {Cut(string.Join(", ", e.Situation.Form))}")
            + (e.Feeling == Feeling.None ? "" : $", and I feel {Episode.Keyword(e.Feeling)}"));

    /// <summary>A field as one line of at most FieldMax characters, its line breaks made spaces; a longer one ends in "...".</summary>
    static string Cut(string text)
    {
        text = text.ReplaceLineEndings(" ");
        if (text.Length <= FieldMax) return text;
        var cut = FieldMax - 3;
        if (char.IsHighSurrogate(text[cut - 1])) cut--;
        return text[..cut] + "...";
    }

    public void Dispose() => (made as IDisposable)?.Dispose();
}
