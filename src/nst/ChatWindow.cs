using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The chat window's limits: the longest message, the waits for a delivery and an answer, and the failed sends one message gets before it is Unsent.</summary>
public sealed record ChatLimits(int MessageMax, int DeliveryMs, int AnswerMs, int SendTries)
{
    /// <summary>The limits Directory.Build.props sets.</summary>
    public static ChatLimits Configured() =>
        new(Settings.Positive("ChatMessageMax"), Settings.Positive("ChatDeliveryMs"), Settings.Positive("ChatAnswerMs"), Settings.Positive("ChatSendTries"));
}

/// <summary>Where a journaled message got to; Printed, Unanswered, Unsent and Unknown end it.</summary>
public enum ChatState { Typed, Sent, Delivered, Printed, Unanswered, Unsent, Unknown }

/// <summary>One accepted message in the journal: its id, its text, its state, the transcript position it was sent after, why it
/// ended badly, and the producer's session whose transcript that position is in.</summary>
/// <remarks>A Mark is journaled before each agent prompt call, so one below zero means no send was tried yet; a null Session is a mark from before the journal kept sessions.</remarks>
public sealed record ChatRecord(long Id, string Text, ChatState State, long Mark, string? Reason = null, string? Session = null);

/// <summary>One entry of the producer's transcript: who wrote it, its text, whether it ends the producer's turn, and the
/// position of the owner's message it answers by the transcript's chain of lines, or null when the chain does not show it.</summary>
/// <remarks>An owner's message has its own position as Owner.</remarks>
public sealed record TranscriptEntry(long Position, string Role, string Text, bool EndsTurn, long? Owner = null);

/// <summary>The agents' Herdr session is gone, so no producer call can be made.</summary>
public sealed class SessionGone(string message) : InvalidOperationException(message);

/// <summary>The chat pane as the window sees it: lines typed in, text written out.</summary>
public interface IChatPane
{
    /// <summary>The next typed line without its line end, or null when input ended; an InvalidOperationException is a line that could not be read.</summary>
    string? ReadLine();

    /// <summary>Writes text to the pane; an IOException means the pane closed.</summary>
    void Write(string text);
}

/// <summary>The producer agent as the window reaches it; any call throws SessionGone once the agents' session is gone.</summary>
public interface IProducerLink
{
    /// <summary>Whether the producer agent runs and can take a message.</summary>
    bool Running();

    /// <summary>The producer's session id as Running last found it, or null before it found one; End and After read that session's transcript.</summary>
    string? Session { get; }

    /// <summary>Submits text as one message; an InvalidOperationException is a failed send, which may still have been queued.</summary>
    void Send(string text);

    /// <summary>The position after the transcript's last entry.</summary>
    long End();

    /// <summary>The transcript's entries at or after position, in order.</summary>
    IReadOnlyList<TranscriptEntry> After(long position);
}

/// <summary>Turns lines typed in the chat pane into messages.</summary>
public sealed class ChatInput(int messageMax)
{
    readonly StringBuilder pending = new();

    /// <summary>Feeds one line without its line end; returns the message it completes, or null while the message continues or is blank.</summary>
    /// <remarks>A message the window cannot send is refused with an InvalidOperationException naming why.</remarks>
    public string? Feed(string line)
    {
        if (line.EndsWith(@"\\", StringComparison.Ordinal)) pending.Append(line, 0, line.Length - 1);
        else if (line.EndsWith('\\')) { pending.Append(line, 0, line.Length - 1).Append('\n'); return null; }
        else pending.Append(line);
        var message = pending.ToString();
        pending.Clear();
        if (message.All(c => c is ' ' or '\t' or '\n')) return null;
        return Refusal(message) is { } why ? throw new InvalidOperationException(why) : message;
    }

