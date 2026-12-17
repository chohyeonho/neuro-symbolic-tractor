using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The lines of his the producer has not answered yet, read from a chat window folder: nst's own beside the machine file,
/// or any folder kept in the same shape, one JSON file per message under msgs named by the UTC nanoseconds it was posted at.</summary>
/// <remarks>A line of his counts as read only once the producer answers it: an answer of the producer's posted after it names its
/// time, as 12:09, 12:09:06 or 12시 9분. A wait that printed it, or a list that showed it, counts for nothing, so a line whose
/// printout was thrown away stays in front of the producer until it is answered. A line of his is one posted as kind in, as nst's
/// chat input posts it, or addressed to the producer; an answer is one posted as kind out under the producer's word.</remarks>
public static partial class HisLines
{
    /// <summary>The producer's word in the chat, as the owner calls it and as its answers are posted under.</summary>
    public const string Producer = "생산";

    /// <summary>One message of the window: when it was posted, its kind, who wrote it, to whom, and its text.</summary>
    public sealed record Message(string Id, DateTime At, string Kind, string Who, string? To, string Text)
    {
        /// <summary>Whether it is a line of his to the producer: posted as kind in, as nst's chat input posts it, or addressed to the
        /// producer, and never written by the producer, as skim's window keeps the producer's orders to consumers as kind in too.</summary>
        public bool His => !Who.StartsWith(Producer, StringComparison.Ordinal) && (Kind == "in" || (To == Producer && Kind != "out"));

        /// <summary>Whether it is an answer of the producer's.</summary>
        public bool Answer => Kind == "out" && Who == Producer;
    }

    /// <summary>The window folder of the agents' session that this folder's Home runs, nst's own.</summary>
    public static string Own(string folder) => WindowLedger.Folder(AgentPanes.SessionName(AgentPanes.Home(Settings.Machine(), folder)));

