namespace Nst;

/// <summary>The chat window's limits: the longest message, the waits for a delivery and an answer, and the sends one message gets.</summary>
public sealed record ChatLimits(int MessageMax, int DeliveryMs, int AnswerMs, int SendTries);

/// <summary>Where a journaled message got to; Printed, Unanswered and Unsent end it.</summary>
public enum ChatState { Typed, Sent, Delivered, Printed, Unanswered, Unsent }

/// <summary>One accepted message in the journal: its id, its text, its state, the transcript position it was sent after, and why it ended badly.</summary>
public sealed record ChatRecord(long Id, string Text, ChatState State, long Mark, string? Reason = null);

/// <summary>One entry of the producer's transcript: who wrote it, its text, and whether it ends the producer's turn.</summary>
public sealed record TranscriptEntry(long Position, string Role, string Text, bool EndsTurn);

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

    /// <summary>Submits text as one message; an InvalidOperationException is a failed send, which may still have been queued.</summary>
    void Send(string text);

    /// <summary>The position after the transcript's last entry.</summary>
    long End();

    /// <summary>The transcript's entries at or after position, in order.</summary>
    IReadOnlyList<TranscriptEntry> After(long position);
}

/// <summary>Turns lines typed in the chat pane into messages.</summary>
public sealed class ChatInput
{
    public ChatInput(int messageMax) => throw new NotImplementedException();

    /// <summary>Feeds one line without its line end; returns the message it completes, or null while the message continues or is blank.</summary>
    /// <remarks>A message the window cannot send is refused with an InvalidOperationException naming why.</remarks>
    public string? Feed(string line) => throw new NotImplementedException();
}

/// <summary>The real chat pane: the console's streams, read and written as UTF-8 without a byte order mark.</summary>
public sealed class ChatConsole : IChatPane
{
    public ChatConsole(Stream input, Stream output) => throw new NotImplementedException();

    public string? ReadLine() => throw new NotImplementedException();

    public void Write(string text) => throw new NotImplementedException();
}

/// <summary>The JSON file holding every accepted message and its state, replaced whole on each change.</summary>
public sealed class ChatJournal
{
    public ChatJournal(string file) => throw new NotImplementedException();

    /// <summary>Every message in the journal, in id order.</summary>
    public IReadOnlyList<ChatRecord> Records() => throw new NotImplementedException();

    /// <summary>Adds record, or replaces the one with its id.</summary>
    public void Put(ChatRecord record) => throw new NotImplementedException();
}

/// <summary>The chat window: sends each message typed in the pane to the producer and prints the answer in the same pane.</summary>
public sealed class ChatWindow
{
    public ChatWindow(IChatPane pane, IProducerLink producer, ChatJournal journal, ChatLimits limits) => throw new NotImplementedException();

    /// <summary>Null on Windows; elsewhere, why the chat window does not run.</summary>
    public static string? Unsupported() => throw new NotImplementedException();

    /// <summary>Resumes the journal's open messages, then sends each message typed until input ends, printing answers and reasons.</summary>
    /// <remarks>Returns once every open message has ended or waited its limit; returns early, without throwing, when the pane closes or the session is gone.</remarks>
    public void Run() => throw new NotImplementedException();
}
