using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The lines of his the producer has not answered yet, read from a chat window folder: nst's own beside the machine file,
/// or any folder kept in the same shape, one JSON file per message under msgs named by the UTC nanoseconds it was posted at.</summary>
/// <remarks>A line of his counts as read only once the producer answers it: an answer is a reply to one message of his, posted with
/// that message's id as its re, as say and the chat window post it. A wait that printed it, or a list that showed it, counts for
/// nothing, so a line whose printout was thrown away stays in front of the producer until it is answered. Answers kept from before
/// replies carried re named the lines they answered by time, as 12:09:06, and are still read so, so no old line comes back. A line
/// of his is one posted as kind in, as nst's chat input posts it, or addressed to the producer; an answer is one posted as kind out
/// under the producer's word.</remarks>
public static partial class HisLines
{
    /// <summary>The producer's word in the chat, as the owner calls it and as its answers are posted under.</summary>
    public const string Producer = "생산";

    /// <summary>One message of the window: when it was posted, its kind, who wrote it, to whom, its text, and for a reply the id of
    /// the message of his it answers.</summary>
    public sealed record Message(string Id, DateTime At, string Kind, string Who, string? To, string Text, string? Re = null)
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
            found.Add(Taken(new(name, at, (string?)m["kind"] ?? "", (string?)m["who"] ?? "", (string?)m["to"], (string?)m["text"] ?? "", (string?)m["re"])));
        }
        return found;
    }

    /// <summary>A message as nst takes it from the window: a line of his with each file it names outside the places nst may read
    /// copied under Home's tmp/attachments and named by its copy, as Attachments brings it; any other message as it is.</summary>
    internal static Message Taken(Message m) => m.His ? m with { Text = Attachments.Brought(m.Text, m.At) } : m;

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
        {
            // A reply answers the one message it was posted to, and its words are never read.
            if (answer.Re is { Length: > 0 } re) { answered.Add(re); continue; }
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
        }
        return [.. his.Where(h => h.At >= from && !answered.Contains(h.Id))];
    }

    /// <summary>The message of his in window that at names, as of now: at is its full time, yyyy-MM-dd HH:mm:ss, or HH:mm:ss for the
    /// latest day a line of his was posted at that time within the last UnansweredHours and a day; of two posted in the same second,
    /// the first not yet answered, else the first. Null when no line of his was posted then.</summary>
    internal static Message? Line(string window, string at, DateTime now)
    {
        var full = DateTime.TryParseExact(at.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var when);
        var time = TimeSpan.Zero;
        if (!full && !TimeSpan.TryParseExact(at.Trim(), @"hh\:mm\:ss", CultureInfo.InvariantCulture, out time)) return null;
        var from = full ? when.AddSeconds(-1) : From(now).AddDays(-1);
        var his = Since(window, from).Where(m => m.His && m.At <= now && (full ? m.At == when : m.At.TimeOfDay == time)).ToList();
        if (his.Count == 0) return null;
        var day = his.Max(h => h.At.Date);
        var same = his.Where(h => h.At.Date == day).ToList();
        var open = Unanswered(window, same[0].At, now).Select(h => h.Id).ToHashSet(StringComparer.Ordinal);
        return same.FirstOrDefault(h => open.Contains(h.Id)) ?? same[0];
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
    /// names the time of each line left out, so none goes missing without a word. Under each line stands the say that replies to
    /// it, ready to fill: a TOOL line for nst's own window, or, when given names the window a caller such as skim passed, the
    /// command line with that window.</summary>
    public static string Block(string window, DateTime now, int max = int.MaxValue, bool rules = false, string given = "")
    {
        var open = Unanswered(window, From(now), now);
        if (open.Count == 0) return "";
        // With rules, each line carries under it the lines of nst's own rule notes its words name, the theory that bears on it.
        var notes = rules ? Recall.OwnRuleLines() : [];
        // The conversation before each line, his lines and the replies, so whoever replies sees what the line follows up on.
        var talk = Since(window, open[0].At.AddDays(-1)).Where(m => m.At <= now && (m.His || m.Answer)).ToList();
        var shown = open.Select(h => Fitted(Shown(h), Before(h, talk), "\n  reply: " + SayLine(h, given) + (rules ? Theory(h.Text, notes) : ""), max)).ToList();
        var left = 0;
        while (left < shown.Count - 1 && shown.Skip(left).Sum(s => s.Length + 1) > max) left++;
        var head = new StringBuilder("Lines of his not answered yet, oldest first; an answer is a reply to one message of his, so each line has its own say under it, which posts your reply under that line; the line stays here until its reply is posted:\n");
        if (left > 0) head.Append($"(left out here for length, also unanswered: {string.Join(", ", open.Take(left).Select(h => h.At.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)))})\n");
        return head + string.Join("\n", shown.Skip(left)) + "\n";
    }

    /// <summary>The block a session's tool results start with, as of now; a window that cannot be read says so, so the turn goes on.</summary>
    public static string Heard(string window)
    {
        try
        {
            var now = DateTime.Now;
            return GameWork.Stale(window, now) + Block(window, now, HeardChars) + Corrections.Block(window) + GameWork.Block(window, now);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"nst could not read the lines of his in {window}: {e.Message}\n";
        }
    }

    /// <summary>The most characters of his unanswered lines a round's results start with.</summary>
    const int HeardChars = 8000;

    /// <summary>A line of his as the block shows it: its time, and its text whole, each further line of it indented.</summary>
    internal static string Shown(Message h) =>
        $"[{h.At:yyyy-MM-dd HH:mm:ss}] " + string.Join("\n  ", h.Text.ReplaceLineEndings("\n").Split('\n'));

    /// <summary>The most messages of the window shown before a line of his.</summary>
    internal const int BeforeCount = 8;

    /// <summary>The most characters of one message's words shown before a line of his.</summary>
    const int BeforeWidth = 120;

    /// <summary>The messages of talk posted just before line h, his lines and the replies, at most BeforeCount, oldest first.</summary>
    static List<Message> Before(Message h, List<Message> talk)
    {
        var index = talk.FindIndex(m => m.Id == h.Id);
        var earlier = index >= 0 ? talk.Take(index) : talk.Where(m => string.CompareOrdinal(m.Id, h.Id) < 0);
        return [.. earlier.TakeLast(BeforeCount)];
    }

    /// <summary>One message before a line of his, cut to one line: its time, who wrote it, and its words up to BeforeWidth.</summary>
    static string Earlier(Message m)
    {
        var text = ChatWindow.Line(m.Text);
        if (text.Length > BeforeWidth) text = text[..BeforeWidth] + "…";
        return $"    [{m.At:yyyy-MM-dd HH:mm:ss}] {(m.His ? "his" : "reply")}: {text}";
    }

    /// <summary>Line h as the block shows it: its text, the messages before it under "before it:", then tail, its reply and theory;
    /// the oldest of the messages before it drop first until the whole fits in max characters, so the context never outgrows the
    /// block.</summary>
    static string Fitted(string line, List<Message> before, string tail, int max)
    {
        while (true)
        {
            var context = before.Count == 0 ? "" : "\n  before it:\n" + string.Join("\n", before.Select(Earlier));
            var item = line + context + tail;
            if (item.Length <= max || before.Count == 0) return item;
            before = before.Skip(1).ToList();
        }
    }

    /// <summary>The say that replies to line h, with its full time and the reply left to fill: the TOOL line for nst's own window, or
    /// the command line naming given, the window a caller passed.</summary>
    static string SayLine(Message h, string given)
    {
        var at = h.At.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return given.Length == 0
            ? $"TOOL {{\"action\":\"say\",\"args\":[\"{at}\",\"<your reply>\"]}}"
            : $"nst say \"{at}\" \"<your reply>\" \"{given}\"";
    }

    /// <summary>The lines of nst's own rule notes that text names, as recall ranks them, each indented under his line with where it
    /// stands; empty when none names a word of it.</summary>
    static string Theory(string text, List<PointLine> notes) =>
        string.Concat(Recall.Points(text, notes, Settings.Positive("TheoryLimit"), least: 1).Select(r => $"\n    theory ({Path.GetFileName(r.Where.Split(", under ")[0])}): {r.Text}"));

    /// <summary>The environment variable a producer session given a chat window sets, so every nst action it runs, each its own nst
    /// process, reads and posts to that window when it names none.</summary>
    public const string WindowVariable = "NST_WINDOW";

    /// <summary>The window the producer session this runs under was given, or null when it was given none.</summary>
    public static string? Given() => Environment.GetEnvironmentVariable(WindowVariable) is { Length: > 0 } given ? Path.GetFullPath(Settings.Full(given)) : null;

    /// <summary>The window an action reads: the folder given, else the one its producer session was given, else nst's own.</summary>
    internal static string Window(string window) => window.Length > 0 ? Path.GetFullPath(Settings.Full(window)) : Given() ?? Own(Environment.CurrentDirectory);

    /// <summary>The lines of his in window no answer has named, as of now, from as far back as they are kept in front of the producer.</summary>
    public static List<Message> Open(string window, DateTime now) => Unanswered(window, From(now), now);

    [NstAction("lines", "print every line of his not answered yet, verbatim with its time, oldest first and the newest last, each with the say that replies to it under it, ready to fill; a line counts as answered only once a reply to it is posted, never when a wait or this list printed it; window, a folder, reads a chat window kept in nst's shape, such as skim's, instead of nst's own; at, as yyyy-MM-dd HH:mm:ss, lists them as they stood at that time; under each line, the lines of nst's own rule notes its words name; under them all, the corrections of his still open, as nst corrections prints them, until correction-close closes each; under those, the game fixes of his still open, as nst game-work prints them, until game-work-close closes each, and first of all, above his lines, each of them open past GameWorkStaleMinutes; and under those, the entries of his decision list where he ticked an option that is not the recommendation, as work to carry out, until nst settle names that ticked key")]
    public static int Lines(TextWriter output, string window = "", string at = "")
    {
        var folder = Window(window);
        var now = DateTime.Now;
        if (at.Length > 0 && !DateTime.TryParseExact(at, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out now)) { output.WriteLine($"at {at} is not yyyy-MM-dd HH:mm:ss"); return 1; }
        output.Write(GameWork.Stale(folder, now));
        var block = Block(folder, now, FileActions.MaxChars - 200, rules: true, given: window.Length > 0 ? folder : "");
        output.Write(block.Length > 0 ? block : $"every line of his in {folder} from the last {Settings.Positive("UnansweredHours")} hours has its answer\n");
        output.Write(Corrections.Block(folder));
        output.Write(GameWork.Block(folder, now));
        output.Write(Decide.CarryBlock(Recall.DecisionList()));
        return 0;
    }

    [NstAction("say", "reply to one message of his in the chat window: at is that message's full time, yyyy-MM-dd HH:mm:ss, or HH:mm:ss for the latest day it fits, as the unanswered list prints it; text is posted as the producer's reply to that message, headed by that message's HH:mm:ss and a space, which nst writes so a window that shows only the text still names the line, kept as answering it and drawn right under it in the chat view, and its words are never read for times; an at that names no line of his posts nothing and prints the unanswered list; it posts at once, whether or not a wait is running, and prints the id it posted under; prints every line of his still unanswered after it; window, a folder, posts to a chat window kept in nst's shape, such as skim's, instead of nst's own; when the say reports work you handed, " + Decide.DecidedInput + "; empty is none; it settles first the entries his ticks decided in his decision list, as settle-ticked does, and prints them, except from a consumer, consumer main or worker session, whose say leaves them to the producer's and says so in one line" + Decide.FolderInput)]
    public static int Say(TextWriter output, string at, string text, string window = "", string decided = "", string folder = "")
    {
        // The chat window it posts to; folder is the folder its decisions come from.
        var chat = Window(window);
        var given = window.Length > 0 ? chat : "";
        if (text.Trim().Length == 0) { output.WriteLine("say needs text"); return 1; }
        if (!Directory.Exists(Path.Combine(chat, "msgs"))) { output.WriteLine($"{chat} holds no chat window (no msgs folder)"); return 1; }
        // The reply goes to the one message at names; with none there, the lines that wait for a reply are what to reply to.
        if (Line(chat, at, DateTime.Now) is not { } line)
        {
            var open = Block(chat, DateTime.Now, FileActions.MaxChars - 200, given: given);
            output.WriteLine($"no line of his in {chat} was posted at {at}, so nothing was said; reply to one of these:");
            output.Write(open.Length > 0 ? open : "(every line of his has its answer)\n");
            return 1;
        }
        IReadOnlyList<Decide.Kept> kept;
        try
        {
            // A say from a tool repository's folder keeps its decisions inner, in the inner log and its order's result document.
            var from = Decide.From(folder);
            var tool = decided.Trim().Length > 0 && Decide.ToolRepository(from);
            kept = decided.Trim().Length == 0 ? [] : Decide.Keep(Decide.Parse(decided), DateTime.Now, tool ? Decide.WorkingDocument(from) : null, tool: tool);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { output.WriteLine("nst: " + ChatWindow.Line(e.Message) + "; nothing was said"); return 1; }
        // His ticks are settled first, so no session has to remember to.
        output.Write(Decide.Swept(Recall.DecisionList(), DateTime.Now));
        // His line's time heads the reply, so a window that shows only a message's text, as skim's reply_window does, still names the
        // line it answers; nst writes it, and the producer's text follows as given.
        var id = new WindowLedger(chat).Post("out", Producer, Head(line) + text, line.Id);
        output.WriteLine($"said {id} in {chat}, the reply to his line [{line.At:yyyy-MM-dd HH:mm:ss}] {ChatWindow.Line(line.Text)}");
        output.Write(Block(chat, DateTime.Now, FileActions.MaxChars - 200, given: given));
        foreach (var entry in kept) output.WriteLine(entry.Said());
        return 0;
    }

    /// <summary>What a reply to line h starts with: its time, HH:mm:ss, then a space.</summary>
    internal static string Head(Message h) => h.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " ";

    [NstAction("wait", "wait until a line of his comes that came after this call started, at most seconds; a say posted meanwhile, by this session or another, never ends it; then print each new line of his with its full time and what nst recall prints for it, then every line of his still unanswered, as lines does; printing them answers none, so a wait whose output is lost loses no line; window, a folder, waits on a chat window kept in nst's shape, such as skim's, instead of nst's own; once the wait ends it settles the entries his ticks decided in his decision list, as settle-ticked does, and prints them first, except from a consumer, consumer main or worker session, whose wait leaves them to the producer's and says so in one line; before all else it prints the game fixes of his open past GameWorkStaleMinutes; under his lines it prints the corrections of his still open, as nst corrections does, then the game fixes of his still open, as nst game-work does, and then the work his ticks of an option that is not the recommendation still ask for, until nst settle names that ticked key")]
    public static int Wait(TextWriter output, string seconds = "3600", string window = "")
    {
        var folder = Window(window);
        if (!int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) || limit <= 0) { output.WriteLine($"seconds {seconds} is not a whole number above 0"); return 1; }
        var started = DateTime.Now.AddSeconds(-1);
        // Only a line of his ends the wait: the producer's own answers, posted at once by say, are not looked at.
        List<Message> New() => [.. Since(folder, started, hisOnly: true).Where(m => m.His && m.At >= started)];
        var came = Nst.Wait.Until(() => New().Count > 0, limit * 1000, 500);
        output.Write(GameWork.Stale(folder, DateTime.Now));
        output.Write(Decide.Swept(Recall.DecisionList(), DateTime.Now, carry: false));
        if (!came) output.WriteLine($"no new line of his came within {limit} s");
        foreach (var h in came ? New() : [])
        {
            output.WriteLine("New line of his: " + Shown(h));
            Recall.Print(output, h.Text);
        }
        output.Write(Block(folder, DateTime.Now, FileActions.MaxChars - 200, given: window.Length > 0 ? folder : ""));
        output.Write(Corrections.Block(folder));
        output.Write(GameWork.Block(folder, DateTime.Now));
        output.Write(Decide.CarryBlock(Recall.DecisionList()));
        return 0;
    }
}