    /// <summary>Why message cannot be sent: too long, a control character other than tab and line break, or text that is not valid Unicode.</summary>
    string? Refusal(string message)
    {
        if (message.Length > messageMax)
            return $"the message is {message.Length} UTF-16 code units, over the limit of {messageMax}; nothing was sent";
        for (var i = 0; i < message.Length; i++)
        {
            var c = message[i];
            if (char.IsControl(c) && c is not '\t' and not '\n')
                return $"the message holds the control character U+{(int)c:X4}; nothing was sent";
            if (char.IsHighSurrogate(c) && i + 1 < message.Length && char.IsLowSurrogate(message[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c))
                return $"the message holds the lone surrogate U+{(int)c:X4}, which is not valid Unicode; nothing was sent";
        }
        return null;
    }
}

/// <summary>The real chat pane: the console's streams, read and written as UTF-8 without a byte order mark; it owns them and disposes them.</summary>
public sealed class ChatConsole(Stream input, Stream output) : IChatPane, IDisposable
{
    static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    readonly MemoryStream line = new();

    /// <summary>The pane over this process's own console; the window is a terminal program, as herdr attach is for nst up, so
    /// it prints to the terminal itself and not through an action's capped output.</summary>
    /// <remarks>The caller sets the console's code pages to UTF-8 first, so the console hands over and takes UTF-8 bytes.</remarks>
    public static ChatConsole Standard() => new(new BufferedStream(Console.OpenStandardInput()), Console.OpenStandardOutput());

    public string? ReadLine()
    {
        line.SetLength(0);
        int b;
        while ((b = input.ReadByte()) >= 0 && b != '\n') line.WriteByte((byte)b);
        if (b < 0 && line.Length == 0) return null;
        var bytes = line.GetBuffer();
        var length = (int)line.Length;
        if (length > 0 && bytes[length - 1] == '\r') length--;
        try { return Strict.GetString(bytes, 0, length); }
        catch (DecoderFallbackException) { throw new InvalidOperationException("a typed line held bytes that are not UTF-8, so it was not read and nothing of it was sent"); }
    }

    public void Write(string text)
    {
        output.Write(Utf8.GetBytes(text));
        output.Flush();
    }

    public void Dispose()
    {
        input.Dispose();
        output.Dispose();
        line.Dispose();
    }
}

/// <summary>The JSON file holding every accepted message and its state, replaced whole on each change.</summary>
public sealed class ChatJournal(string file)
{
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Every message in the journal, in id order.</summary>
    public IReadOnlyList<ChatRecord> Records()
    {
        if (!File.Exists(file)) return [];
        try
        {
            if ((Settings.Json(File.ReadAllText(file, Utf8)) as JsonObject)?["messages"] is not JsonArray messages)
                throw new InvalidOperationException("it holds no messages list");
            return messages.Select(Record).OrderBy(r => r.Id).ToList();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            throw new InvalidOperationException($"chat journal {file} cannot be read: {e.Message}", e);
        }
    }

