using System.Collections.Concurrent;
using System.Text;

namespace Nst;

/// <summary>The chat window: sends each message typed in the pane to the producer and prints the answer in the same pane.</summary>
public sealed partial class ChatWindow(IChatPane pane, IProducerLink producer, ChatJournal journal, ChatLimits limits, IReplyCheck? check = null, PromptRecall? recall = null)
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

    /// <summary>What was handed the producer for each message, so a send tried again recalls and journals nothing twice.</summary>
    readonly Dictionary<long, string> sent = [];

    /// <summary>What the producer is handed for m: his line with the cases it recalls under it (contracts/recall-in-path.md), or
    /// his line alone when there is no recall or it fails, which the window says.</summary>
    string Sent(ChatRecord m)
    {
        if (sent.TryGetValue(m.Id, out var text)) return text;
        try { text = recall?.Under(m, producer.Session) ?? m.Text; }
        // Only the type: a message may hold a path or his words.
        catch (Exception e) when (e is not SessionGone)
        {
            Say(m.Id, $"no past cases recalled ({e.GetType().Name}); his line goes alone");
            text = m.Text;
        }
        return sent[m.Id] = text;
    }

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
            try { producer.Send(Sent(m)); }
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

    /// <summary>Prints the answer to m, or in its place the reason the check refused it; either way m ends.</summary>
    void Print(ChatRecord m, string answer)
    {
        if (check?.Refusal(m.Text, answer) is { } refused)
        {
            Say(m.Id, refused);
            Put(m with { State = ChatState.Refused, Reason = refused });
            return;
        }
        Show($"producer [{m.Id}]:\n{Escaped(answer)}\n\n");
        Put(m with { State = ChatState.Printed });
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
            // The past cases each message of his recalls go under his line in what the producer is handed (contracts/recall-in-path.md).
            using var recall = new PromptRecall(new EpisodeStore(), new Store(), () => new Embedder(), PromptJournals.Of(session));
            try { new ChatWindow(pane, link, journal, limits, said, recall).Run(); }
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
