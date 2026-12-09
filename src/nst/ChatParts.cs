using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The chat window's limits: the longest message, the waits for a delivery and an answer, the failed sends one message
/// gets before it is Unsent, and the answers to one message that may be held back before it ends Refused.</summary>
public sealed record ChatLimits(int MessageMax, int DeliveryMs, int AnswerMs, int SendTries, int AnswerTries)
{
    /// <summary>The limits Directory.Build.props sets.</summary>
    public static ChatLimits Configured() =>
        new(Settings.Positive("ChatMessageMax"), Settings.Positive("ChatDeliveryMs"), Settings.Positive("ChatAnswerMs"), Settings.Positive("ChatSendTries"),
            Settings.Positive("ChatAnswerTries"));
}

/// <summary>Where a journaled message got to; Printed, Unanswered, Unsent and Unknown end it, and Refused ends it once
/// ChatAnswerTries answers to it were held back.</summary>
public enum ChatState { Typed, Sent, Delivered, Printed, Unanswered, Unsent, Unknown, Refused }

/// <summary>One accepted message in the journal: its id, its text, its state, the transcript position it was sent after, why it
/// ended badly, the producer's session whose transcript that position is in, when it was typed, and how many answers to it were held back.</summary>
/// <remarks>A Mark is journaled before each agent prompt call, so one below zero means no send was tried yet; a null Session is a mark from
/// before the journal kept sessions, and a null At a message from before the journal kept times. Once Held is above zero, what is
/// sent for the message is the window's line asking the producer to answer it again, not his text.</remarks>
public sealed record ChatRecord(long Id, string Text, ChatState State, long Mark, string? Reason = null, string? Session = null,
    DateTimeOffset? At = null, int Held = 0);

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
/// <param name="file">The journal's path.</param>
/// <param name="moveRefused">Called each time the file system refuses Put's move of the new file over the journal and
/// Put is about to wait and try again; a test releases a reader on it. nst itself passes none.</param>
public sealed class ChatJournal(string file, Action? moveRefused = null)
{
    /// <summary>The chat journal of the agents' session, next to the machine file.</summary>
    public static string Of(string session) => Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, session + ".chat.json");

    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>How many times Put tries to move the new file over the journal, and how long it waits between tries.</summary>
    const int MoveTries = 20, MoveWaitMs = 10;

    /// <summary>Every message in the journal, in id order.</summary>
    public IReadOnlyList<ChatRecord> Records()
    {
        if (!File.Exists(file)) return [];
        try
        {
            // Shared for writing and delete, so a reader in another process (nst order) does not block Put's replace of the file.
            string text;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Utf8))
                text = reader.ReadToEnd();
            if ((Settings.Json(text) as JsonObject)?["messages"] is not JsonArray messages)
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
            // Another process (nst order) may be reading the journal for a moment; Windows refuses to replace an open file.
            for (var tries = 1; ; tries++)
            {
                try { File.Move(next, file, overwrite: true); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < MoveTries) { moveRefused?.Invoke(); Thread.Sleep(MoveWaitMs); }
            }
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
        if (r.At is { } at) node["at"] = at.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        if (r.Held > 0) node["held"] = r.Held;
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
        DateTimeOffset? at = (node as JsonObject)?["at"] is not null
            ? DateTimeOffset.ParseExact(Field<string>("at"), "o", System.Globalization.CultureInfo.InvariantCulture) : null;
        var held = (node as JsonObject)?["held"] is not null ? Field<int>("held") : 0;
        if (held < 0) throw new InvalidOperationException($"a message has the negative held count {held}");
        return new(Field<long>("id"), Field<string>("text"), parsed, Field<long>("mark"), reason, session, at, held);
    }
}
