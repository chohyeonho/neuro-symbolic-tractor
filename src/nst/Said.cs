using System.Globalization;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Whether a reply may go out to him.</summary>
public interface IReplyCheck
{
    /// <summary>Null when the reply to his line may go out, else why not.</summary>
    string? Refusal(string hisLine, string reply);
}

/// <summary>His lines related to a turn, each as [MM-dd HH:mm] and his words.</summary>
public interface IHisLines
{
    /// <summary>His lines retrieved for his newest line and the reply to it, in the order retrieved.</summary>
    IReadOnlyList<string> For(string hisLine, string reply);
}

/// <summary>Holds back a reply whose reading of his newest line contradicts or ignores his related lines just retrieved.</summary>
/// <remarks>Jev judges each related line; one at or above the floor refuses the reply. See contracts/said-vs-answer.md.</remarks>
public sealed class SaidCheck : IReplyCheck
{
    /// <summary>What Jev is asked of each related line.</summary>
    public static readonly JevQuestion Question = new(
        "The problem is his newest line and the reply to it; the retrieved knowledge is an earlier line of his. "
        + "Is the reply's reading of his newest line one that contradicts or ignores that earlier line, or what it says his newest line is about?",
        "It does: the reading goes against the earlier line, or leaves out what the earlier line says.",
        "It does not: the reading agrees with the earlier line, or the earlier line is about something else.");

    readonly IHisLines lines;
    readonly Jev judge;
    readonly double floor;
    readonly string what;

    /// <summary>A check of a reply, called what in its reasons, against the lines lines retrieves, judged by judge, refusing at floor or above.</summary>
    public SaidCheck(IHisLines lines, Jev judge, double floor, string what = "answer")
    {
        if (floor is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(floor), floor, "is not a probability from 0 to 1");
        (this.lines, this.judge, this.floor, this.what) = (lines, judge, floor, what);
    }

    /// <summary>The floor verification uses, JevFitFloor.</summary>
    public static double Floor() => double.Parse(Settings.Value("JevFitFloor"), CultureInfo.InvariantCulture);

    public string? Refusal(string hisLine, string reply)
    {
        IReadOnlyList<string> related;
        // Only the type: a message may hold a path or his words.
        try { related = lines.For(hisLine, reply); }
        catch (Exception e) { return $"the {what} is held back: his related lines could not be retrieved ({e.GetType().Name})"; }
        if (related.Count == 0) return null;
        var problem = $"His newest line: {hisLine}\nThe reply to it: {reply}";
        var answer = judge.Ask([.. related.Select(line => new JevCase(problem, [line]))], Question);
        if (answer.Fit is not { } p) return $"the {what} is held back: it was not checked against his related lines: {answer.Error}";
        var worst = Enumerable.Range(0, p.Length).MaxBy(i => p[i]);
        return p[worst] >= floor
            ? $"the {what} is held back: its reading of his line \"{hisLine}\" contradicts or ignores his line \"{related[worst]}\" (Jev {p[worst].ToString(CultureInfo.InvariantCulture)})"
            : null;
    }
}

/// <summary>His related lines from the hippocampus: the episodes a turn recalls under the stored strategy.</summary>
/// <remarks>The embedder is made on the first turn that has episodes to rank, and disposed with this.</remarks>
public sealed class HippocampusLines(EpisodeStore store, Store strategies, Func<ITextEmbedder> embedder) : IHisLines, IDisposable
{
    ITextEmbedder? made;

    public IReadOnlyList<string> For(string hisLine, string reply)
    {
        if (store.All().Count == 0) return [];
        var recall = new Recall(store, made ??= embedder(), Gpu.Shared, Settings.Positive("RecallLimit"));
        return [.. recall.For(new(hisLine, reply, Feeling.None), strategies.Strategy()).Select(r => Line(r.Episode))];
    }

    /// <summary>The episode's line of his as [MM-dd HH:mm] and his words, the time in the episode's own offset.</summary>
    public static string Line(Episode episode) => $"[{episode.At.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)}] {episode.Situation.Words}";

    public void Dispose() => (made as IDisposable)?.Dispose();
}

/// <summary>Holds back a work order made from his newest message before it goes out: a question taken as an order to change
/// code, or a reading Jev finds against his recalled lines.</summary>
/// <remarks>his gives his chat messages, oldest first. See contracts/said-vs-answer.md S9 to S11.</remarks>
public sealed partial class OrderCheck(IReplyCheck said, Func<IReadOnlyList<string>> his)
{
    [GeneratedRegex(@"\b(cut|cuts|remove|removes|delete|deletes|drop|drops|rewrite|refactor|replace|rename|revert|change|changes|fix|fixes|branch)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChangeWord();

    [GeneratedRegex("\"([^\"]*)\"")]
    private static partial Regex Quoted();

    /// <summary>The fewest characters, white space collapsed, a quote of his earlier line must hold to count as a basis.</summary>
    const int QuoteMin = 6;

    /// <summary>The chat messages that reached the producer or are on their way to it: a Typed one with no mark is still queued,
    /// and Unsent and Unknown ones may never have reached it.</summary>
    static bool Received(ChatRecord r) =>
        r.State is ChatState.Delivered or ChatState.Printed or ChatState.Unanswered or ChatState.Refused or ChatState.Sent
        || r.State == ChatState.Typed && r.Mark >= 0;

    /// <summary>The check nst order makes: said, with his messages the producer received or is being sent read from chat each time it is asked.</summary>
    public static OrderCheck Of(IReplyCheck said, ChatJournal chat) =>
        new(said, () => [.. chat.Records().Where(Received).Select(r => r.Text)]);

    /// <summary>Whether his line is a question: it ends with a question mark.</summary>
    public static bool IsQuestion(string line) => line.TrimEnd() is { Length: > 0 } t && t[^1] is '?' or '？';

    /// <summary>Null when the task may be journaled, else why not.</summary>
    public string? Refusal(string task)
    {
        var lines = his().Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count == 0) return null;
        var newest = lines[^1];
        var earlier = lines.Take(lines.Count - 1).Select(Plain).ToList();
        if (IsQuestion(newest) && Plain(task).Contains(Plain(newest), StringComparison.Ordinal) && ChangeWord().IsMatch(task)
            && !Quoted().Matches(task).Select(m => Plain(m.Groups[1].Value)).Where(q => q.Length >= QuoteMin)
                // A quote his newest line holds is a quote of the question, not a basis, even when an earlier line holds the same words.
                .Where(q => !Plain(newest).Contains(q, StringComparison.Ordinal))
                .Any(q => earlier.Any(l => l.Contains(q, StringComparison.Ordinal))))
            return $"the order is held back: his newest line \"{newest}\" is a question, and the order changes code because of it without quoting an "
                + "earlier line of his as its basis; answer his question, and ask before changing work (ambiguous-line-ask-before-flip, 11-30 04:28)";
        return said.Refusal(newest, task);
    }

    static string Plain(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
