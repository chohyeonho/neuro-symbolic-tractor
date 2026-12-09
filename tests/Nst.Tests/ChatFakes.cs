using System.Text;

namespace Nst.Tests;

/// <summary>A scripted chat pane: the lines it types, everything written to it, and a close after so many characters.</summary>
sealed class FakePane(params string[] lines) : IChatPane
{
    /// <summary>A line that reads as bytes that are not UTF-8.</summary>
    public const string Unreadable = "\uffff unreadable";

    readonly Queue<string> typed = new(lines);

    bool closed;

    public StringBuilder Shown { get; } = new();

    /// <summary>When set, the pane takes this many characters in all, then closes.</summary>
    public int? CloseAfterChars { get; init; }

    /// <summary>Runs after each write has reached the pane.</summary>
    public Action<string>? AfterWrite { get; init; }

    /// <summary>How long input goes on, typing nothing, after the last line, as an owner who has not typed yet.</summary>
    public int HoldMs { get; init; }

    /// <summary>The longest a hold on HoldUntil waits before it ends input anyway.</summary>
    public const int HoldFailsafeMs = 30_000;

    /// <summary>When set, input goes on, typing nothing, after the last line until Done holds, as an owner who has not typed
    /// while the window works; so the hold ends on what the window did, never on how fast it did it. Done is asked from the
    /// window's input thread, so it reads only state that is safe to read from there.</summary>
    public (string What, Func<bool> Done)? HoldUntil { get; init; }

    /// <summary>Why a hold on HoldUntil ended without Done holding, or null when it held or there was none.</summary>
    public string? HoldFailure { get; private set; }

    /// <summary>When set, a read after the last line throws, as a console whose input broke.</summary>
    public bool ReadFails { get; init; }

    public string? ReadLine()
    {
        if (!typed.TryDequeue(out var line))
        {
            if (ReadFails) throw new IOException("the handle is invalid");
            if (HoldMs > 0) Thread.Sleep(HoldMs);
            if (HoldUntil is { } hold && !Wait.Until(hold.Done, HoldFailsafeMs, stepMs: 5))
                HoldFailure = $"input was held {HoldFailsafeMs} ms, and {hold.What} did not happen in that time";
            return null;
        }
        return line == Unreadable ? throw new InvalidOperationException("the line holds bytes that are not UTF-8") : line;
    }

    public void Write(string text)
    {
        if (closed) throw new IOException("the pane is closed");
        if (CloseAfterChars is { } most && Shown.Length + text.Length > most)
        {
            Shown.Append(text, 0, most - Shown.Length);
            closed = true;
            throw new IOException("the pane closed");
        }
        Shown.Append(text);
        AfterWrite?.Invoke(text);
    }
}

/// <summary>A producer agent in memory: a transcript, and switches that make each step fail.</summary>
sealed class FakeProducer : IProducerLink
{
    readonly List<TranscriptEntry> transcript = [];

    /// <summary>A message the producer took that reaches its transcript only after so many more reads of it.</summary>
    (string Text, int Reads)? landing;

    volatile bool landed;

    /// <summary>Every text Send was handed, in order, the failed sends among them.</summary>
    public List<string> Sends { get; } = [];

    public Func<string, string> Answer { get; set; } = text => "answer: " + text;

    public Action<string>? OnSend { get; set; }

    /// <summary>Runs once a send has returned, as herdr answering that it wrote the prompt.</summary>
    public Action<string>? AfterSend { get; set; }

    /// <summary>Runs at the start of every call the window makes.</summary>
    public Action? OnCall { get; set; }

    /// <summary>When above zero, a successful send reaches the transcript only after this many reads of it, as an agent
    /// busy with a turn writes a prompt it took later.</summary>
    public int LagReads { get; set; }

    /// <summary>Running answers false this many times first.</summary>
    public int DownFor { get; set; }

    /// <summary>Running answers false until this is cleared.</summary>
    public bool Down { get; set; }

    /// <summary>This many sends fail.</summary>
    public int FailSends { get; set; }

    /// <summary>A failing send still reaches the transcript.</summary>
    public bool QueueFailed { get; set; }

    /// <summary>After a failing send, Running answers false this many times.</summary>
    public int DownAfterFailedSend { get; set; }

