using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The owner's decision list in Home's wiki, changed only by nst code, so no engine writes its Markdown, keys or marks:
/// decide keeps a decision a session made by its own recommendation, ask puts a question that waits on his tick, tick and untick set one option's box, settle drops a decided
/// entry, and Ticks hands the producer the boxes whose tick changed since its last turn.</summary>
/// <remarks>The list's form: under a <c>## </c> section, an item line <c>- **&lt;title&gt;**: &lt;source&gt;</c>, then one option
/// line per choice, indented by a tab or spaces, <c>- [ ] &lt;key&gt; &lt;text&gt;</c> or <c>- [x] &lt;key&gt; &lt;text&gt;</c>, where
/// key is four lowercase hex characters and the recommended option carries <c>**(추천)**</c> right after the key.</remarks>
public static class Decide
{
    /// <summary>The section of decisions that wait on his tick; decide never touches it.</summary>
    public const string Waiting = "## 체크해야 진행되는 것";

    /// <summary>The section of decisions already being carried out by the recommendation, where decide adds its entry.</summary>
    public const string Doing = "## 추천대로 하고 있는 것";

    /// <summary>The mark the recommended option carries right after its key.</summary>
    public const string Recommended = "**(추천)**";

    static readonly Regex Item = new(@"^- \*\*(?<title>.+?)\*\*", RegexOptions.CultureInvariant);
    static readonly Regex Option = new(@"^(?<lead>[ \t]+- \[)(?<box>[ xX])(?<rest>\] (?<key>[0-9a-f]{4})(?<text>(\s.*)?))$", RegexOptions.CultureInvariant);
    static readonly Regex Key = new(@"\b[0-9a-f]{4}\b", RegexOptions.CultureInvariant);

    /// <summary>One option of an entry as the list holds it.</summary>
    public sealed record Box(string Key, bool Ticked, bool Recommends, string Text, string Title, string Section, int Line);

