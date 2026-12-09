namespace Nst;

/// <summary>How the chat window reads the transcript for its messages: whether each is there and its whole answer, the late
/// answers it watches, and the endings for a message whose session changed or whose send is unknown.</summary>
public sealed partial class ChatWindow
{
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
            if (answer is not null)
            {
                late.Remove(m);
                if (Print(m, answer) is { } again) late.Add(again);
            }
        }
        // A held-back message waits here while an earlier one is open, and is asked again, oldest first, once none is.
        foreach (var m in late.Where(r => r.State == ChatState.Refused).OrderBy(r => r.Id).ToList())
        {
            if (!EarlierAnswered(m)) continue;
            late.Remove(m);
            var at = open.FindIndex(r => r.Id > m.Id);
            open.Insert(at < 0 ? open.Count : at, m);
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
        // Reading may find the producer's session for the first time, so the mark is checked against it again.
        if (Moved(m)) return (false, null);
        var at = -1;
        for (var i = 0; i < entries.Count && at < 0; i++)
            if (entries[i].Role == "user" && (m.Held > 0 ? Plain(entries[i].Text).StartsWith(AskedAgain(m), StringComparison.Ordinal) : Same(entries[i].Text, m.Text))) at = i;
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
    internal static bool Same(string transcript, string message) => Plain(transcript) == Plain(message);

    static string Plain(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
}
