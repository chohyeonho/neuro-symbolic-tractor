using System.Collections.Concurrent;
using System.Text;

namespace Nst;

/// <summary>The chat window: sends each message typed in the pane to the producer and prints the answer in the same pane.</summary>
/// <remarks>time gives the time each message is typed at; the system clock when none is given.</remarks>
public sealed partial class ChatWindow(IChatPane pane, IProducerLink producer, ChatJournal journal, ChatLimits limits, IReplyCheck? check = null, TimeProvider? time = null)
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
                open.AddRange(records.Where(r => r.State is ChatState.Typed or ChatState.Sent or ChatState.Delivered || Owed(r) && r.State == ChatState.Refused));
                Read();
                while (true)
                {
                    if (open.Count > 0)
                    {
                        // Late may queue a held-back message ahead of this one, so this one is removed by itself.
                        var m = open[0];
                        if (!Process(m)) return;
                        open.Remove(m);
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
        var record = new ChatRecord(nextId++, message, ChatState.Typed, -1, At: (time ?? TimeProvider.System).GetLocalNow());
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
        var deliver = m.State is ChatState.Typed or ChatState.Refused;
        while (true)
        {
            if (deliver)
            {
                // A held-back message is asked again only once every earlier one is answered, so lines close oldest first.
                if (m.State == ChatState.Refused && !EarlierAnswered(m)) { late.Add(m); return true; }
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
            try { producer.Send(Outgoing(m)); }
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

    /// <summary>Waits for m's answer and prints it; null once m ended or waited its limit, or m again when it must be delivered anew
    /// or its answer was held back and the producer is to be asked again.</summary>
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
            if (answer is not null) { Late(); return Print(m, answer); }
            if (!producer.Running())
            {
                (seen, answer) = Look(m);
                if (seen && m.State != ChatState.Delivered) m = Put(m with { State = ChatState.Delivered });
                if (answer is not null) { Late(); return Print(m, answer); }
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

    /// <summary>Prints the answer to m and returns null, or in its place prints why it is held back: an earlier message of his is
    /// still unanswered, or the check refused it. A held-back m stays open and is returned, Refused, to be asked again, until
    /// ChatAnswerTries answers to it were held back; then it ends Refused and null is returned.</summary>
    ChatRecord? Print(ChatRecord m, string answer)
    {
        if ((Unanswered(m) is { } earlier ? OpenBefore(earlier) : check?.Refusal(m.Text, answer)) is { } refused)
        {
            var held = m.Held + 1;
            if (held >= limits.AnswerTries)
            {
                var reason = $"{refused}; {held} answers to it were held back, so it is not asked again";
                Say(m.Id, reason);
                Put(m with { State = ChatState.Refused, Reason = reason, Held = held });
                return null;
            }
            Say(m.Id, $"{refused}; it stays open and the producer is asked to answer it again");
            return Put(m with { State = ChatState.Refused, Reason = refused, Mark = -1, Held = held });
        }
        Show($"producer [{m.Id}]:\n{Escaped(answer)}\n\n");
        Put(m with { State = ChatState.Printed });
        return null;
    }

    /// <summary>Whether r is a message of his the producer took or is taking and still owes an answer that went out: sent, in
    /// its transcript, or held back and still to be asked again.</summary>
    bool Owed(ChatRecord r) =>
        r.State is ChatState.Sent or ChatState.Delivered
        || r.State == ChatState.Typed && (r.Mark >= 0 || r.Held > 0)
        || r.State == ChatState.Refused && r.Held > 0 && r.Held < limits.AnswerTries;

    /// <summary>The oldest message before m that is still owed an answer, or null.</summary>
    ChatRecord? Unanswered(ChatRecord m) => journal.Records().FirstOrDefault(r => r.Id < m.Id && Owed(r));

    bool EarlierAnswered(ChatRecord m) => Unanswered(m) is null;

    /// <summary>Why an answer is held back while his earlier message is still owed one: it names that message and its time.</summary>
    static string OpenBefore(ChatRecord earlier) =>
        $"the answer is held back: his message {earlier.Id}{Minute(earlier)} \"{Line(earlier.Text)}\" is still open, and his messages are answered oldest first";

    /// <summary>" of HH:mm", the minute m was typed, or nothing for a message journaled before times were kept.</summary>
    static string Minute(ChatRecord m) => m.At is { } at ? " of " + at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>The start of the window's line asking the producer to answer message m again.</summary>
    static string AskedAgain(ChatRecord m) => $"nst: message {m.Id} is still open:";

    /// <summary>What is sent for m: his text, or once an answer to it was held back, the line asking the producer to answer it
    /// again, cut to ChatMessageMax.</summary>
    string Outgoing(ChatRecord m)
    {
        if (m.Held == 0) return m.Text;
        var text = $"{AskedAgain(m)} his message{Minute(m)} \"{m.Text}\" has had no answer go out to him. Your last answer to it was held back: "
            + $"{m.Reason}. Answer his message again.";
        if (text.Length <= limits.MessageMax) return text;
        var cut = limits.MessageMax;
        if (char.IsHighSurrogate(text[cut - 1])) cut--;
        return text[..cut];
    }

    /// <summary>Every control character but line feed and tab as its U+XXXX escape, so no answer drives the pane's terminal.</summary>
    internal static string Escaped(string text)
    {
        var shown = new StringBuilder(text.Length);
        foreach (var c in text)
            if (char.IsControl(c) && c is not '\n' and not '\t') shown.Append($"U+{(int)c:X4}");
            else shown.Append(c);
        return shown.ToString();
    }

    /// <summary>Text on one line, its line breaks as spaces and other control characters escaped.</summary>
    internal static string Line(string text) => Escaped(string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));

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

    [NstAction("chat", "run the chat window in this terminal: each message typed goes to the producer agent of the agents' session, and its answer prints here; beside it, the handoff hands nst order's work orders to consumer tabs and prints their lines here")]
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
        var (herdr, files) = (Herdr.Pinned(), AgentFiles.Of(machine));
        var link = new HerdrAgent(herdr, session, AgentPanes.ProducerTab, files);
        var journal = new ChatJournal(ChatJournal.Of(session));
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
            // Each answer is held against his lines the hippocampus recalls for it before it prints (contracts/said-vs-answer.md).
            using var lines = new HippocampusLines(new EpisodeStore(), new Store(), () => new Embedder());
            var said = new SaidCheck(lines, Jev.Configured(), SaidCheck.Floor());
            // The handoff prints its order lines in the same pane, so both write through one lock.
            var pane = new LockedPane(console);
            var handoff = HandoffLoop.Over(pane, herdr, session, machine, files);
            handoff.Start();
            try { new ChatWindow(pane, link, journal, limits, said).Run(); }
            finally { handoff.Stop(); }
            return 0;
        }
        finally
        {
            (Console.InputEncoding, Console.OutputEncoding) = (inCode, outCode);
            one.ReleaseMutex();
        }
    }
}