    /// <summary>This many successful sends never reach the transcript, as a prompt the agent lost when it stopped.</summary>
    public int LoseSends { get; set; }

    /// <summary>Messages reach the transcript, but no answer comes.</summary>
    public bool Silent { get; set; }

    /// <summary>The next message reaches the transcript, then the producer stops before it answers.</summary>
    public bool CrashOnDelivery { get; set; }

    /// <summary>Every call throws SessionGone.</summary>
    public bool Gone { get; set; }

    /// <summary>The agent session the producer runs, whose transcript this is.</summary>
    public string? Session { get; set; } = "a";

    /// <summary>When set while Session is null, the session the producer is found in by the first Running that answers true;
    /// until then a read of the transcript looks for the producer first, as HerdrProducer does.</summary>
    public string? FoundAs { get; set; }

    /// <summary>How many user entries in the transcript hold text.</summary>
    public int Delivered(string text) => transcript.Count(e => e.Role == "user" && e.Text == text);

    void Present()
    {
        if (Gone) throw new SessionGone("the agents' session is gone");
        OnCall?.Invoke();
    }

    /// <summary>The producer comes back in another agent session, whose transcript starts empty.</summary>
    public void Switch(string session)
    {
        Session = session;
        transcript.Clear();
        landing = null;
    }

    /// <summary>Puts text in the transcript, as Record does, after reads more reads of it.</summary>
    public void Land(string text, int reads)
    {
        landing = (text, reads);
        landed = false;
    }

    /// <summary>Whether the read that puts the message Land was given in the transcript has happened. That read returns the
    /// message and its answer together, so the window has the answer before it next looks at its input. Safe to ask from
    /// any thread.</summary>
    public bool Landed => landed;

    public bool Running()
    {
        Present();
        if (DownFor > 0) { DownFor--; return false; }
        if (Down) return false;
        if (Session is null && FoundAs is { } found) Session = found;
        return true;
    }

    /// <summary>Whether the transcript can be read: a producer not yet found is looked for first.</summary>
    bool Found() => Session is not null || FoundAs is null || Running();

    public void Send(string text)
    {
        Present();
        OnSend?.Invoke(text);
        Sends.Add(text);
        if (FailSends > 0)
        {
            FailSends--;
            if (QueueFailed) Record(text);
            DownFor += DownAfterFailedSend;
            throw new InvalidOperationException("herdr agent prompt: exit 1 timeout");
        }
        if (LoseSends > 0) LoseSends--;
        else if (LagReads > 0) Land(text, LagReads);
        else Record(text);
        AfterSend?.Invoke(text);
    }

    /// <summary>Puts text in the transcript as the owner's message and, unless silent or crashing, the answer after it.</summary>
    public void Record(string text)
    {
        var at = transcript.Count;
        transcript.Add(new(at, "user", StrayKeys + text, false));
        if (CrashOnDelivery) { CrashOnDelivery = false; Down = true; return; }
        if (Silent) return;
        for (var i = 0; i < ToolSteps; i++) transcript.Add(new(transcript.Count, "assistant", "", false, at));
        Reply(Answer(text), ToolSteps > 0 ? at : null);
    }

    /// <summary>Keys that stood in the producer's input line before each message, which its transcript then holds in front of it.</summary>
    public string StrayKeys { get; set; } = "";

    /// <summary>How many tool steps, replies that do not end the turn, come before each answer.</summary>
    public int ToolSteps { get; set; }

    /// <summary>Puts an answer that ends the producer's turn in the transcript.</summary>
    public void Reply(string answer, long? owner = null) => transcript.Add(new(transcript.Count, "assistant", answer, true, owner));

    public long End()
    {
        Present();
        return Found() ? transcript.Count : 0;
    }

    public IReadOnlyList<TranscriptEntry> After(long position)
    {
        Present();
        if (!Found()) return [];
        if (landing is { } l)
        {
            landing = l.Reads <= 1 ? null : (l.Text, l.Reads - 1);
            if (landing is null)
            {
                Record(l.Text);
                landed = true;
            }
        }
        return transcript.Skip((int)position).ToList();
    }
}

/// <summary>The chat window's process dying at one point of its work: thrown by a fake, it is caught nowhere in the window, so
/// nothing after that point runs and the journal on disk is all the next start has.</summary>
sealed class Died() : Exception("the chat window's process died here");