    [NstAction("decide", "keep a decision you made yourself by your recommendation: what is what was decided, taken the option you took, others the options you did not take, one per line, why the reason, changes what 현호님 sees or uses differently with each option, one line per option, taken first then each other in order, 없음 where nothing changes for him; " + Routing + "; give plain Korean words only, since he reads them, and nst writes the entry's form, a fresh key per option, the (추천) mark and the time, and prints the keys" + OtherList + FolderInput + OrderInput)]
    public static int Run(TextWriter output, string what, string taken, string others, string why, string changes, string list = "", string folder = "", string order = "")
    {
        var from = From(folder);
        if (OrderDocument(order) is { Refused: { } refusal }) { output.WriteLine(refusal); return 1; }
        var options = others.ReplaceLineEndings("\n").Split('\n').Where(o => o.Trim().Length > 0).ToList();
        var told = changes.ReplaceLineEndings("\n").Split('\n').Select(c => c.Trim()).ToList();
        while (told.Count > options.Count + 1 && told[^1].Length == 0) told.RemoveAt(told.Count - 1);
        if (told.Count != options.Count + 1)
        {
            output.WriteLine($"nst: changes needs one line per option, taken first then each other, {options.Count + 1} lines, each what 현호님 sees or uses differently with that option, 없음 where nothing changes for him; got {told.Count}; nothing was written");
            return 1;
        }
        var decision = new Decision(what, taken, options, why, told);
        if (Unfit(decision) is { } refused) { output.WriteLine($"nst: {refused}; nothing was written"); return 1; }
        Kept kept;
        try
        {
            var tool = ToolRepository(from);
            kept = Keep([decision], DateTime.Now, tool || Inner(decision) ? Document(order, from) : null, List(list), tool)[0];
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { output.WriteLine("nst: " + ChatWindow.Line(e.Message)); return 1; }
        output.WriteLine(kept.Said());
        return 0;
    }

    /// <summary>One decision made by recommendation, as an order or a say carries it: Changes holds, per option, taken first then
    /// each of Others, what 현호님 sees or uses differently with it.</summary>
    public sealed record Decision(string What, string Taken, IReadOnlyList<string> Others, string Why, IReadOnlyList<string>? Changes = null);

    /// <summary>Where a decision went: his decision list, or, for an inner one, the result document or the inner log; and its lines.
    /// Tool is set when it went inner because it came from a tool repository's folder, whatever its changes say.</summary>
    public sealed record Kept(string Where, bool Inner, IReadOnlyList<string> Lines, bool Tool = false)
    {
        /// <summary>What a call prints for it.</summary>
        public string Said() => (Tool
            ? $"nst kept this out of his decision list, since it comes from a tool repository's folder, one machine.json's {MachineSetup.ToolRepositoriesKey} names, whose work is carried out by recommendation without asking him, and wrote it in {Where} under ## {InnerSection}:"
            : Inner
            ? $"nst kept this out of his decision list, since nothing he sees or uses differs between its options, and wrote it in {Where} under ## {InnerSection}:"
            : $"nst added to {Where}:") + "\n" + string.Join("\n", Lines);
    }

    /// <summary>Where decide, decided and the decided input of order and say put a decision, for their help.</summary>
    public const string Routing = "when the changes are all 없음 or all the same, the decision is inner to the work and stays out of his decision list: it is written under ## 속 사정 결정 in the result document of the order (for decide and decided, the order their order input names, else the order worked in their folder), else in decisions-internal.md beside nst's machine file; else it goes into his decision list under 추천대로 하고 있는 것 with each change next to its option, so he can look back at it and tick another option; " + ToolRule;

    /// <summary>The rule for a decision from a tool repository's folder, for the help of every action that keeps one.</summary>
    public const string ToolRule = "a decision from a tool repository's folder, one whose main checkout machine.json's ToolRepositories lists, so any worktree of it too, goes inner whatever its changes say, into decisions-internal.md and under ## 속 사정 결정 of its order's result document when there is one, since that work is carried out by recommendation without asking him";

    /// <summary>How the optional folder input of decide, decided, ask and say reads, for their help.</summary>
    public const string FolderInput = "; folder, a full path, is the folder the decision comes from, the current folder when left out";

    [NstAction("ask", "put a question of yours that waits on the owner's choice in his decision list, under 체크해야 진행되는 것, so he picks one of its options by ticking it, each input a slot of its own: what, the question he answers; recommended, the option you recommend, which nst marks (추천); other, the option he may tick instead of it, and when there are more, each on a line of its own; why, what the choice is for, so he sees what each option leads to; give plain Korean words only, since he reads that list, and no bare # and a number, which Obsidian shows as a tag; nst writes the entry's form, a fresh key per option, the (추천) mark and the time, and prints the keys; whichever option he ticks, settle and settle-ticked drop the entry and print the ticked option, so carry that option out as his choice; a question from a tool repository's folder is not asked: it goes inner as decide's does, its recommended option taken, which is to be carried out now" + OtherList + FolderInput)]
    public static int AskAction(TextWriter output, string what, string recommended, string other, string why, string list = "", string folder = "")
    {
        var options = other.ReplaceLineEndings("\n").Split('\n').Where(o => o.Trim().Length > 0).ToList();
        if (Unfit(new(what, recommended, options, why)) is { } refused) { output.WriteLine($"nst: {refused}; nothing was written"); return 1; }
        list = List(list);
        var from = From(folder);
        if (ToolRepository(from))
        {
            // Work in a tool repository is carried out by recommendation, so the question never waits on his tick.
            Kept inner;
            try { inner = Keep([new Decision(what, recommended, options, why)], DateTime.Now, WorkingDocument(from), list, tool: true)[0]; }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { output.WriteLine("nst: " + ChatWindow.Line(e.Message) + "; nothing was written"); return 1; }
            output.WriteLine(inner.Said());
            output.WriteLine($"nst did not ask him: the recommendation, {ChatWindow.Line(recommended)}, is taken, so carry it out now");
            return 0;
        }
        IReadOnlyList<string> entry;
        try { entry = Ask(list, what, recommended, options, why, DateTime.Now, "nst ask"); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { output.WriteLine("nst: " + ChatWindow.Line(e.Message) + "; nothing was written"); return 1; }
        output.WriteLine($"nst added to {list}, under {Waiting}:");
        foreach (var line in entry) output.WriteLine(line);
        return 0;
    }

    /// <summary>How the decided input of order and say is written, for their help.</summary>
    public const string DecidedInput = "decided, the decisions you made by your own recommendation for this work: none, or for each a block of lines what: what was decided, taken: the option you took, then change: what 현호님 sees or uses differently with it, others: an option you did not take, then change: the same for it (one others and change pair per option), why: the reason, the blocks apart by a blank line; write change: 없음 where nothing he sees or uses changes; " + Routing + "; nst writes each before anything else and prints its keys; write each in plain Korean, since he reads them";

    /// <summary>The heading inner decisions go under in a result document or the inner log.</summary>
    public const string InnerSection = "속 사정 결정";

    static readonly Regex Field = new(@"^(?:[-*]\s+)?(?<name>what|taken|others?|change|why)\s*:\s*(?<text>.*)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The decisions decided holds: none for none, else each block of what, taken, others and why lines, a new block
    /// starting at a blank line or at a what line; a line with no field name goes on the field before it. Refused whole when a
    /// decision lacks a field or decided is empty, so nothing is written from half of it.</summary>
    public static IReadOnlyList<Decision> Parse(string decided)
    {
        var text = decided.Trim();
        if (text.Length == 0) throw new InvalidOperationException("decided is empty: give none, or the decisions you made by your own recommendation for this work");
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase) || text == "없음") return [];
        var blocks = new List<Dictionary<string, List<string>>>();
        Dictionary<string, List<string>>? block = null;
        string? field = null;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) { block = null; field = null; continue; }
            var m = Field.Match(line);
            if (m.Success)
            {
                var name = m.Groups["name"].Value.ToLowerInvariant() is "other" ? "others" : m.Groups["name"].Value.ToLowerInvariant();
                if (name == "change")
                {
                    // A change belongs to the option line right before it, taken or the last others.
                    if (block is null || field is not ("taken" or "others"))
                        throw new InvalidOperationException($"decided: the change: line \"{line}\" follows no taken: or others: line; write each change right after its option");
                    name = field == "taken" ? "change:taken" : $"change:others:{block["others"].Count - 1}";
                }
                field = name;
                if (block is null || (field == "what" && block.ContainsKey("what"))) blocks.Add(block = []);
                if (!block.TryGetValue(field, out var values)) block[field] = values = [];
                values.Add(m.Groups["text"].Value.Trim());
            }
            else if (block is not null && field is not null) block[field][^1] += " " + line;
            else throw new InvalidOperationException($"decided: the line \"{line}\" names no field; start each line with what:, taken:, change:, others: or why:");
        }
        return [.. blocks.Select((b, i) =>
        {
            string One(string name) => b.TryGetValue(name, out var v) && v.Count == 1 && v[0].Length > 0 ? v[0]
                : throw new InvalidOperationException($"decided: decision {i + 1} needs exactly one {name}: line");
            string Change(string key, string option) => b.TryGetValue(key, out var v) && v.Count == 1 ? v[0]
                : throw new InvalidOperationException($"decided: decision {i + 1} needs one change: line right after the option \"{ChatWindow.Line(option)}\", what 현호님 sees or uses differently with it, 없음 where nothing changes for him");
            var all = b.TryGetValue("others", out var o) ? o : [];
            var kept = Enumerable.Range(0, all.Count).Where(n => all[n].Length > 0).ToList();
            if (kept.Count == 0) throw new InvalidOperationException($"decided: decision {i + 1} needs at least one others: line, an option you did not take");
            var taken = One("taken");
            List<string> changes = [Change("change:taken", taken), .. kept.Select(n => Change($"change:others:{n}", all[n]))];
            var decision = new Decision(One("what"), taken, [.. kept.Select(n => all[n])], One("why"), changes);
            return Unfit(decision) is { } refused ? throw new InvalidOperationException($"decided: decision {i + 1}: {refused}") : decision;
        })];
    }

    /// <summary>Why a decision cannot go into his decision list as written: the first of its what, taken, others and why that holds
    /// no Hangul, since he reads that list and text he reads is Korean; null when each holds some. Names, paths and numbers inside
    /// Korean text pass, and an empty field is left to the checks that need it.</summary>
    public static string? NotKorean(Decision decision) =>
        Fields(decision)
            .Where(f => f.Item2.Trim().Length > 0 && !f.Item2.Any(c => c is >= '가' and <= '힣'))
            .Select(f => $"{f.Item1} \"{ChatWindow.Line(f.Item2.Trim().Length > 60 ? f.Item2.Trim()[..60] + "…" : f.Item2.Trim())}\" holds no Korean: his decision list is read by him, so write {f.Item1} in plain Korean (names, paths and numbers inside it may stay as they are)")
            .FirstOrDefault();

    /// <summary>Why a decision cannot go into his decision list as written: a field with no Korean, as NotKorean says, or a field with a
    /// bare #number, which Obsidian shows as a tag; null when neither.</summary>
    public static string? Unfit(Decision decision) =>
        NotKorean(decision) ?? Fields(decision).Select(f => HashNumbers.Refusal(f.Item1, f.Item2)).FirstOrDefault(r => r is not null);

    /// <summary>A decision's fields as the checks read them: what, taken, each other, why, then each change but 없음.</summary>
    static IEnumerable<(string, string)> Fields(Decision decision) =>
        new[] { ("what", decision.What), ("taken", decision.Taken) }.Concat(decision.Others.Select(o => ("others", o))).Append(("why", decision.Why))
            .Concat((decision.Changes ?? []).Where(c => Nothing(c).Length > 0).Select(c => ("change", c)));

    /// <summary>A change as compared: its plain words, or empty for one that says nothing changes for him.</summary>
    static string Nothing(string change)
    {
        var c = Normal(change);
        return c is "없음" or "-" or "none" or "달라지는 것 없음" or "달라지는 것 없음." ? "" : c;
    }

    /// <summary>Whether a decision is inner to the work: nothing 현호님 sees or uses differs between its options, as every change
    /// is 없음 or all are the same, so it is kept out of his list. A decision with no changes, from before they were asked, is not.</summary>
    public static bool Inner(Decision decision) =>
        decision.Changes is { Count: > 0 } changes && changes.Select(Nothing).Distinct(StringComparer.Ordinal).Count() == 1;

    /// <summary>Keeps each decision where it belongs: an inner one under ## 속 사정 결정 in document, the result document of its order,
    /// else in decisions-internal.md beside the machine file; any other into list, his decision list when list is null, under Doing
    /// with each change next to its option. Returns where each went with its lines.</summary>
    /// <param name="tool">true when the decisions come from a tool repository's folder: each goes inner whatever its changes say, into
    /// the inner log and, when document is given, under ## 속 사정 결정 there too.</param>
    public static IReadOnlyList<Kept> Keep(IReadOnlyList<Decision> decisions, DateTime at, string? document = null, string? list = null, bool tool = false)
    {
        list ??= Recall.DecisionList();
        return [.. decisions.Select(d => tool ? WriteTool(document, d, at)
            : Inner(d)
            ? WriteInner(document ?? InnerLog(), d, at)
            : new Kept(list, false, Put(list, Doing, d.What, d.Taken, d.Others, d.Why, at, "nst decide", d.Changes)))];
    }

    /// <summary>The file inner decisions go to when no order's result document takes them: beside the machine file, with nst's
    /// other state, so a test home keeps its own.</summary>
    static string InnerLog() => Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "decisions-internal.md");

    /// <summary>Keeps a decision from a tool repository's folder: in the inner log, and under ## 속 사정 결정 of document as well when
    /// one is given, so both the log of every inner decision and the order's own result hold it.</summary>
    static Kept WriteTool(string? document, Decision d, DateTime at)
    {
        var log = InnerLog();
        var kept = WriteInner(log, d, at);
        var both = document is not null && !string.Equals(Path.GetFullPath(document), Path.GetFullPath(log), StringComparison.OrdinalIgnoreCase);
        if (both) WriteInner(document!, d, at);
        return new Kept(both ? $"{log} and {document}" : log, true, kept.Lines, Tool: true);
    }

    /// <summary>The folder a decision comes from: folder as a full path when given, else the current folder.</summary>
    public static string From(string folder) => folder.Trim().Length > 0 ? Path.GetFullPath(Settings.Full(folder.Trim())) : Environment.CurrentDirectory;

    /// <summary>Whether folder is in a tool repository: its repository's main checkout, the git common dir's parent, as
    /// OrcaPlaces.Checkout finds it, is one machine.json's ToolRepositories lists, so every worktree of that repository counts.
    /// False when the key is missing or empty, the folder is in no repository, or either cannot be read, so nothing changes then.</summary>
    public static bool ToolRepository(string folder)
    {
        try
        {
            if (!Settings.Machine().TryGetValue(MachineSetup.ToolRepositoriesKey, out var tools) || tools.Count == 0 || !Directory.Exists(folder)) return false;
            if (OrcaPlaces.Checkout(folder) is not { } main) return false;
            static string Norm(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Settings.Full(path.Trim())));
            return tools.Any(t => t.Trim().Length > 0 && string.Equals(Norm(t), Norm(main), StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Appends an inner decision to file under ## 속 사정 결정, adding that heading at the end when the file lacks it.</summary>
    static Kept WriteInner(string file, Decision d, DateTime at)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        var lines = new List<string> { $"### {Plain(d.What, "what was decided")}", $"- 고른 것: {Plain(d.Taken, "the option taken")}" };
        lines.AddRange(d.Others.Select(o => $"- 고르지 않은 것: {Plain(o, "an option not taken")}"));
        lines.Add($"- 이유: {Plain(d.Why, "why")} ({at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)})");
        var head = text.Contains($"## {InnerSection}", StringComparison.Ordinal) ? "" : $"## {InnerSection}\n\n";
        var gap = text.Length == 0 ? "" : text.EndsWith("\n\n", StringComparison.Ordinal) ? "" : text.EndsWith('\n') ? "\n" : "\n\n";
        File.AppendAllText(file, gap + head + string.Join("\n", lines) + "\n", new UTF8Encoding(false));
        return new Kept(file, true, lines);
    }

    /// <summary>The result document of the order a consumer works in the current folder, newest first, from this session's journal
    /// or else an earlier one's; null when no order out is worked here. folder, when given, is looked up in place of the current folder.</summary>
    public static string? WorkingDocument(string? folder = null)
    {
        try
        {
            var here = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder ?? Environment.CurrentDirectory));
            var session = AgentPanes.SessionName(AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory));
            foreach (var journal in OrderJournal.Earlier(session).Select(e => e.Journal).Prepend(new OrderJournal(OrderJournal.Of(session))))
            {
                var record = journal.Records().LastOrDefault(r => r.State is OrderState.Queued or OrderState.Handing or OrderState.Handed
                    && r.Document is not null && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(r.Folder)), here, StringComparison.OrdinalIgnoreCase));
                if (record is not null) return record.Document;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>How the optional order input of decide and decided reads, for their help.</summary>
    public const string OrderInput = "; order, an order id such as 105, puts an inner decision under ## " + InnerSection + " of that order's own result document: give it when you work on an order, so the decision lands in that order's document";

    /// <summary>Where an order named by id keeps its result: Document, its record's, from this session's journal, else the newest
    /// earlier one's that holds the id, as order-status finds it; or Refused, the one line a call prints when the id names no such
    /// order or the order has no document. Null when no order is named.</summary>
    public sealed record Named(string? Document, string? Refused);

    /// <summary>The result document of the order id names, or why it is refused; null when id is empty.</summary>
    public static Named? OrderDocument(string id)
    {
        var given = id.Trim();
        if (given.Length == 0) return null;
        if (!long.TryParse(given, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            return new(null, $"nst: order {ChatWindow.Line(given)} is not an order id, a number such as 105; nothing was written");
        string session;
        try { session = AgentPanes.SessionName(AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory)); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        { return new(null, $"nst: the order journal cannot be found to read order {n}: {ChatWindow.Line(e.Message)}; nothing was written"); }
        foreach (var (journal, name) in OrderJournal.Earlier(session).Select(e => (e.Journal, (string?)e.Session)).Prepend((new OrderJournal(OrderJournal.Of(session)), null)))
        {
            OrderRecord? record;
            // A journal that cannot be read holds no order to reach; the next one is tried.
            try { record = journal.Records().LastOrDefault(r => r.Id == n); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { continue; }
            if (record is null) continue;
            var of = name is null ? $"this session {session}" : $"the earlier session {name}";
            return record.Document is { Length: > 0 } document ? new(document, null)
                : new(null, $"nst: order {n} of {of} has no result document; nothing was written");
        }
        return new(null, $"nst: no order {n} is in the order journal of this session {session} or of an earlier one; nothing was written");
    }

    /// <summary>The result document an inner decision goes to: that of order, when named, else the newest open order worked in from.</summary>
    static string? Document(string order, string from) => OrderDocument(order) is { Document: { } named } ? named : WorkingDocument(from);

    [NstAction("decided", "write the decisions of work handed outside nst order, such as by skim's order send, as order's decided input does: " + DecidedInput + FolderInput + OrderInput)]
    public static int Decided(TextWriter output, string decided, string folder = "", string order = "")
    {
        IReadOnlyList<Kept> kept;
        var from = From(folder);
        if (OrderDocument(order) is { Refused: { } refusal }) { output.WriteLine(refusal); return 1; }
        try { kept = Keep(Parse(decided), DateTime.Now, Document(order, from), tool: ToolRepository(from)); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { output.WriteLine("nst: " + ChatWindow.Line(e.Message)); return 1; }
        if (kept.Count == 0) output.WriteLine("none decided");
        foreach (var entry in kept) output.WriteLine(entry.Said());
        return 0;
    }

    /// <summary>What the order's task tells its consumer of its decisions, or empty for none.</summary>
    /// <param name="tool">true for an order in a tool repository's folder, whose decisions are all inner.</param>
    public static string Told(IReadOnlyList<Decision> decisions, bool tool = false)
    {
        var (shown, inner) = tool ? (new List<Decision>(), decisions.ToList()) : (decisions.Where(d => !Inner(d)).ToList(), decisions.Where(Inner).ToList());
        var parts = new List<string>();
        if (shown.Count > 0) parts.Add("Decided by recommendation, kept in his decision list where he may tick another option:\n" + string.Join('\n', shown.Select(d => $"- {d.What}: {d.Taken}")));
        if (inner.Count > 0) parts.Add($"Decided by recommendation, inner to the work, kept in the result document under ## {InnerSection}:\n" + string.Join('\n', inner.Select(d => $"- {d.What}: {d.Taken}")));
        return string.Join('\n', parts);
    }

    /// <summary>What the order's task tells its consumer of the decisions it makes itself, after the line naming its result document.</summary>
    public const string ForConsumer = "A decision you make by your own recommendation: give decide, per option, what 현호님 sees or uses differently with it (changes), 없음 where nothing changes for him, as for which branch to push to or how to sort old records; one whose changes are all 없음 or all the same, or any one in a tool repository's folder such as nst's checkout or ~/.claude, stays out of his list and nst writes it into this result document under ## " + InnerSection + " when you give decide or decided this order's id, the number this result document's name starts with, as their order argument, since another order in the same folder would take it otherwise, so when you write the result document, keep that section.";

    /// <summary>How the optional list input of tick, untick, settle, settle-ticked, withdraw, draft-request and ask reads, for their help.</summary>
    public const string OtherList = "; list, a decision list file, works on that file instead of his, such as a copy in a test home";

    /// <summary>The full path of the decision list a call names, or his own when list is empty, so a check works on a copy and
    /// never on his list.</summary>
    public static string List(string list) => list.Trim().Length > 0 ? Path.GetFullPath(Settings.Full(list.Trim())) : Recall.DecisionList();

    [NstAction("tick", "tick the option key in the owner's decision list, as he would by hand" + OtherList + OwnHand.Help)]
    public static int Tick(TextWriter output, string key, string list = "") => Set(output, key, true, list);

    [NstAction("untick", "untick the option key in the owner's decision list" + OtherList + OwnHand.Help)]
    public static int Untick(TextWriter output, string key, string list = "") => Set(output, key, false, list);

    /// <summary>Whether action may not change list from this session, after printing why on output.</summary>
    static bool Refused(TextWriter output, string action, string list)
    {
        if (OwnHand.Refusal(action, list) is not { } why) return false;
        output.WriteLine(why);
        return true;
    }

    [NstAction("settle", "drop from the owner's decision list the entry that holds option key, once it is decided: its recommended option is ticked, or, under 체크해야 진행되는 것, any option, or key is itself the option he ticked: for an option that is not the recommendation, naming its key states its work is carried out, so carry it out first" + OtherList + OwnHand.Help)]
    public static int Settle(TextWriter output, string key, string list = "")
    {
        list = List(list);
        if (Refused(output, "settle", list)) return 1;
        var removed = Settled(list, key);
        output.WriteLine($"nst dropped from {list}:");
        foreach (var line in removed) output.WriteLine(line);
        return 0;
    }

    [NstAction("withdraw", "take back an entry of the owner's decision list that the work made wrong before he answered it, such as a draft request for a branch since replaced: drop the entry that holds option key only when none of its options is ticked, and refuse, naming the ticked key, when any is, since a tick is his answer and only settle takes an answered entry away; why says what in the work made it wrong; the dropped lines go with the time and why into decision-withdrawals.md beside nst's other state, so nothing is lost" + OtherList + OwnHand.Help)]
    public static int Withdraw(TextWriter output, string key, string why, string list = "")
    {
        if (why.Trim().Length == 0) { output.WriteLine("nst: withdraw needs why, what in the work made the entry wrong; nothing was changed"); return 1; }
        list = List(list);
        if (Refused(output, "withdraw", list)) return 1;
        IReadOnlyList<string> removed;
        try { removed = Withdrawn(list, key, why.Trim(), DateTime.Now, WithdrawalLog()); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { output.WriteLine("nst: " + ChatWindow.Line(e.Message)); return 1; }
        output.WriteLine($"nst withdrew from {list}, and kept the lines with the time and why in {WithdrawalLog()}:");
        foreach (var line in removed) output.WriteLine(line);
        return 0;
    }

    [NstAction("settle-ticked", "settle every entry of the owner's decision list his ticks decided, as settle does for each key: an entry whose recommended option he ticked, or under 체크해야 진행되는 것 any option, leaves the list; an entry where he ticked another option stays and is printed as work to carry out first, and nst lines and nst wait show it until nst settle names that ticked key once it is carried out; prints the file it changed and a line per settled entry (date, keys, checked by him) for the commit message, since the list's history is its git log; say and wait run it first by themselves, and skim's window wait and window say call it" + OtherList + OwnHand.Help)]
    public static int SettleTicked(TextWriter output, string list = "")
    {
        list = List(list);
        if (Refused(output, "settle-ticked", list)) return 1;
        var swept = Swept(list, DateTime.Now);
        output.Write(swept.Length > 0 ? swept : $"no option in {list} is ticked, so nothing was settled\n");
        return 0;
    }

    /// <summary>Settles every entry of list his ticks decided and says what it did: the entries dropped, each with the time at, its
    /// ticked keys and "checked by him", then the entries left as work, where he ticked an option that is not the recommendation
    /// under 추천대로 하고 있는 것; empty when no option is ticked or there is no list.</summary>
    /// <remarks>Nothing is appended to the list's hidden layer, by his rule there that its history is the file's git log, so the
    /// settled lines are printed for the commit that carries the change. A list that cannot be read says why, so a say or a wait
    /// that runs this still goes on.</remarks>
    /// <param name="carry">false leaves out the entries ticked away from their recommendation, for a caller that prints CarryBlock under
    /// his lines, so one call does not show them twice.</param>
    public static string Swept(string list, DateTime at, bool carry = true)
    {
        if (!File.Exists(list)) return "";
        // A consumer's say or wait leaves his ticks to the producer's, so no session but his and the producer's ever drops an entry.
        if (OwnHand.Left(list) is { } left) return left + "\n";
        try
        {
            var (settled, work) = ListLock.Hold(list, () => Sweeping(list, at, carry));
            var text = new StringBuilder();
            if (settled.Count > 0)
            {
                text.AppendLine($"nst settled {settled.Count} entr{(settled.Count == 1 ? "y" : "ies")} his ticks decided and dropped {(settled.Count == 1 ? "it" : "them")} from {list}; commit that file with these lines in the commit message, since the list's history is its git log:");
                foreach (var line in settled) text.AppendLine(line);
            }
            if (work.Count > 0)
            {
                text.AppendLine($"Ticked in {list} but not settled, work to carry out first:");
                foreach (var line in work) text.AppendLine(line);
            }
            return text.ToString();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return $"nst could not settle the ticks in {list}: {ChatWindow.Line(e.Message)}\n";
        }
    }

    /// <summary>Drops from list each entry his ticks decided, on the list read while its lock is held, and returns the settled lines
    /// and the lines of work left, as Swept prints them.</summary>
    static (List<string> Settled, List<string> Work) Sweeping(string list, DateTime at, bool carry)
    {
        var file = TextFile.Load(list);
        var lines = Split(file.Text);
        var stamp = at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var (settled, work) = (new List<string>(), new List<string>());
        // From the last entry up, so dropping one leaves the lines of those above where they were.
        foreach (var entry in Boxes(lines).GroupBy(b => Owner(lines, b.Line)).OrderByDescending(g => g.Key))
        {
            var ticked = entry.Where(b => b.Ticked).ToList();
            if (ticked.Count == 0) continue;
            var (title, waiting) = (entry.First().Title, entry.First().Section == Waiting);
            var named = string.Join("; ", ticked.Select(b => $"{b.Key} {b.Text}"));
            if (ticked.Any(b => b.Recommends) || waiting)
            {
                // A ticked draft request is carried out here, so his tick is the one path a draft opens by; one that fails stays.
                var opened = waiting ? PrActions.Opened(title, ticked.Select(b => b.Text), list) : null;
                if (opened is { Ok: false }) { work.Insert(0, $"- {title}: he ticked {named}, but {opened.Value.Said}; the entry stays ticked, so the next settle tries again"); continue; }
                lines.RemoveRange(entry.Key, End(lines, entry.Key) - entry.Key);
                var done = opened is { } o ? "; " + o.Said : waiting ? "; it was under 체크해야 진행되는 것, so his tick starts this work: carry it out now" : "";
                settled.Insert(0, $"- {stamp}, {string.Join(" ", ticked.Select(b => b.Key))}, checked by him: {title}: {named}{done}");
            }
            else if (carry) work.Insert(0, WorkLine(title, ticked));
        }
        if (settled.Count > 0) Save(file, lines);
        return (settled, work);
    }

    /// <summary>The line after the entry whose item line is from: its option lines and the indented lines under them end it.</summary>
    static int End(List<string> lines, int from)
    {
        var to = from + 1;
        while (to < lines.Count && (Option.IsMatch(lines[to]) || lines[to].Length > 0 && char.IsWhiteSpace(lines[to][0]) && lines[to].Trim().Length > 0)) to++;
        return to;
    }

    static int Set(TextWriter output, string key, bool ticked, string list)
    {
        list = List(list);
        if (Refused(output, ticked ? "tick" : "untick", list)) return 1;
        var line = Mark(list, key, ticked);
        output.WriteLine($"nst {(ticked ? "ticked" : "unticked")} {key} in {list}:");
        output.WriteLine(line);
        return 0;
    }

    /// <summary>The words of an input as one line of the list: line ends become spaces and the Markdown marks of the form are left
    /// out, so an input cannot break the entry's form.</summary>
    static string Plain(string text, string name)
    {
        var plain = Normal(text);
        return plain.Length > 0 ? plain : throw new InvalidOperationException($"decide needs {name}, in plain words");
    }

    /// <summary>Adds one entry to list under Doing, built whole from the inputs, and returns its lines.</summary>
    public static IReadOnlyList<string> Add(string list, string what, string taken, IEnumerable<string> others, string why, DateTime at) =>
        Put(list, Doing, what, taken, others, why, at, "nst decide");

    /// <summary>Adds one entry to list under Waiting, where nothing goes on until he ticks one of its options, and returns its lines:
    /// what is what waits on him, recommended the option recommended, others the rest, why what it is for, by the action that asks.</summary>
    public static IReadOnlyList<string> Ask(string list, string what, string recommended, IEnumerable<string> others, string why, DateTime at, string by) =>
        Put(list, Waiting, what, recommended, others, why, at, by);

    /// <summary>Puts one entry under section of list while this process alone holds the list's lock, reading the list again there,
    /// so an entry or a tick another session wrote meanwhile is kept.</summary>
    static IReadOnlyList<string> Put(string list, string section, string what, string taken, IEnumerable<string> others, string why, DateTime at, string by, IReadOnlyList<string>? changes = null) =>
        ListLock.Hold(list, () => Putting(list, section, what, taken, others, why, at, by, changes));

    static IReadOnlyList<string> Putting(string list, string section, string what, string taken, IEnumerable<string> others, string why, DateTime at, string by, IReadOnlyList<string>? changes)
    {
        // Each option's change, when given, follows it on its own line, so he reads what each option changes for him beside it;
        // the key is made from the option's words alone, so option-key still gives it.
        string With(string option, int n) => changes is { } c && n < c.Count
            ? $"{option} — 현호님에게: {(Nothing(c[n]).Length > 0 ? Plain(c[n], "what changes for him") : "달라지는 것 없음")}" : option;
        var file = TextFile.Load(list);
        var lines = Split(file.Text);
        var used = Key.Matches(file.Text).Select(m => m.Value).ToHashSet();
        var question = Plain(what, "what was decided");
        var entry = new List<string> { $"- **{question}**: {Plain(why, "why")} ({at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}, {by})" };
        var took = Plain(taken, "the option taken");
        entry.Add($"\t- [ ] {Fresh(used, question, took)} {Recommended} {With(took, 0)}");
        var n = 0;
        foreach (var other in others.Where(o => o.Trim().Length > 0).Select(o => Plain(o, "an option not taken")))
            entry.Add($"\t- [ ] {Fresh(used, question, other)} {With(other, ++n)}");
        var (start, end) = Section(lines, section, list);
        var last = Enumerable.Range(start + 1, end - start - 1).LastOrDefault(i => lines[i].Trim().Length > 0, start);
        // Under an entry the new one follows at once; under the section's own words it follows a blank line, as the list's entries do.
        var after = Item.IsMatch(lines[last]) || Option.IsMatch(lines[last]) ? entry : ["", .. entry];
        lines.InsertRange(last + 1, after);
        Save(file, lines);
        return entry;
    }

    /// <summary>The key of option under question not in used, which then holds it: OptionKey's first key, or on a clash the next of its chain.</summary>
    static string Fresh(HashSet<string> used, string question, string option)
    {
        for (var n = 0; ; n++)
            if (used.Add(OptionKey(question, option, n))) return OptionKey(question, option, n);
    }

    /// <summary>The key of an option: four lowercase hex characters, the first two bytes of the SHA-256 of the question and the option
    /// as plain words, so the same option of the same question always gets the same key and a writer can label it without decide;
    /// n, from 0, walks the chain decide takes when that key is already in the list.</summary>
    public static string OptionKey(string question, string option, int n = 0)
    {
        var text = Normal(question) + "\n" + Normal(option) + (n == 0 ? "" : "\n" + n.ToString(CultureInfo.InvariantCulture));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 2).ToLowerInvariant();
    }

    /// <summary>Words as a key reads them: Markdown marks and runs of space left out, as Plain writes them into the list.</summary>
    static string Normal(string text) =>
        Regex.Replace(text.ReplaceLineEndings(" ").Replace("**", "").Replace("[ ]", "").Replace("[x]", ""), @"\s+", " ").Trim();

    [NstAction("option-key", "print the unique four-character key of an option, the key decide gives the same option of the same question, to label an option next to its name in a report or a table instead of letter labels that repeat across questions: option is the option's words, question the question it answers, as decide's what; skim option-key calls this", 2)]
    public static int PrintKey(TextWriter output, string option, string question = "")
    {
        if (Normal(option).Length == 0) { output.WriteLine("nst: option-key needs the option's words"); return 1; }
        output.WriteLine(OptionKey(question, option));
        return 0;
    }

    /// <summary>Sets the box of option key in list and returns its line; refused unless exactly one option holds key.</summary>
    public static string Mark(string list, string key, bool ticked) => ListLock.Hold(list, () => Marking(list, key, ticked));

    static string Marking(string list, string key, bool ticked)
    {
        var file = TextFile.Load(list);
        var lines = Split(file.Text);
        var box = One(Boxes(lines), key, list);
        var m = Option.Match(lines[box.Line]);
        lines[box.Line] = m.Groups["lead"].Value + (ticked ? "x" : " ") + m.Groups["rest"].Value;
        Save(file, lines);
        return lines[box.Line];
    }

    /// <summary>Drops the entry of option key from list, its item line and option lines, once it is decided, and returns them.</summary>
    public static IReadOnlyList<string> Settled(string list, string key) => ListLock.Hold(list, () => Settling(list, key));

    static IReadOnlyList<string> Settling(string list, string key)
    {
        var file = TextFile.Load(list);
        var lines = Split(file.Text);
        var boxes = Boxes(lines);
        var box = One(boxes, key, list);
        var siblings = boxes.Where(b => Owner(lines, b.Line) == Owner(lines, box.Line)).ToList();
        // His tick of key itself decides the entry: for an option that is not the recommendation, naming its key states that it was
        // carried out, in order that such an entry leaves the list once its work is done instead of staying forever.
        var decided = box.Ticked || siblings.Any(b => b.Ticked && b.Recommends) || (box.Section == Waiting && siblings.Any(b => b.Ticked));
        if (!decided)
            throw new InvalidOperationException(siblings.Any(b => b.Ticked)
                ? $"the entry of {key} has a ticked option that is not its recommendation ({string.Join(", ", siblings.Where(b => b.Ticked).Select(b => b.Key))}); carry it out, then settle that key"
                : $"no option of the entry of {key} is ticked, so it is not decided; an entry leaves the list only on his tick");
        var opened = box.Section == Waiting ? PrActions.Opened(box.Title, siblings.Where(b => b.Ticked).Select(b => b.Text), list) : null;
        if (opened is { Ok: false }) throw new InvalidOperationException($"the entry of {key} stays: {opened.Value.Said}");
        var from = Owner(lines, box.Line);
        var to = End(lines, from);
        var removed = lines.GetRange(from, to - from);
        lines.RemoveRange(from, to - from);
        Save(file, lines);
        return opened is { } o ? [.. removed, o.Said] : removed;
    }

    /// <summary>Drops the entry of option key from list when none of its options is ticked, in order that an entry the work made wrong
    /// before he answered it leaves his list without his hands; refused, naming the ticked keys, when any option is ticked, since a
    /// tick is his answer and is never taken back this way. The entry's lines go first into log with the time and why, so they are
    /// kept even when the list cannot be saved, and are returned.</summary>
    public static IReadOnlyList<string> Withdrawn(string list, string key, string why, DateTime at, string log) =>
        ListLock.Hold(list, () => Withdrawing(list, key, why, at, log));

    static IReadOnlyList<string> Withdrawing(string list, string key, string why, DateTime at, string log)
    {
        var file = TextFile.Load(list);
        var lines = Split(file.Text);
        var boxes = Boxes(lines);
        var from = Owner(lines, One(boxes, key, list).Line);
        var ticked = boxes.Where(b => b.Ticked && Owner(lines, b.Line) == from).Select(b => b.Key).ToList();
        if (ticked.Count > 0)
            throw new InvalidOperationException($"the entry of {key} has a ticked option ({string.Join(", ", ticked)}), so he has answered it; withdraw takes back only an entry none of whose options is ticked, and nothing was changed");
        var to = End(lines, from);
        var removed = lines.GetRange(from, to - from);
        var kept = new StringBuilder();
        kept.AppendLine($"## {at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} withdrawn from {list}");
        kept.AppendLine();
        kept.AppendLine("why: " + why);
        kept.AppendLine();
        foreach (var line in removed) kept.AppendLine(line);
        kept.AppendLine();
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.AppendAllText(log, kept.ToString(), new UTF8Encoding(false));
        lines.RemoveRange(from, to - from);
        Save(file, lines);
        return removed;
    }

    /// <summary>The line of an entry he ticked away from its recommendation: the work to carry out, then the settle that drops it.</summary>
    static string WorkLine(string title, IReadOnlyList<Box> ticked) =>
        $"- {title}: he ticked {string.Join("; ", ticked.Select(b => $"{b.Key} {b.Text}"))}, not the recommendation; carry it out, then nst settle {ticked[0].Key} drops the entry";

    /// <summary>The entries of list he ticked away from their recommendation under 추천대로 하고 있는 것, each as the work to carry out,
    /// in list order; empty when there is none or no list. nst wait and nst lines show them under his lines until each is settled,
    /// in order that the work his tick asked for is not forgotten after settle-ticked printed it once.</summary>
    public static IReadOnlyList<string> Pending(string list)
    {
        if (!File.Exists(list)) return [];
        try
        {
            var lines = Split(TextFile.Load(list).Text);
            return [.. Boxes(lines).GroupBy(b => Owner(lines, b.Line)).OrderBy(g => g.Key)
                .Where(g => g.First().Section != Waiting && g.Any(b => b.Ticked) && !g.Any(b => b.Ticked && b.Recommends))
                .Select(g => WorkLine(g.First().Title, [.. g.Where(b => b.Ticked)]))];
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return [$"nst could not read the ticks in {list}: {ChatWindow.Line(e.Message)}"];
        }
    }

    /// <summary>The work his ticks away from a recommendation still ask for, as nst lines and nst wait show it under his lines;
    /// empty when none is left.</summary>
    public static string CarryBlock(string list)
    {
        var pending = Pending(list);
        return pending.Count == 0 ? ""
            : $"Ticked in {list} away from the recommendation, work to carry out; each stays here until nst settle names its ticked key once the work is done:\n" + string.Join("\n", pending) + "\n";
    }

    /// <summary>The line of the item that owns the option at line.</summary>
    static int Owner(List<string> lines, int line)
    {
        for (var i = line; i >= 0; i--) if (Item.IsMatch(lines[i])) return i;
        throw new InvalidOperationException($"the option at line {line + 1} is under no item line");
    }

    static Box One(IReadOnlyList<Box> boxes, string key, string list)
    {
        var found = boxes.Where(b => b.Key == key.Trim()).ToList();
        return found.Count switch
        {
            1 => found[0],
            0 => throw new InvalidOperationException($"no option {key} in {list}"),
            _ => throw new InvalidOperationException($"{found.Count} options hold key {key} in {list} (lines {string.Join(", ", found.Select(b => b.Line + 1))}); nst changes none of them"),
        };
    }

    /// <summary>Every option box in the list's lines, with its item's title and its section.</summary>
    public static List<Box> Boxes(IReadOnlyList<string> lines)
    {
        var boxes = new List<Box>();
        var (section, title) = ("", "");
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.TrimEnd() == "%%") break;
            if (line.StartsWith("## ", StringComparison.Ordinal)) (section, title) = (line.Trim(), "");
            else if (Item.Match(line) is { Success: true } item) title = item.Groups["title"].Value;
            else if (Option.Match(line) is { Success: true } m && title.Length > 0)
            {
                var text = m.Groups["text"].Value.Trim();
                var recommends = text.StartsWith(Recommended, StringComparison.Ordinal);
                boxes.Add(new(m.Groups["key"].Value, m.Groups["box"].Value != " ", recommends, recommends ? text[Recommended.Length..].Trim() : text, title, section, i));
            }
        }
        return boxes;
    }

    /// <summary>The lines from section's heading to the next heading or the hidden block; refused when list has no such section.</summary>
    static (int Start, int End) Section(List<string> lines, string section, string list)
    {
        var start = lines.FindIndex(l => l.Trim() == section);
        if (start < 0) throw new InvalidOperationException($"{list} has no section {section}");
        var end = lines.FindIndex(start + 1, l => l.StartsWith("## ", StringComparison.Ordinal) || l.TrimEnd() == "%%");
        return (start, end < 0 ? lines.Count : end);
    }

    static List<string> Split(string text) => [.. text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')];

    /// <summary>Writes lines over the list whole, in its own encoding and line end, through a temporary file that replaces it; called
    /// only inside ListLock.Hold of that list, on the reading taken there.</summary>
    static void Save(TextFile file, List<string> lines) => file.Replace(string.Join(file.Ending ?? "\n", lines));

    /// <summary>Where nst keeps, per decision list, each ticked key it handed the producer and when: beside the machine file.</summary>
    static string Handed() => Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "decision-ticks.json");

    /// <summary>Where withdraw keeps each entry it took back, with the time and why: beside the machine file, with nst's other state,
    /// so a test home keeps its own.</summary>
    static string WithdrawalLog() => Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "decision-withdrawals.md");

    /// <summary>The boxes of list whose tick changed since this was last called for it, as one block for the producer's engine, or
    /// empty when none did; each ticked key is remembered with the time it was handed, and an unticked one is forgotten, so a box
    /// he unticks and later ticks again is handed again, since each tick is his decision at that time.</summary>
    public static string Ticks(string list) => Ticks(list, Handed(), DateTime.Now);

    public static string Ticks(string list, string handedFile, DateTime now)
    {
        List<Box> boxes;
        try { boxes = Boxes(Split(TextFile.Load(list).Text)); }
        catch (InvalidOperationException e) { return $"nst could not read the ticks in {list}: {e.Message}\n"; }
        var all = File.Exists(handedFile) ? JsonNode.Parse(File.ReadAllText(handedFile)) as JsonObject ?? [] : [];
        var was = all[list] as JsonObject ?? [];
        var ticked = boxes.Where(b => b.Ticked).GroupBy(b => b.Key).Select(g => g.First()).ToList();
        var newly = ticked.Where(b => !was.ContainsKey(b.Key)).ToList();
        var gone = was.Select(p => p.Key).Where(k => ticked.All(b => b.Key != k)).ToList();
        if (newly.Count == 0 && gone.Count == 0) return "";
        var kept = new JsonObject();
        foreach (var b in ticked) kept[b.Key] = was[b.Key] is JsonValue v ? v.GetValue<string>() : now.ToString("o", CultureInfo.InvariantCulture);
        all[list] = kept;
        Directory.CreateDirectory(Path.GetDirectoryName(handedFile)!);
        File.WriteAllText(handedFile, all.ToJsonString(), new UTF8Encoding(false));
        var text = new StringBuilder($"His ticks in {list} changed since your last turn:\n");
        foreach (var b in newly) text.AppendLine($"- ticked {b.Key}{(b.Recommends ? " (the recommendation)" : "")}: {b.Title}: {b.Text}");
        foreach (var k in gone) text.AppendLine(boxes.FirstOrDefault(b => b.Key == k) is { } left ? $"- unticked {k}: {left.Title}: {left.Text}" : $"- {k} left the list (settled)");
        text.AppendLine("Carry out each ticked option. say and wait settle by themselves each entry his ticks decided, as settle-ticked does, and print what they dropped; commit the list with those lines. Change the list only through decide, tick, untick, settle, settle-ticked and withdraw.");
        return text.ToString();
    }
}