    /// <summary>Adds record, or replaces the one with its id.</summary>
    /// <remarks>The new file is written beside the journal and moved over it, so a crash leaves the old file or the new one.</remarks>
    public void Put(ChatRecord record)
    {
        var records = Records().Where(r => r.Id != record.Id).Append(record).OrderBy(r => r.Id);
        var text = Reply.Text(new JsonObject { ["messages"] = new JsonArray(records.Select(Node).ToArray()) });
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var next = $"{file}.{Guid.NewGuid():N}.partial";
        try
        {
            using (var stream = new FileStream(next, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(Utf8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }
            File.Move(next, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            File.Delete(next);
            throw new InvalidOperationException($"chat journal {file} cannot be written: {e.Message}", e);
        }
    }

    static JsonNode Node(ChatRecord r)
    {
        var node = new JsonObject { ["id"] = r.Id, ["text"] = r.Text, ["state"] = r.State.ToString(), ["mark"] = r.Mark };
        if (r.Reason is not null) node["reason"] = r.Reason;
        if (r.Session is not null) node["session"] = r.Session;
        return node;
    }

    static ChatRecord Record(JsonNode? node)
    {
        T Field<T>(string key) => node is JsonObject o && o[key] is JsonValue v && v.TryGetValue<T>(out var value)
            ? value : throw new InvalidOperationException($"a message has no {typeof(T).Name} {key}");
        var state = Field<string>("state");
        if (!Enum.TryParse<ChatState>(state, out var parsed) || !Enum.IsDefined(parsed) || parsed.ToString() != state)
            throw new InvalidOperationException($"a message has the unknown state {state}");
        var reason = (node as JsonObject)?["reason"] is not null ? Field<string>("reason") : null;
        var session = (node as JsonObject)?["session"] is not null ? Field<string>("session") : null;
        return new(Field<long>("id"), Field<string>("text"), parsed, Field<long>("mark"), reason, session);
    }
}

/// <summary>The chat window: sends each message typed in the pane to the producer and prints the answer in the same pane.</summary>
public sealed class ChatWindow(IChatPane pane, IProducerLink producer, ChatJournal journal, ChatLimits limits)
{
    /// <summary>A line the pane gave, or why a line could not be read.</summary>
    sealed record Typed(string? Line, string? Unreadable);

    /// <summary>What a message that may already have reached the producer says while it waits for the producer to run.</summary>
    const string LookedForNotSentAgain = "the producer is not running; the message is looked for in its transcript once it runs, and is not sent again";

    /// <summary>What a message not yet sent says while it waits for the producer to run.</summary>
    const string WaitsForProducer = "the producer is not running; the message waits and is sent once it runs";

    /// <summary>The pane closed, so nothing more can be shown.</summary>
    sealed class PaneClosed(IOException e) : Exception(e.Message, e);

    readonly ChatInput input = new(limits.MessageMax);

    readonly BlockingCollection<Typed> typed = new();

    /// <summary>Open messages in id order; the first is the one being worked on.</summary>
    readonly List<ChatRecord> open = [];

    /// <summary>Messages whose answer did not come in time, watched for it while the window runs.</summary>
    readonly List<ChatRecord> late = [];

    long nextId = 1;

    /// <summary>When input was seen to end, or null while it goes on.</summary>
    long? endedAt;

    int StepMs => Math.Clamp(Math.Min(limits.DeliveryMs, limits.AnswerMs) / 20, 10, 500);

    static long Now => Environment.TickCount64;

    /// <summary>Null on Windows; elsewhere, why the chat window does not run.</summary>
    public static string? Unsupported() => OperatingSystem.IsWindows() ? null : "the chat window runs on Windows only";

    /// <summary>Resumes the journal's open messages, then sends each message typed until input ends, printing answers and reasons.</summary>
    /// <remarks>Returns once every open message has ended or waited its limit; returns early, without throwing, when the pane closes or the session is gone.</remarks>
    public void Run()
    {
        try
        {
            try
            {
                var records = journal.Records();
                if (records.Count > 0) nextId = records.Max(r => r.Id) + 1;
                open.AddRange(records.Where(r => r.State is ChatState.Typed or ChatState.Sent or ChatState.Delivered));
                Read();
                while (true)
                {
                    if (open.Count > 0)
                    {
                        if (!Process(open[0])) return;
                        open.RemoveAt(0);
                    }
                    else if (!Take(StepMs))
                    {
                        if (endedAt is not null) return;
                        Late();
                    }
                }
            }
            catch (SessionGone e) { Say(null, $"the agents' Herdr session is gone ({Line(e.Message)}); run nst up, then start the chat window again"); }
        }
        catch (PaneClosed) { }
    }

    /// <summary>Reads the pane's lines on a thread of their own, so the window keeps working while the owner types or not.</summary>
    void Read()
    {
        new Thread(() =>
        {
            try
            {
                while (true)
                {
                    string? line;
                    try { line = pane.ReadLine(); }
                    catch (InvalidOperationException e) { typed.Add(new(null, e.Message)); continue; }
                    if (line is null) break;
                    typed.Add(new(line, null));
                }
            }
            // The console disposed as the window exits.
            catch (ObjectDisposedException) { }
            // A read that fails ends input as its end does, with one reason line, so the window never stops reading silently.
            catch (IOException e) { typed.Add(new(null, $"the chat pane's input cannot be read ({e.Message}); nothing typed from now on is read")); }
            finally { typed.CompleteAdding(); }
        }) { IsBackground = true, Name = "chat input" }.Start();
    }

    /// <summary>Takes one typed line within ms and accepts it; false when none came.</summary>
    bool Take(int ms)
    {
        if (!typed.TryTake(out var item, ms))
        {
            if (typed.IsCompleted) endedAt ??= Now;
            return false;
        }
        if (item.Unreadable is not null) { Say(null, Line(item.Unreadable)); return true; }
        string? message;
        try { message = input.Feed(item.Line!); }
        catch (InvalidOperationException e) { Say(null, e.Message); return true; }
        if (message is null) return true;
        var record = new ChatRecord(nextId++, message, ChatState.Typed, -1);
        journal.Put(record);
        open.Add(record);
        return true;
    }

    /// <summary>Accepts every line typed so far, so messages typed during a wait queue behind the one waiting.</summary>
    void Pump()
    {
        while (Take(0)) { }
    }

    /// <summary>Works message m until it ends or waits its limit; false when the window stops.</summary>
    bool Process(ChatRecord m)
    {
        // A mark indexes one session's transcript, so a message resumed from another session is not looked for at it.
        if (m.State == ChatState.Delivered && m.Mark >= 0 && m.Session is not null && producer.Running() && Moved(m)) { SessionChanged(m); return true; }
        if (m.State is ChatState.Typed or ChatState.Sent && m.Mark >= 0)
        {
            // A send tried before the window stopped may have reached the producer, so it is looked for and never tried again.
            if (!WaitRunning(m, LookedForNotSentAgain)) return false;
            if (Moved(m))
            {
                Unknown(m, "its send was tried before the chat window stopped and the producer's session changed since, so whether the producer took it is unknown; it is not sent again");
                return true;
            }
            if (!Wait(() => Seen(m), limits.DeliveryMs))
            {
                late.Add(Unknown(m, "its send was tried before the chat window stopped and the producer's transcript does not show it, so whether the producer took it is unknown; it is not sent again, and its answer prints here if it comes"));
                return true;
            }
            m = Put(m with { State = ChatState.Delivered });
        }
        var deliver = m.State == ChatState.Typed;
        while (true)
        {
            if (deliver)
            {
                if (Deliver(m) is not { } d) return false;
                if (d.State is ChatState.Unsent or ChatState.Unanswered) return true;
                m = d;
            }
            if (Answer(m) is not { } again) return true;
            m = again;
            deliver = true;
        }
    }

    /// <summary>Brings m to the producer: Delivered when the transcript holds it, Sent when herdr took it, Unsent when every send failed, Unanswered when m was journaled Delivered and the producer's session changed or its transcript no longer holds it, or null when the window stops.</summary>
    ChatRecord? Deliver(ChatRecord m)
    {
        var failures = 0;
        var failure = "";
        while (true)
        {
            if (m.Mark >= 0 && Seen(m)) return Put(m with { State = ChatState.Delivered });
            if (failures >= limits.SendTries)
            {
                var reason = $"all {limits.SendTries} sends failed and the producer's transcript does not hold it, so it was not sent; the last failure: {failure}";
                Say(m.Id, reason);
                return Put(m with { State = ChatState.Unsent, Reason = reason });
            }
            if (!WaitRunning(m, m.State == ChatState.Delivered ? LookedForNotSentAgain : WaitsForProducer)) return null;
            if (Moved(m))
            {
                if (m.State == ChatState.Delivered) return SessionChanged(m);
            }
            // The producer may have taken it while the window could not read its transcript.
            else if (m.Mark >= 0 && Seen(m)) return Put(m with { State = ChatState.Delivered });
            // The journal holds Delivered only once the transcript showed the message, so the producer took it and never gets it twice.
            if (m.State == ChatState.Delivered)
            {
                const string reason = "the journal shows the producer took it but its transcript no longer holds it; it is not sent again";
                Say(m.Id, reason);
                return Put(m with { State = ChatState.Unanswered, Reason = reason });
            }
            m = Put(m with { Mark = producer.End(), Session = producer.Session });
            try { producer.Send(m.Text); }
            catch (InvalidOperationException e) when (e is not SessionGone)
            {
                failures++;
                failure = Line(e.Message);
                Say(m.Id, $"send {failures} of {limits.SendTries} failed: {failure}");
                // A failed send may still have been queued, so the transcript decides whether to send again.
                if (Wait(() => Seen(m), limits.DeliveryMs)) return Put(m with { State = ChatState.Delivered });
                continue;
            }
            return Put(m with { State = ChatState.Sent });
        }
    }

    /// <summary>Waits for m's answer and prints it; null once m ended or waited its limit, or m again when it must be delivered anew.</summary>
    ChatRecord? Answer(ChatRecord m)
    {
        var until = Now + limits.AnswerMs;
        while (true)
        {
            // Earlier messages' answers print first, so answers that are both in the transcript print in message order.
            Late();
            var (seen, answer) = Look(m);
            if (seen && m.State != ChatState.Delivered) m = Put(m with { State = ChatState.Delivered });
            // Earlier answers are read again after this one was read, so one written before it prints before it.
            if (answer is not null) { Late(); Print(m, answer); return null; }
            if (!producer.Running())
            {
                (seen, answer) = Look(m);
                if (seen && m.State != ChatState.Delivered) m = Put(m with { State = ChatState.Delivered });
                if (answer is not null) { Late(); Print(m, answer); return null; }
                // Before the transcript holds it, the producer never took it; after, it did and must not get it twice.
                if (!seen) return m;
                var reason = "the producer stopped after the message reached it and before it answered; it is not sent again";
                Say(m.Id, reason);
                Put(m with { State = ChatState.Unanswered, Reason = reason });
                return null;
            }
            if (Moved(m))
            {
                if (m.State != ChatState.Delivered) return m;
                SessionChanged(m);
                return null;
            }
            if (Now >= until)
            {
                Say(m.Id, $"no answer within {limits.AnswerMs} ms; the answer prints here when it comes");
                late.Add(m);
                return null;
            }
            Pump();
            Thread.Sleep(StepMs);
        }
    }

    /// <summary>Waits for the producer to run, saying once that m waits; false when input ended and the wait ran past the answer limit.</summary>
    bool WaitRunning(ChatRecord m, string waits = WaitsForProducer)
    {
        var since = Now;
        var said = false;
        while (!producer.Running())
        {
            if (!said) { Say(m.Id, waits); said = true; }
            Pump();
            if (endedAt is { } ended && Now - Math.Max(ended, since) >= limits.AnswerMs) return false;
            Late();
            Thread.Sleep(StepMs);
        }
        return true;
    }

    /// <summary>Whether done holds within ms, asked again every step and once at the end.</summary>
    bool Wait(Func<bool> done, int ms)
    {
        var until = Now + ms;
        while (true)
        {
            if (done()) return true;
            if (Now >= until) return false;
            Pump();
            Thread.Sleep(StepMs);
        }
    }

    /// <summary>Ends the watched messages whose producer session changed, then prints the answers that came for the rest,
    /// read from the latest message down and printed in id order, each journaled as Delivered before it prints.</summary>
    void Late()
    {
        foreach (var m in late.OrderBy(r => r.Id).ToList())
        {
            // A mark indexes one session's transcript, so it is never read against another session's.
            if (!Moved(m)) continue;
            late.Remove(m);
            if (m.State == ChatState.Delivered) SessionChanged(m);
            else if (m.State == ChatState.Sent)
                Unknown(m, "the producer's session changed before its transcript showed the message, so whether the producer took it is unknown; it is not sent again");
        }
        // Later messages are read first, so an earlier answer written before a later one is seen whenever the later one is.
        var looks = late.OrderByDescending(r => r.Id).Select(r => (Watched: r, Look: Look(r))).ToList();
        looks.Reverse();
        foreach (var (watched, (seen, answer)) in looks)
        {
            var m = watched;
            // Once the transcript shows it, an Unknown message is no longer unknown, so its reason goes; a print cut off by a
            // closing pane is then resumed at the next start.
            if (seen && m.State != ChatState.Delivered)
            {
                m = Put(m with { State = ChatState.Delivered, Reason = null });
                late[late.IndexOf(watched)] = m;
            }
            if (answer is not null) { late.Remove(m); Print(m, answer); }
        }
    }

    bool Seen(ChatRecord m) => Look(m).Seen;

    /// <summary>Whether m's mark is in the transcript of another session than the one the producer was last found running.</summary>
    bool Moved(ChatRecord m) => m.Mark >= 0 && m.Session is not null && producer.Session is { } now && now != m.Session;

    /// <summary>Ends m, which reached a producer session that is no longer the running one, as Unanswered with its reason.</summary>
    ChatRecord SessionChanged(ChatRecord m)
    {
        const string reason = "the producer's session changed after the message reached it; it is not sent again";
        Say(m.Id, reason);
        return Put(m with { State = ChatState.Unanswered, Reason = reason });
    }

    /// <summary>Ends m, whose send was tried and which the transcript does not show, as Unknown, with one line saying so.</summary>
    ChatRecord Unknown(ChatRecord m, string why)
    {
        var reason = "unknown: " + why;
        Say(m.Id, reason);
        return Put(m with { State = ChatState.Unknown, Reason = reason });
    }

    /// <summary>Whether the transcript holds m after its mark, and its whole answer once the producer's turn ended.</summary>
    (bool Seen, string? Answer) Look(ChatRecord m)
    {
        // A mark indexes one session's transcript, so it is never read against another session's.
        if (m.Mark < 0 || Moved(m)) return (false, null);
        var entries = producer.After(m.Mark);
        var at = -1;
        for (var i = 0; i < entries.Count && at < 0; i++)
            if (entries[i].Role == "user" && Same(entries[i].Text, m.Text)) at = i;
        if (at < 0) return (false, null);
        var parts = new List<string>();
        for (var i = at + 1; i < entries.Count; i++)
        {
            if (entries[i].Role != "assistant") continue;
            // A message folded into a running turn is answered by the reply whose chain runs through it, not the first after it.
            if (entries[i].Owner is { } owner && owner != entries[at].Position) continue;
            if (entries[i].Text.Length > 0) parts.Add(entries[i].Text);
            if (entries[i].EndsTurn) return (true, string.Join("\n\n", parts));
        }
        return (true, null);
    }

    /// <summary>Whether a transcript text is the message, whatever line ends or outer white space the producer's side gave it.</summary>
    static bool Same(string transcript, string message) => Plain(transcript) == Plain(message);

    static string Plain(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    void Print(ChatRecord m, string answer)
    {
        Show($"producer [{m.Id}]:\n{Escaped(answer)}\n\n");
        Put(m with { State = ChatState.Printed });
    }

    /// <summary>Every control character but line feed and tab as its U+XXXX escape, so no answer drives the pane's terminal.</summary>
    static string Escaped(string text)
    {
        var shown = new StringBuilder(text.Length);
        foreach (var c in text)
            if (char.IsControl(c) && c is not '\n' and not '\t') shown.Append($"U+{(int)c:X4}");
            else shown.Append(c);
        return shown.ToString();
    }

    /// <summary>Text on one line, its line breaks as spaces and other control characters escaped.</summary>
    static string Line(string text) => Escaped(string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));

    void Say(long? id, string reason) => Show((id is null ? "nst: " : $"nst: message {id}: ") + Line(reason) + "\n");

    void Show(string text)
    {
        try { pane.Write(text); }
        catch (IOException e) { throw new PaneClosed(e); }
    }

    ChatRecord Put(ChatRecord m)
    {
        journal.Put(m);
        return m;
    }

    [NstAction("chat", "run the chat window in this terminal: each message typed goes to the producer agent of the agents' session, and its answer prints here")]
    public static int Open(TextWriter output)
    {
        if (Unsupported() is { } why) { output.WriteLine("nst: " + why); return 1; }
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            output.WriteLine("nst: the chat window runs in a terminal, such as the chat tab nst up opens");
            return 1;
        }
        var machine = Settings.Machine();
        var session = AgentPanes.SessionName(AgentPanes.WorkFolder(machine, Environment.CurrentDirectory));
        var link = new HerdrProducer(Herdr.Pinned(), session, AgentFiles.Of(machine));
        var journal = new ChatJournal(Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, session + ".chat.json"));
        var limits = ChatLimits.Configured();
        // One window per session, so two never send the same journaled message.
        using var one = new Mutex(false, @"Global\" + session + ".chat");
        try { if (!one.WaitOne(0)) { output.WriteLine($"nst: another chat window runs for the agents' session {session}"); return 1; } }
        catch (AbandonedMutexException) { }
        var (inCode, outCode) = (Console.InputEncoding, Console.OutputEncoding);
        try
        {
            Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var console = ChatConsole.Standard();
            new ChatWindow(console, link, journal, limits).Run();
            return 0;
        }
        finally
        {
            (Console.InputEncoding, Console.OutputEncoding) = (inCode, outCode);
            one.ReleaseMutex();
        }
    }
}