    /// <summary>The whole messages of window posted from from on, oldest first; a file still being written is left out. hisOnly
    /// leaves unopened every file whose name gives a kind no line of his has: out, mark, report and mail.</summary>
    public static List<Message> Since(string window, DateTime from, bool hisOnly = false)
    {
        var msgs = Path.Combine(window, "msgs");
        var found = new List<Message>();
        if (!Directory.Exists(msgs)) return found;
        // Names sort by the time they were posted, so the files before from are never opened.
        var cut = ((from.ToUniversalTime().Ticks - DateTime.UnixEpoch.Ticks) * 100).ToString("D20", CultureInfo.InvariantCulture);
        foreach (var name in Directory.EnumerateFiles(msgs, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => string.CompareOrdinal(n, cut) >= 0 && !(hisOnly && n.Split('-') is [_, "out" or "mark" or "report" or "mail", ..])).Order(StringComparer.Ordinal))
        {
            JsonObject? m;
            try { m = JsonNode.Parse(File.ReadAllText(Path.Combine(msgs, name + ".json"))) as JsonObject; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { continue; }
            if (m is null || !DateTime.TryParseExact((string?)m["at"], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            found.Add(new(name, at, (string?)m["kind"] ?? "", (string?)m["who"] ?? "", (string?)m["to"], (string?)m["text"] ?? ""));
        }
        return found;
    }

    /// <summary>The lines of his posted from from on that no answer of the producer's has named, oldest first, as of now: an answer
    /// posted after now is not counted, so the list can be taken as it stood at any time.</summary>
    public static List<Message> Unanswered(string window, DateTime from, DateTime now)
    {
        // Answers name lines up to a day back, so the lines are read from a day before from, and listed only from from on.
        var all = Since(window, from.AddDays(-1)).Where(m => m.At <= now).ToList();
        var his = all.Where(m => m.His).ToList();
        var answered = new HashSet<string>(StringComparer.Ordinal);
        var minutesUntil = MinuteAnswersUntil();
        foreach (var answer in all.Where(m => m.Answer))
            foreach (var (hours, minute, second) in Named(answer.Text))
            {
                // A time without its second names no line, unless the answer is one of the old ones the ledger keeps as they were.
                if (second is null && answer.At >= minutesUntil) continue;
                var named = his.Where(h => h.At <= answer.At && hours.Contains(h.At.Hour) && h.At.Minute == minute && (second is null || h.At.Second == second)).ToList();
                if (named.Count == 0) continue;
                // A time names the lines of the latest day it fits, not yesterday's line at the same minute.
                var day = named.Max(h => h.At.Date);
                foreach (var h in named.Where(h => h.At.Date == day)) answered.Add(h.Id);
            }
        return [.. his.Where(h => h.At >= from && !answered.Contains(h.Id))];
    }

    /// <summary>The lines of his not answered yet, from a day back to now, that text would answer: each whose full time, second
    /// and all, text names, of the latest day it fits, as Unanswered counts them; say refuses a text naming more than one, so each
    /// line of his gets its own answer.</summary>
    static List<Message> WouldAnswer(string window, string text, DateTime now)
    {
        var open = Unanswered(window, now.AddDays(-1), now);
        var hit = new List<Message>();
        foreach (var (hours, minute, second) in Named(text))
        {
            if (second is null) continue;
            var named = open.Where(h => hours.Contains(h.At.Hour) && h.At.Minute == minute && h.At.Second == second).ToList();
            if (named.Count == 0) continue;
            var day = named.Max(h => h.At.Date);
            hit.AddRange(named.Where(h => h.At.Date == day && !hit.Contains(h)));
        }
        return hit;
    }

    /// <summary>Until when an answer naming only HH:MM still answers every line of his in that minute, as the MinuteAnswersUntil
    /// setting says; from then on an answer names a line only by its full HH:MM:SS.</summary>
    static DateTime MinuteAnswersUntil() =>
        DateTime.TryParseExact(Settings.Value("MinuteAnswersUntil"), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until)
            ? until
            : throw new InvalidOperationException("MinuteAnswersUntil in Directory.Build.props is not yyyy-MM-dd HH:mm:ss");

    /// <summary>The times text names, each as the hours it may mean (3시 may be 15:00), its minute, and its second when given.</summary>
    static IEnumerable<(int[] Hours, int Minute, int? Second)> Named(string text)
    {
        foreach (var regex in new[] { Clock(), Spoken() })
            foreach (Match m in regex.Matches(text))
            {
                var hour = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
                int? second = m.Groups["s"].Success ? int.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture) : null;
                yield return (hour < 12 ? [hour, hour + 12] : [hour], int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture), second);
            }
    }

    [GeneratedRegex(@"(?<![\d:])(?<h>[01]?\d|2[0-3]):(?<m>[0-5]\d)(?::(?<s>[0-5]\d))?(?![\d:])")]
    private static partial Regex Clock();

    [GeneratedRegex(@"(?<!\d)(?<h>[01]?\d|2[0-3])시\s*(?<m>[0-5]?\d)분(?:\s*(?<s>[0-5]?\d)초)?")]
    private static partial Regex Spoken();

    /// <summary>Since when lines of his are kept in front of the producer, as the UnansweredHours setting says.</summary>
    static DateTime From(DateTime now) => now.AddHours(-Settings.Positive("UnansweredHours"));

    /// <summary>Each line of his in window no answer has named, verbatim with its time, oldest first and the newest last, under one
    /// head line; empty when every one has an answer. What does not fit in max characters is left out from the oldest, and the head
    /// names the time of each line left out, so none goes missing without a word.</summary>
    public static string Block(string window, DateTime now, int max = int.MaxValue, bool rules = false)
    {
        var open = Unanswered(window, From(now), now);
        if (open.Count == 0) return "";
        // With rules, each line carries under it the lines of nst's own rule notes its words name, the theory that bears on it.
        var notes = rules ? Recall.OwnRuleLines() : [];
        var shown = open.Select(h => Shown(h) + (rules ? Theory(h.Text, notes) : "")).ToList();
        var left = 0;
        while (left < shown.Count - 1 && shown.Skip(left).Sum(s => s.Length + 1) > max) left++;
        var head = new StringBuilder($"Lines of his no answer of yours has named yet, oldest first; each gets its own say, which names its full time at the start of the answer, as {open[^1].At:HH:mm:ss}, and stays here until then; a say naming more than one of them is refused and posts nothing, and a time without its second names none:\n");
        if (left > 0) head.Append($"(left out here for length, also unanswered: {string.Join(", ", open.Take(left).Select(h => h.At.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)))})\n");
        return head + string.Join("\n", shown.Skip(left)) + "\n";
    }

    /// <summary>The block a session's tool results start with, as of now; a window that cannot be read says so, so the turn goes on.</summary>
    public static string Heard(string window)
    {
        try { return Block(window, DateTime.Now, HeardChars) + Corrections.Block(window); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"nst could not read the lines of his in {window}: {e.Message}\n";
        }
    }

    /// <summary>The most characters of his unanswered lines a round's results start with.</summary>
    const int HeardChars = 8000;

    /// <summary>A line of his as the block shows it: its time, and its text whole, each further line of it indented.</summary>
    static string Shown(Message h) =>
        $"[{h.At:yyyy-MM-dd HH:mm:ss}] " + string.Join("\n  ", h.Text.ReplaceLineEndings("\n").Split('\n'));

    /// <summary>The lines of nst's own rule notes that text names, as recall ranks them, each indented under his line with where it
    /// stands; empty when none names a word of it.</summary>
    static string Theory(string text, List<PointLine> notes) =>
        string.Concat(Recall.Points(text, notes, Settings.Positive("TheoryLimit"), least: 1).Select(r => $"\n    theory ({Path.GetFileName(r.Where.Split(", under ")[0])}): {r.Text}"));

    /// <summary>The window an action reads: the folder given, or else nst's own.</summary>
    internal static string Window(string window) => window.Length > 0 ? Path.GetFullPath(Settings.Full(window)) : Own(Environment.CurrentDirectory);

    [NstAction("lines", "print every line of his that no answer has named yet, verbatim with its time, oldest first and the newest last; a line counts as answered only when a say names its time, never when a wait or this list printed it; window, a folder, reads a chat window kept in nst's shape, such as skim's, instead of nst's own; at, as yyyy-MM-dd HH:mm:ss, lists them as they stood at that time; under each line, the lines of nst's own rule notes its words name; under them all, the corrections of his still open, as nst corrections prints them, until correction-close closes each; and under those, the entries of his decision list where he ticked an option that is not the recommendation, as work to carry out, until nst settle names that ticked key")]
    public static int Lines(TextWriter output, string window = "", string at = "")
    {
        var folder = Window(window);
        var now = DateTime.Now;
        if (at.Length > 0 && !DateTime.TryParseExact(at, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out now)) { output.WriteLine($"at {at} is not yyyy-MM-dd HH:mm:ss"); return 1; }
        var block = Block(folder, now, FileActions.MaxChars - 200, rules: true);
        output.Write(block.Length > 0 ? block : $"every line of his in {folder} from the last {Settings.Positive("UnansweredHours")} hours has an answer that names its time\n");
        output.Write(Corrections.Block(folder));
        output.Write(Decide.CarryBlock(Recall.DecisionList()));
        return 0;
    }

    [NstAction("say", "answer him in the chat window: text is posted as the producer's answer, and it answers the one line of his whose full time it names, as 12:09:06 or 12시 9분 6초, at the start of the answer; each line of his gets its own say, so a say naming more than one line of his not yet answered is refused, naming their times, and nothing is posted or kept; a time without its second answers none; it posts at once, whether or not a wait is running, and prints the id it posted under; prints every line of his still unanswered after it; window, a folder, posts to a chat window kept in nst's shape, such as skim's, instead of nst's own; when the say reports work you handed, " + Decide.DecidedInput + "; empty is none; it settles first the entries his ticks decided in his decision list, as settle-ticked does, and prints them")]
    public static int Say(TextWriter output, string text, string window = "", string decided = "")
    {
        var folder = Window(window);
        if (text.Trim().Length == 0) { output.WriteLine("say needs text"); return 1; }
        if (!Directory.Exists(Path.Combine(folder, "msgs"))) { output.WriteLine($"{folder} holds no chat window (no msgs folder)"); return 1; }
        // One say answers one line of his: a say naming several is refused before anything is kept, settled or posted.
        var several = WouldAnswer(folder, text, DateTime.Now);
        if (several.Count > 1)
        {
            output.WriteLine($"nst: this say names {several.Count} lines of his, {string.Join(" ", several.Select(h => h.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture)))}; one say answers one line, so nothing was said: answer each in its own say, naming only its full time");
            return 1;
        }
        IReadOnlyList<IReadOnlyList<string>> kept;
        try { kept = decided.Trim().Length == 0 ? [] : Decide.Keep(Decide.Parse(decided), DateTime.Now); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { output.WriteLine("nst: " + ChatWindow.Line(e.Message) + "; nothing was said"); return 1; }
        // His ticks are settled first, so no session has to remember to.
        output.Write(Decide.Swept(Recall.DecisionList(), DateTime.Now));
        var id = new WindowLedger(folder).Post("out", Producer, text);
        var block = Block(folder, DateTime.Now, FileActions.MaxChars - 200);
        output.Write(block);
        output.WriteLine($"said {id} in {folder}");
        foreach (var entry in kept) output.WriteLine("kept in his decision list:\n" + string.Join("\n", entry));
        return 0;
    }

    [NstAction("wait", "wait until a line of his comes that came after this call started, at most seconds; a say posted meanwhile, by this session or another, never ends it; then print each new line of his with its full time and what nst recall prints for it, then every line of his still unanswered, as lines does; printing them answers none, so a wait whose output is lost loses no line; window, a folder, waits on a chat window kept in nst's shape, such as skim's, instead of nst's own; once the wait ends it settles the entries his ticks decided in his decision list, as settle-ticked does, and prints them first; under his lines it prints the corrections of his still open, as nst corrections does, and then the work his ticks of an option that is not the recommendation still ask for, until nst settle names that ticked key")]
    public static int Wait(TextWriter output, string seconds = "3600", string window = "")
    {
        var folder = Window(window);
        if (!int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) || limit <= 0) { output.WriteLine($"seconds {seconds} is not a whole number above 0"); return 1; }
        var started = DateTime.Now.AddSeconds(-1);
        // Only a line of his ends the wait: the producer's own answers, posted at once by say, are not looked at.
        List<Message> New() => [.. Since(folder, started, hisOnly: true).Where(m => m.His && m.At >= started)];
        var came = Nst.Wait.Until(() => New().Count > 0, limit * 1000, 500);
        output.Write(Decide.Swept(Recall.DecisionList(), DateTime.Now, carry: false));
        if (!came) output.WriteLine($"no new line of his came within {limit} s");
        foreach (var h in came ? New() : [])
        {
            output.WriteLine("New line of his: " + Shown(h));
            Recall.Print(output, h.Text);
        }
        output.Write(Block(folder, DateTime.Now, FileActions.MaxChars - 200));
        output.Write(Corrections.Block(folder));
        output.Write(Decide.CarryBlock(Recall.DecisionList()));
        return 0;
    }
}
