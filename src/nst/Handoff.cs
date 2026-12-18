using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The handoff's limits: the longest task, the orders out with consumers at once, the tries to hand one order, a consumer's time for its result,
/// and how long a failed send is looked for in the consumer's transcript.</summary>
public sealed record HandoffLimits(int TaskMax, int ConsumerMax, int HandTries, int ResultMs, int DeliveryMs)
{
    /// <summary>The limits Directory.Build.props sets; the delivery wait is the chat window's, for the same reason as its C11.</summary>
    public static HandoffLimits Configured() =>
        new(Settings.Positive("OrderTaskMax"), Settings.Positive("ConsumerMax"), Settings.Positive("OrderHandTries"), Settings.Positive("OrderResultMs"),
            Settings.Positive("ChatDeliveryMs"));
}

/// <summary>Where an order got to; Done and Failed end it.</summary>
/// <remarks>Left is an order nst up found open from before it with no consumer tab running it: it waits for the producer, which hands it
/// again with order-again or ends it with order-cancel; order-again hands a Failed order again too when it ended with no result;
/// Cancelled is one the producer ended.</remarks>
public enum OrderState { Queued, Handing, Handed, Done, Failed, Left, Cancelled }

/// <summary>One order in the journal: its id, folder, task and state, and how far the handoff got with it.</summary>
public sealed record OrderRecord(long Id, string Folder, string Task, OrderState State)
{
    /// <summary>How many tries to hand the order were made.</summary>
    public int Tries { get; init; }

    /// <summary>The consumer transcript position read so far.</summary>
    public long Mark { get; init; }

    /// <summary>When the task reached the consumer; the result time runs from here.</summary>
    public DateTimeOffset? HandedAt { get; init; }

    /// <summary>When this try's send failed; until the delivery wait from here is over, the transcript decides whether the consumer has the task.</summary>
    public DateTimeOffset? SendFailedAt { get; init; }

    /// <summary>The result of a Done order.</summary>
    public string? Result { get; init; }

    /// <summary>The path of the result document a Done order's consumer sent the producer.</summary>
    public string? Report { get; init; }

    /// <summary>The result document nst named for this order alone, unique per session and id, which its task gives the consumer
    /// and which the order's result is read from; null for an order journaled before nst named one.</summary>
    public string? Document { get; init; }

    /// <summary>The consumer's nst agent session, once the handoff found it, which consumer-reopen resumes.</summary>
    public string? Session { get; init; }

    /// <summary>Why a Failed order failed, or why the last try was spent.</summary>
    public string? Reason { get; init; }

    /// <summary>Whether its waits line was printed.</summary>
    public bool Waited { get; init; }

    /// <summary>Whether its handed line was printed.</summary>
    public bool Announced { get; init; }

    /// <summary>Whether its end line was printed.</summary>
    public bool Reported { get; init; }

    /// <summary>How many times its consumer ended without a result document and was sent back to write one.</summary>
    public int Returns { get; init; }

    /// <summary>Whether the producer said its consumer only researches, so the consumer runs SonnetProgram.</summary>
    public bool Research { get; init; }

    /// <summary>The label of the tab its consumer works in when, in an older journal, it took over the idle worker of an earlier
    /// order; null for a tab of its own, consumer-id, which every order nst journals now gets.</summary>
    public string? Tab { get; init; }

    /// <summary>When the tab its consumer works in opened, and with it the consumer's nst agent session; an order of an older journal
    /// that took over an idle worker carries that worker's time. Null for an order journaled before nst kept it.</summary>
    public DateTimeOffset? Opened { get; init; }

    /// <summary>Whether an older nst kept its worker as the one idle worker; read only from older journals, since no worker is kept
    /// idle now, and cleared, with its worker cleared away, on the first Release.</summary>
    public bool Idle { get; init; }

    /// <summary>Whether an older nst kept its folder as an empty slot; read only from older journals, and cleared, with its worktree
    /// removed, on the first Release.</summary>
    public bool Slot { get; init; }

    /// <summary>When an older nst made its folder an empty slot; read only from older journals, and cleared with Slot on the first Release.</summary>
    public DateTimeOffset? EmptySince { get; init; }

    /// <summary>What a cancelled order's consumer had done when order-cancel ended it: the commits it made, on which branch, which
    /// of them are on origin, and a change left uncommitted, so the producer knows what to take back.</summary>
    public string? Work { get; init; }

    /// <summary>Whether a cancelled order's worktree waits for the handoff to remove it, as a finished worker's is.</summary>
    public bool Removing { get; init; }

    /// <summary>Whether a done order's consumer was still working when its tell ended the order, so its tab closes and its worktree
    /// is cleared once its turn ends, its agent exits or its tab is gone, and not while it works.</summary>
    public bool Clearing { get; init; }
}

/// <summary>One checked work order: the folder a consumer works in, its task, and whether its consumer only researches.</summary>
public sealed class WorkOrder
{
    WorkOrder(string folder, string task, bool research) => (Folder, Task, Research) = (folder, task, research);

    /// <summary>The folder's full path, without a trailing separator.</summary>
    public string Folder { get; }

    public string Task { get; }

    /// <summary>Whether the consumer only researches, so it runs SonnetProgram.</summary>
    public bool Research { get; }

    /// <summary>The order nst order makes of its arguments; one it cannot take is refused with an InvalidOperationException naming why.</summary>
    public static WorkOrder Parse(string folder, string task, int taskMax, bool research = false)
    {
        var full = Refusal(folder) is { } why ? throw new InvalidOperationException(why) : FullFolder(folder);
        task = task.Replace("\r\n", "\n", StringComparison.Ordinal);
        for (var i = 0; i < task.Length; i++)
        {
            var c = task[i];
            if (char.IsControl(c) && c is not '\t' and not '\n')
                throw new InvalidOperationException($"the task holds the control character U+{(int)c:X4}; nothing was journaled");
            if (char.IsHighSurrogate(c) && i + 1 < task.Length && char.IsLowSurrogate(task[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c))
                throw new InvalidOperationException($"the task holds the lone surrogate U+{(int)c:X4}, which is not valid Unicode; nothing was journaled");
        }
        if (string.IsNullOrWhiteSpace(task)) throw new InvalidOperationException("the task is blank; nothing was journaled");
        if (task.Length > taskMax)
            throw new InvalidOperationException($"the task is {task.Length} UTF-16 code units, over the limit of {taskMax}; nothing was journaled");
        return new(full, task, research);
    }

    /// <summary>Why folder cannot be an order's folder, or null when it can.</summary>
    static string? Refusal(string folder)
    {
        if (folder.Any(char.IsControl))
            return $"the folder {string.Concat(folder.Select(c => char.IsControl(c) ? $"U+{(int)c:X4}" : c.ToString()))} holds a control character; nothing was journaled";
        if (!Path.IsPathFullyQualified(folder)) return $"the folder {folder} is not a full path, such as C:\\work\\repo; nothing was journaled";
        var full = FullFolder(folder);
        if (Directory.Exists(full)) return null;
        return File.Exists(full)
            ? $"the folder {folder} is a file, not a folder; nothing was journaled"
            : $"the folder {folder} does not exist; nothing was journaled";
    }

    static string FullFolder(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
}

/// <summary>The JSON file holding every order and its state, replaced whole on each change.</summary>
/// <remarks>Every read and change holds a named mutex derived from the file's full path, so processes never interleave.</remarks>
public sealed class OrderJournal
{
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    readonly string file;

    readonly string lockName;

    public OrderJournal(string file)
    {
        this.file = Path.GetFullPath(file);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(this.file.ToUpperInvariant()));
        lockName = @"Global\nst-orders-" + Convert.ToHexString(hash, 0, 16);
    }

    /// <summary>The order journal file of the agents' session, beside its chat journal in the machine file's folder.</summary>
    public static string Of(string session) =>
        Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, session + ".orders.json");

    /// <summary>The order journals of the other sessions, newest written first, each with its session's name: those beside this
    /// session's and those in the folders directly below, where a session run from a machine file of its own keeps its journal.</summary>
    public static IEnumerable<(string Session, OrderJournal Journal)> Earlier(string session)
    {
        const string end = ".orders.json";
        var own = Path.GetFullPath(Of(session));
        var folder = new DirectoryInfo(Path.GetDirectoryName(own)!);
        List<FileInfo> files;
        try
        {
            files = folder.Exists
                ? folder.EnumerateDirectories().Prepend(folder).SelectMany(d => { try { return d.GetFiles("*" + end); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } })
                    .Where(f => !string.Equals(f.FullName, own, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.LastWriteTimeUtc).ToList()
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { files = []; }
        return files.Select(f => (f.Name[..^end.Length], new OrderJournal(f.FullName)));
    }

    /// <summary>Every order in the journal, in id order.</summary>
    public IReadOnlyList<OrderRecord> Records() => Locked(Read);

    /// <summary>Journals order as Queued under the next id, even while another process adds one; returns its record. document,
    /// when given, names the order's result document from its id, and the task then ends with the line that gives it the consumer.</summary>
    public OrderRecord Add(WorkOrder order, Func<long, string>? document = null) => Locked(() =>
    {
        var records = Read();
        var id = records.Count == 0 ? 1 : records[^1].Id + 1;
        var named = document?.Invoke(id);
        var task = named is null ? order.Task : OrderShape.WithDocument(order.Task, named);
        var record = new OrderRecord(id, order.Folder, task, OrderState.Queued) { Research = order.Research, Document = named };
        Write(records.Append(record));
        return record;
    });

    /// <summary>Replaces the record with record's id.</summary>
    public void Put(OrderRecord record) => Locked(() =>
    {
        Write(Read().Where(r => r.Id != record.Id).Append(record).OrderBy(r => r.Id));
        return true;
    });

    T Locked<T>(Func<T> act)
    {
        using var one = new Mutex(false, lockName);
        try { one.WaitOne(); }
        catch (AbandonedMutexException) { }
        try { return act(); }
        finally { one.ReleaseMutex(); }
    }

    List<OrderRecord> Read()
    {
        if (!File.Exists(file)) return [];
        try
        {
            string text;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Utf8))
                text = reader.ReadToEnd();
            if ((Settings.Json(text) as JsonObject)?["orders"] is not JsonArray orders)
                throw new InvalidOperationException("it holds no orders list");
            return orders.Select(Record).OrderBy(r => r.Id).ToList();
        }
        catch (FileNotFoundException) { return []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            throw new InvalidOperationException($"order journal {file} cannot be read: {e.Message}", e);
        }
    }

    /// <summary>Replaces the file with records, written beside it and moved over it, so a crash leaves the old file or the new one.</summary>
    void Write(IEnumerable<OrderRecord> records)
    {
        var text = Reply.Text(new JsonObject { ["orders"] = new JsonArray(records.Select(Node).ToArray()) });
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var next = $"{file}.{Guid.NewGuid():N}.partial";
        try
        {
            using (var stream = new FileStream(next, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(Utf8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }
            File.Move(next, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            File.Delete(next);
            throw new InvalidOperationException($"order journal {file} cannot be written: {e.Message}", e);
        }
    }

    static JsonNode Node(OrderRecord r)
    {
        var node = new JsonObject
        {
            ["id"] = r.Id, ["folder"] = r.Folder, ["task"] = r.Task, ["state"] = r.State.ToString(), ["tries"] = r.Tries, ["mark"] = r.Mark,
            ["waited"] = r.Waited, ["announced"] = r.Announced, ["reported"] = r.Reported,
        };
        if (r.HandedAt is { } at) node["handedAt"] = at.ToString("O", CultureInfo.InvariantCulture);
        if (r.SendFailedAt is { } failed) node["sendFailedAt"] = failed.ToString("O", CultureInfo.InvariantCulture);
        if (r.Result is not null) node["result"] = r.Result;
        if (r.Report is not null) node["report"] = r.Report;
        if (r.Document is not null) node["document"] = r.Document;
        if (r.Session is not null) node["session"] = r.Session;
        if (r.Returns > 0) node["returns"] = r.Returns;
        if (r.Reason is not null) node["reason"] = r.Reason;
        // Written only when set: a record without it is an order whose consumer runs AgentProgram.
        if (r.Research) node["research"] = true;
        if (r.Tab is not null) node["tab"] = r.Tab;
        if (r.Idle) node["idle"] = true;
        if (r.Slot) node["slot"] = true;
        if (r.EmptySince is { } empty) node["emptySince"] = empty.ToString("O", CultureInfo.InvariantCulture);
        if (r.Work is not null) node["work"] = r.Work;
        if (r.Removing) node["removing"] = true;
        if (r.Clearing) node["clearing"] = true;
        return node;
    }

    static OrderRecord Record(JsonNode? node)
    {
        var o = node as JsonObject ?? throw new InvalidOperationException("an order is not an object");
        T Field<T>(string key) => o[key] is JsonValue v && v.TryGetValue<T>(out var value)
            ? value : throw new InvalidOperationException($"an order has no {typeof(T).Name} {key}");
        T? Optional<T>(string key) where T : class => o[key] is null ? null : Field<T>(key);
        var state = Field<string>("state");
        if (!Enum.TryParse<OrderState>(state, out var parsed) || !Enum.IsDefined(parsed) || parsed.ToString() != state)
            throw new InvalidOperationException($"an order has the unknown state {state}");
        DateTimeOffset? Moment(string key) => Optional<string>(key) is { } at
            ? DateTimeOffset.ParseExact(at, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : null;
        return new(Field<long>("id"), Field<string>("folder"), Field<string>("task"), parsed)
        {
            Tries = Field<int>("tries"),
            Mark = Field<long>("mark"),
            HandedAt = Moment("handedAt"),
            SendFailedAt = Moment("sendFailedAt"),
            Result = Optional<string>("result"),
            Report = Optional<string>("report"),
            Document = Optional<string>("document"),
            Session = Optional<string>("session"),
            Returns = o["returns"] is null ? 0 : Field<int>("returns"),
            Reason = Optional<string>("reason"),
            Waited = Field<bool>("waited"),
            Announced = Field<bool>("announced"),
            Reported = Field<bool>("reported"),
            Research = o["research"] is not null && Field<bool>("research"),
            Tab = Optional<string>("tab"),
            Idle = o["idle"] is not null && Field<bool>("idle"),
            Slot = o["slot"] is not null && Field<bool>("slot"),
            EmptySince = Moment("emptySince"),
            Work = Optional<string>("work"),
            Removing = o["removing"] is not null && Field<bool>("removing"),
            Clearing = o["clearing"] is not null && Field<bool>("clearing"),
        };
    }
}

/// <summary>A consumer agent as the handoff reaches it, through the same calls as the producer's.</summary>
public interface IConsumerLink : IProducerLink;

/// <summary>The agents' session as the handoff sees it; any call throws SessionGone once the session is gone.</summary>
public interface IConsumerTabs
{
    /// <summary>Opens a tab labeled label in folder whose consumer agent runs with nst's actions as its only tools, on SonnetProgram
    /// when research says it only researches, else on AgentProgram.</summary>
    /// <remarks>An InvalidOperationException means no tab opened, and none is left open.</remarks>
    IConsumerLink Open(string folder, string label, bool research);

    /// <summary>The consumer agent of the open tab labeled label, or null when no such tab is open.</summary>
    IConsumerLink? Find(string label);

    /// <summary>Closes the tab labeled label; a tab that is not open is no failure.</summary>
    void Close(string label);

    /// <summary>The terminals open in folder, each with its handle and the agent it runs, empty for an empty shell; none where the
    /// tabs cannot list a folder's terminals.</summary>
    /// <remarks>An InvalidOperationException says the terminals could not be listed.</remarks>
    IReadOnlyList<FolderTerminal> Terminals(string folder) => [];

    /// <summary>Closes the terminal handle and its tab; one already gone is no failure.</summary>
    void CloseTerminal(string handle) { }

    /// <summary>Whether the tabs' host lists folder as a worktree of its own, so RemoveWorktree removes it there.</summary>
    bool ListsWorktree(string folder) => false;

    /// <summary>Removes the worktree folder through the tabs' host, keeping its branch; null once removed, else why it was kept.</summary>
    string? RemoveWorktree(string folder) => $"the tabs remove no worktree, so {folder} stays";
}

/// <summary>One terminal open in a folder: its handle, and the agent it runs, empty when it is an empty shell.</summary>
public sealed record FolderTerminal(string Handle, string Agent);

/// <summary>The handoff: hands each journaled order to a consumer tab and prints, in the chat pane, that it was handed and how it ended.</summary>
/// <remarks>One thread calls Step; the pane is written only from inside Step.</remarks>
public sealed class Handoff(IChatPane pane, IConsumerTabs tabs, OrderJournal journal, HandoffLimits limits, TimeProvider clock, IWorkFolders? folders = null)
{
    /// <summary>The pane closed, so nothing more can be shown.</summary>
    sealed class PaneClosed(IOException e) : Exception(e.Message, e);

    /// <summary>The orders as last journaled, in id order.</summary>
    List<OrderRecord> orders = [];

    /// <summary>The order whose try is under way, as it was before that try; a gone session puts it back.</summary>
    OrderRecord? before;

    /// <summary>The consumer link each handed order was sent to or found at in this run, by order id, until the order ends.</summary>
    readonly Dictionary<long, IConsumerLink> links = [];

    /// <summary>Set once the pane closed or the session went, after which Step does nothing.</summary>
    bool stopped;

    /// <summary>Whether Step stopped for good, because the pane closed or the session is gone.</summary>
    public bool Stopped => stopped;

    /// <summary>Null on Windows; elsewhere, why the handoff does not run.</summary>
    public static string? Unsupported() => OperatingSystem.IsWindows() ? null : "the handoff runs on Windows only";

    [NstAction("order", "journal a work order for a consumer agent working in folder, a full path; nst writes its task from " + OrderShape.Inputs + "; " + Decide.DecidedInput + ", where the folder a decision comes from is the order's folder, and the task tells the consumer of them; the task then ends with a 예전 기록 section, at most five earlier records of the same kind of work as file:line: the line, one a file, the places under Home's .wiki and tmp, such as earlier orders' result documents and decision files, that name the purpose's and fixes' words best, clones, scratch folders and test homes left out, the consumer told to read them first and to write in its result document why when it does otherwise, and no section when none is found or the search fails or takes over five seconds; the consumer can do only what nst's actions allow; research, as --research, when the consumer only researches and changes nothing, so it runs SonnetProgram, while any other runs AgentProgram; the chat tab's handoff hands it on; nst names the order's result document itself, Home's tmp/orders/<session>/<id>_result.md, unique per session and id, makes its folder and puts its path last in the task, so no consumer writes over another order's result: a result path written in fixes or done is not needed, and nst's own is used still; the order is done once its consumer tells that path; an order that names a report (output/reports or 보고서) or an explanation document (output/explanations or 설명 문서) gets that document's template written beside the result document, <id>_report_form.md or <id>_explanation_form.md, and named in the task for its consumer to copy and fill; print its id, its result document, the decision list entries it wrote and the templates it wrote as JSON. Launch every worker through order, so nst keeps its lifecycle: on a repository's own checkout each order gets a new worktree, and a worktree you name is kept, with never two working sessions in one; when an order is done nst closes the hidden Unity editor it started in its worktree, then its consumer tab and the empty shell tabs on its worktree, and removes the worktree once it holds no uncommitted change, leaving its branch, else keeps it and writes what stays into the result document under ## 남은 worktree; a consumer main's worker is kept with the order its worker call names, its nst agent and the claude in its tab ended and its tab closed once its answer is delivered, even when they still run; a worker whose call named no order ends with an order that ends, done, cancelled or handed again, when that order's consumer main tab hired it after the order was handed and before it ended, yet only once its answer was delivered when another open order of that main had been handed before it was hired; and when that order ends each worktree of its workers is removed, only the files under its Unity editor's own folders (Library, Temp, Logs, UserSettings, obj) dropped and every other uncommitted file moved under <id>_left beside the result document, the assets and settings the editor may have rewritten by itself under its editor_rewrites/, all named under ## 남은 worktree, so no worker worktree stays without a tab; a repository's consumer main tab never closes", 3)]
    public static int Order(TextWriter output, string folder, string purpose, string fixes, string done, string decided, string research = "")
    {
        if (Unsupported() is { } why) { output.WriteLine("nst: " + why); return 1; }
        long id;
        string document;
        IReadOnlyList<Decide.Kept> kept;
        IReadOnlyList<string> forms;
        try
        {
            // The decisions are read and the order checked whole before anything is written, so a refused order leaves no entry,
            // and the entries are in his list before the order goes out.
            var decisions = Decide.Parse(decided);
            var task = OrderShape.Task(purpose, fixes, done);
            // An order in a tool repository's folder keeps every decision inner, whatever its changes say.
            var tool = Decide.ToolRepository(folder);
            if (Decide.Told(decisions, tool) is { Length: > 0 } told) task += "\n" + told;
            var home = AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory);
            var session = AgentPanes.SessionName(home);
            var max = HandoffLimits.Configured().TaskMax;
            // The earlier records of the same kind of work end the task, so the consumer starts from them; a section that would put
            // the task over the limit is left out, so the records never refuse an order.
            if (OrderRecords.Section(home, purpose, fixes) is { Length: > 0 } records)
                try
                {
                    WorkOrder.Parse(folder, OrderShape.WithDocument(task + "\n" + records, OrderShape.Document(home, session, long.MaxValue)), max);
                    task += "\n" + records;
                }
                catch (InvalidOperationException) { }
            // The task is checked with its result document line as long as any id makes it, so the journaled task is never over the limit.
            WorkOrder.Parse(folder, OrderShape.WithDocument(task, OrderShape.Document(home, session, long.MaxValue)), max);
            var order = WorkOrder.Parse(folder, task, max, AgentPanes.Researches(research));
            Directory.CreateDirectory(OrderShape.Documents(home, session));
            // The decisions he sees are in his list before the order goes out; the inner ones go into its own result document,
            // which is named only once the journal gives the order its id.
            var at = DateTime.Now;
            var shown = tool ? [] : Decide.Keep([.. decisions.Where(d => !Decide.Inner(d))], at);
            var record = new OrderJournal(OrderJournal.Of(session)).Add(order, n => OrderShape.Document(home, session, n));
            (id, document) = (record.Id, record.Document!);
            // The template of a report or an explanation document the order names lies beside its result document before it is handed.
            forms = DocumentForm.Lay(record.Task, document);
            kept = [.. shown, .. Decide.Keep([.. decisions.Where(d => tool || Decide.Inner(d))], at, document, tool: tool)];
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { output.WriteLine("nst: " + ChatWindow.Line(e.Message)); return 1; }
        var reply = new JsonObject
        {
            ["id"] = id,
            ["document"] = document,
            ["decided"] = kept.Count == 0 ? "none" : new JsonArray([.. kept.Select(e => (JsonNode)e.Said())]),
        };
        if (forms.Count > 0) reply["templates"] = new JsonArray([.. forms.Select(f => (JsonNode)f)]);
        Reply.Write(output, reply);
        return 0;
    }

    [NstAction("order-status", "print what the order journal holds for order id: its state, its consumer tab, and its result or why it failed; look an order up here yourself before you answer about it; session, such as nst-2dcc83ffbe42, names the earlier session the order came from, whose journal is then read even when this session holds the same id", 3)]
    public static int Status(TextWriter output, string id, string session = "")
    {
        var here = AgentPanes.SessionName(AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory));
        if (Holding(output, here, id, session) is not { } held) return 1;
        var (journal, earlier, own) = held;
        var code = Status(output, journal, id);
        if (code == 0)
            output.WriteLine(earlier is null ? $"session: {here}, this one"
                : own ? $"session: {earlier}, an earlier one; this session {here} holds an order {ChatWindow.Line(id)} of its own"
                : $"session: {earlier}, an earlier one; this session {here} journaled no order {ChatWindow.Line(id)}");
        return code;
    }

    /// <summary>The journal that holds order id, with the name of the earlier session it is of, or null for this session's, and
    /// whether this session holds the id itself. With no session named: this session's when it holds the id, else the newest
    /// earlier session's that does; this session's, which then says there is none, when no journal holds it. With one named:
    /// that session's journal, or null, with the reason written, when no journal of that name is found.</summary>
    /// <remarks>This session's order wins an id both hold unless the earlier session is named, so an order the producer journaled is
    /// never hidden by an older one, and the older one is still reached.</remarks>
    static (OrderJournal Journal, string? Earlier, bool Own)? Holding(TextWriter output, string here, string id, string session)
    {
        var current = new OrderJournal(OrderJournal.Of(here));
        var numbered = long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n);
        var own = numbered && current.Records().Any(r => r.Id == n);
        var named = session.Trim();
        if (named.Length == 0 ? !numbered || own : string.Equals(named, here, StringComparison.OrdinalIgnoreCase)) return (current, null, own);
        (OrderJournal Journal, string Name)? first = null;
        foreach (var (name, journal) in OrderJournal.Earlier(here))
        {
            if (named.Length > 0 && !string.Equals(name, named, StringComparison.OrdinalIgnoreCase)) continue;
            if (named.Length > 0) first ??= (journal, name);
            try
            {
                if (numbered && journal.Records().Any(r => r.Id == n)) return (journal, name, own);
            }
            // An earlier journal that cannot be read holds no order to reach; the next one is tried.
            catch (InvalidOperationException) { }
        }
        if (named.Length == 0) return (current, null, own);
        // The named session's journal then says itself that it holds no such order.
        if (first is { } f) return (f.Journal, f.Name, own);
        output.WriteLine($"nst: no order journal of a session {ChatWindow.Line(named)} is found beside this session's or in the folders directly below; this session is {here}");
        return null;
    }

    /// <summary>The label of order id's consumer tab in this session: consumer-id, or, for an order of the earlier session whose id
    /// this session holds too, consumer-id-session, which names where it is from and is no order's label here.</summary>
    static string Label(long id, string? earlier, bool own) => earlier is not null && own ? $"consumer-{id}-{earlier}" : $"consumer-{id}";

    [NstAction("consumer-tab", "print the last lines order id's consumer tab shows, as Herdr reads them, so you see what its consumer did without asking the owner to look; session, such as nst-2dcc83ffbe42, names the earlier session of an order consumer-reopen opened again, whose tab is then the one read", 3)]
    public static int Tab(TextWriter output, string id, string session = "")
    {
        var here = AgentPanes.SessionName(AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory));
        string? label = null;
        if (session.Trim().Length > 0 && long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            // The same label consumer-reopen gave the tab of that session's order.
            if (Holding(output, here, id, session) is not { } held) return 1;
            label = Label(n, held.Earlier, held.Own);
        }
        // An order of an older journal that took over an idle worker works in that worker's tab.
        else if (long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var own)
            && new OrderJournal(OrderJournal.Of(here)).Records().FirstOrDefault(r => r.Id == own) is { Tab: { } took })
            label = took;
        return TabIn(output, id, here, label);
    }

    /// <summary>Prints the last lines of the tab labelled label in session, or of order id's consumer tab when none is given.</summary>
    static int TabIn(TextWriter output, string id, string session, string? label)
    {
        var lines = Math.Min(Settings.Positive("TabReadLines"), Actions.MaxOutputLines - Actions.ReasonLines - 1);
        if (InOrca(session, Settings.Machine()) is { } tabs)
            return Tab(output, id, tabs.Screen, lines, Actions.MaxOutputChars - Actions.ReasonChars, label);
        var herdr = Herdr.Pinned();
        string? Read(string label) =>
            herdr.Tabs(session).FirstOrDefault(t => t.Label == label).Tab is { Length: > 0 } tab && herdr.Agents(session).FirstOrDefault(a => a.Tab == tab).Pane is { Length: > 0 } pane
                ? herdr.Read(new Herdr.Session(session, pane), pane)
                : null;
        return Tab(output, id, Read, Math.Min(Settings.Positive("TabReadLines"), Actions.MaxOutputLines - Actions.ReasonLines - 1), Actions.MaxOutputChars - Actions.ReasonChars, label);
    }

    /// <summary>Prints at most lines of the last lines read gives for order id's consumer tab, and no more characters than chars;
    /// refused when id is no order id or its tab is not open. The tab is the one labelled tab, or consumer-id when none is given.</summary>
    public static int Tab(TextWriter output, string id, Func<string, string?> read, int lines, int chars, string? tab = null)
    {
        if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            output.WriteLine($"nst: consumer-tab takes an order id, not {ChatWindow.Line(id)}");
            return 1;
        }
        var label = tab ?? $"consumer-{n}";
        if (read(label) is not { } text)
        {
            output.WriteLine($"nst: no tab {label} is open; order-status {n} tells how its order ended");
            return 1;
        }
        var all = text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Select(ChatWindow.Escaped).ToArray();
        // The last lines that fit the caps, so the newest ones are never the ones cut.
        var kept = new List<string>();
        var left = chars - 100;
        for (var i = all.Length - 1; i >= 0 && kept.Count < lines && left - all[i].Length - 1 >= 0; i--)
        {
            kept.Insert(0, all[i]);
            left -= all[i].Length + 1;
        }
        output.WriteLine($"{label}: its last {kept.Count} of {all.Length} lines");
        foreach (var line in kept) output.WriteLine(line);
        return 0;
    }

    /// <summary>Marks Left every open order of journal whose consumer tab tabOpen does not find open, so no handoff hands it out by
    /// itself; returns their ids.</summary>
    public static IReadOnlyList<long> Leave(OrderJournal journal, Func<string, bool> tabOpen)
    {
        var left = new List<long>();
        foreach (var r in journal.Records())
            if (r.State is OrderState.Queued or OrderState.Handing or OrderState.Handed && !tabOpen(Label(r)))
            {
                journal.Put(r with { State = OrderState.Left, Reason = $"left from before nst up at {DateTime.Now:HH:mm} while {r.State.ToString().ToLowerInvariant()}; it waits for the producer" });
                left.Add(r.Id);
            }
        return left;
    }

    static OrderJournal Journal() => new(OrderJournal.Of(AgentPanes.SessionName(AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory))));

    [NstAction("orders-left", "list the orders nst up left from an earlier session, which no consumer works on and nst does not hand out by itself; hand one again with order-again or end it with order-cancel", 3)]
    public static int Left(TextWriter output) => Left(output, Journal());

    /// <summary>Prints each left order of journal, its folder and task on one line.</summary>
    public static int Left(TextWriter output, OrderJournal journal)
    {
        var left = journal.Records().Where(r => r.State == OrderState.Left).ToList();
        if (left.Count == 0) output.WriteLine("no order is left");
        foreach (var r in left) output.WriteLine($"order [{r.Id}] in {r.Folder}: {ChatWindow.Line(r.Task)}");
        return 0;
    }

    [NstAction("order-again", "hand order id out again, as a new try of the same order: a left order, or a failed one that ended with no result, such as one whose consumer main tab closed before it told; a done or cancelled order, or one still queued or out with a consumer, is refused; a worker an earlier try hired that still runs, one whose record names this order, ends first, as order-cancel ends it, and so does a worker whose record names no order, as one whose call named none, that the consumer main tab of the earlier try hired after that try was handed, yet only one whose answer was delivered when another open order of that main had been handed before it was hired, any other such worker cleared only once its own agent ends", 3)]
    public static int Again(TextWriter output, string id)
    {
        var session = AgentPanes.SessionName(AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory));
        var journal = new OrderJournal(OrderJournal.Of(session));
        // A worker an earlier try of the order hired and that still runs ends before the new try is queued, so the two never work at once.
        if (journal.Records().FirstOrDefault(x => x.Id.ToString(CultureInfo.InvariantCulture) == id.Trim()) is { } r && Again(r)) EndWorkers(output, session, journal, id, "handed out again as a new try");
        return Again(output, journal, id);
    }

    /// <summary>Whether order r may be handed again: a left order, or a failed one that ended with no result document.</summary>
    public static bool Again(OrderRecord r) => r.State == OrderState.Left || r.State == OrderState.Failed && r.Report is null;

    /// <summary>Queues order id of journal again from its start, when it is left or failed with no result; refused for any other order.</summary>
    public static int Again(TextWriter output, OrderJournal journal, string id)
    {
        if (Find(output, journal, id) is not { } r) return 1;
        if (!Again(r))
        {
            output.WriteLine($"nst: order {r.Id} is {r.State}{(r.State == OrderState.Failed ? " with a result" : "")}; only a left order, or a failed one that ended with no result, is handed again");
            return 1;
        }
        var was = r.State;
        journal.Put(r with { State = OrderState.Queued, Mark = 0, HandedAt = null, SendFailedAt = null, Announced = false, Reported = false, Waited = false, Reason = null, Tries = 0, Returns = 0, Removing = false });
        output.WriteLine($"order [{r.Id}]: {was.ToString().ToLowerInvariant()}, queued again; the chat tab's handoff hands it on");
        return 0;
    }

    [NstAction("order-cancel", "cancel order id for reason, so it is never handed out again; a done order stays done; an order still queued is cancelled in the journal alone; an order out with a consumer tab of its own has that consumer ended first, its tab closed and the claude in it with it, and is cancelled only once the tab is gone; an order handed to a repository's consumer main never closes that main while another order stands on it: one that waits behind the order it works on is cancelled in the journal and the main is sent the cancel notice too, since its line may already be in the main's session, and a line of it not handed yet is skipped; the one it works on is cancelled by the notice to stop that work and go on with its next order, its tab closed only when no other order stands on it; each case prints what it did; then it prints, and keeps for order-status, what the consumer had committed since it was handed the order, on which branch and which commits are already on origin, so you know what to take back, since nst reverts nothing; the chat tab's handoff then removes its worktree as a finished worker's, when it holds no uncommitted change and no commit missing from origin; every worker whose record names the order, one a consumer main's worker call named the order for, ends with it, as when the order ends done or is handed again, and so does a worker whose record names no order, as one whose call named none, when its record's parent is the consumer main tab the order was handed to and it was hired after the order was handed and before it was cancelled, yet only one whose answer was delivered when another open order of that main had been handed before it was hired, any other such worker cleared only once its own agent ends: its nst agent, the claude in its tab and the hidden Unity editor nst started in its worktree end, its tab closes and a waiting one leaves the worker queue; then each worktree of the order's workers, a running one's and one an earlier worker left with uncommitted files, is removed even when it holds uncommitted files: only the files under the Unity editor's own folders (Library, Temp, Logs, UserSettings, obj) are dropped, every other one is moved under <id>_left beside the order's result document, keeping its path, the assets and settings the editor may have rewritten by itself under its editor_rewrites/, with a patch of every tracked change, and all are printed and named under ## 남은 worktree there, so no worktree stays without a tab; one a tab still works in stays", 3)]
    public static int Cancel(TextWriter output, string id, string reason)
    {
        var session = AgentPanes.SessionName(AgentPanes.Home(Settings.Machine(), Environment.CurrentDirectory));
        var journal = new OrderJournal(OrderJournal.Of(session));
        var code = Cancel(output, journal, id, reason, label => EndConsumer(session, label), ConsumerWork.Of, (label, text) => SendMain(session, label, text));
        if (code == 0) EndWorkers(output, session, journal, id, "cancelled");
        return code;
    }

    /// <summary>Ends every worker whose record names order id of journal, and one whose record names no order that its consumer main tab hired while the order was handed, now doing, such as cancelled: its nst agent, the claude
    /// in its tab and the hidden Unity editor nst started in its worktree end and its tab closes, and its waiting ticket leaves the
    /// worker queue; a worktree that holds work stays, named in output and in the order's result document under ## 남은 worktree.</summary>
    static void EndWorkers(TextWriter output, string session, OrderJournal journal, string id, string doing)
    {
        if (!long.TryParse(id.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var order)) return;
        var kept = new List<(string Tree, string Why)>();
        IReadOnlyList<string> notes;
        try { notes = OrcaWorkerRecords.EndOrder(OrcaCli.Of(Settings.Machine()), session, order, kept); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"order [{order}]: nst could not end the workers hired for it: {ChatWindow.Line(e.Message)}");
            return;
        }
        if (notes.Count == 0) output.WriteLine($"order [{order}]: no worker hired for it was still out");
        foreach (var note in notes) output.WriteLine($"order [{order}]: it is {doing}, so nst ended {ChatWindow.Line(note)}");
        foreach (var (tree, why) in kept) output.WriteLine($"order [{order}]: the worktree {tree} of its worker: {ChatWindow.Line(why)}; it is named under ## 남은 worktree in its result document");
        if (journal.Records().FirstOrDefault(x => x.Id == order) is { } r) OrcaWorkerRecords.LeftWorkers(r, kept);
    }

    /// <summary>Marks order id of journal Cancelled for reason, with no consumer to end; refused for a done order.</summary>
    public static int Cancel(TextWriter output, OrderJournal journal, string id, string reason) =>
        Cancel(output, journal, id, reason, _ => null, (_, _) => null);

    /// <summary>Cancels order id of journal for reason, so its work stops: an order out with a consumer has end close that consumer's tab
    /// first, and stays as it is when end says why it could not; then work reads what the consumer did in its folder since it was handed
    /// the order, which is printed and kept with the order, and its worktree is left for the handoff to remove. Refused for a done order.</summary>
    /// <remarks>Nothing the consumer pushed is reverted: it is only named, so the producer takes it back on purpose. An order out with a
    /// repository's consumer main goes through OnMain instead, so cancelling it never ends the main's other orders; send hands that main
    /// a line, null once it took it, else why.</remarks>
    public static int Cancel(TextWriter output, OrderJournal journal, string id, string reason, Func<string, string?> end, Func<string, DateTimeOffset?, string?> work, Func<string, string, string?>? send = null)
    {
        if (Find(output, journal, id) is not { } r) return 1;
        if (r.State == OrderState.Done) { output.WriteLine($"nst: order {r.Id} is done; a done order is not cancelled"); return 1; }
        if (reason.Trim().Length == 0) { output.WriteLine("nst: give the reason the order is cancelled"); return 1; }
        var consumer = r.State is OrderState.Handing or OrderState.Handed;
        if (consumer && OrcaChain.IsMain(r.Tab)) return OnMain(output, journal, r, ChatWindow.Line(reason), end, work, send ?? ((_, _) => "nst reaches no consumer main from here"));
        string? done = null;
        if (consumer)
        {
            if (end(Label(r)) is { } why)
            {
                output.WriteLine($"nst: order {r.Id} is not cancelled: its consumer tab {Label(r)} could not be closed ({ChatWindow.Line(why)}), so its consumer may still work");
                return 1;
            }
            // The handoff may have journaled the closed tab meanwhile; the cancel goes over what it wrote, unless the order ended done.
            r = journal.Records().First(x => x.Id == r.Id);
            if (r.State == OrderState.Done) { output.WriteLine($"nst: order {r.Id} ended done before its consumer tab closed; it stays done"); return 1; }
            done = work(r.Folder, r.HandedAt ?? r.Opened);
        }
        journal.Put(r with { State = OrderState.Cancelled, Reason = ChatWindow.Line(reason), Reported = true, Work = done, Removing = consumer });
        output.WriteLine($"order [{r.Id}]: cancelled: {ChatWindow.Line(reason)}");
        if (!consumer) { output.WriteLine($"order [{r.Id}]: it was {r.State.ToString().ToLowerInvariant()} and out with no consumer, so nst cancelled it in the journal alone"); return 0; }
        output.WriteLine($"order [{r.Id}]: its consumer tab {Label(r)} was closed, and its consumer with it");
        if (done is not null) foreach (var line in done.Split('\n')) output.WriteLine($"order [{r.Id}]: consumer's work: {ChatWindow.Line(line)}");
        output.WriteLine($"order [{r.Id}]: the chat tab's handoff removes its worktree {r.Folder} as a finished worker's, when it holds no uncommitted change and no commit missing from origin; nst reverted nothing");
        return 0;
    }

    /// <summary>Cancels order r, out with the repository's consumer main in tab r.Tab, for reason, so the main's other orders go on: one
    /// that waits behind another is cancelled in the journal and send hands the main the cancel notice, since its line may already be
    /// in the main's session, while a line not handed yet is skipped; the one the main works on is cancelled by send handing the
    /// main a line to drop that work and go on with its next order, or, when no other order stands on the main, by end closing its tab
    /// as order-cancel closes a consumer's own tab. Either way it stays as it is when the main could not be reached.</summary>
    /// <remarks>The main takes its orders one at a time in the order they were handed to it, so the one it works on is the earliest
    /// handed of the orders still out with it.</remarks>
    static int OnMain(TextWriter output, OrderJournal journal, OrderRecord r, string reason, Func<string, string?> end, Func<string, DateTimeOffset?, string?> work, Func<string, string, string?> send)
    {
        var tab = r.Tab!;
        var on = journal.Records().Where(x => x.Tab == tab && x.State is OrderState.Queued or OrderState.Handing or OrderState.Handed).ToList();
        var others = on.Where(x => x.Id != r.Id).Select(x => x.Id.ToString(CultureInfo.InvariantCulture)).ToList();
        var working = on.Where(x => x.State is OrderState.Handing or OrderState.Handed).OrderBy(x => x.HandedAt ?? DateTimeOffset.MaxValue).ThenBy(x => x.Id).First();
        if (working.Id != r.Id)
        {
            // Its line may already be in the main's session, taken into a turn with the order before it, so the main is told as well.
            journal.Put(r with { State = OrderState.Cancelled, Reason = reason, Reported = true });
            var missed = send(tab, Notice(r.Id, reason));
            output.WriteLine($"order [{r.Id}]: cancelled: {reason}");
            output.WriteLine(missed is null
                ? $"order [{r.Id}]: it waited behind order {working.Id}, the one consumer main {tab} works on, and its line may already be in {tab}'s session, so nst sent {tab} the cancel notice; a line of it not handed to {tab} yet is skipped too; {tab} stays open for orders {string.Join(", ", others)}"
                : $"order [{r.Id}]: it waited behind order {working.Id}, the one consumer main {tab} works on; nst cancelled it in the journal, but {tab} took no cancel notice ({ChatWindow.Line(missed)}), so if its line is already in {tab}'s session {tab} may start it; a line of it not handed to {tab} yet is skipped; {tab} stays open for orders {string.Join(", ", others)}");
            return 0;
        }
        if (others.Count > 0)
        {
            if (send(tab, Notice(r.Id, reason)) is { } why)
            {
                output.WriteLine($"nst: order {r.Id} is not cancelled: its consumer main {tab} took no line ({ChatWindow.Line(why)}), so it may still work on it; {tab} was left open, since orders {string.Join(", ", others)} stand on it");
                return 1;
            }
            r = journal.Records().First(x => x.Id == r.Id);
            if (r.State == OrderState.Done) { output.WriteLine($"nst: order {r.Id} ended done before its consumer main {tab} read the cancel; it stays done"); return 1; }
            var did = work(r.Folder, r.HandedAt ?? r.Opened);
            journal.Put(r with { State = OrderState.Cancelled, Reason = reason, Reported = true, Work = did });
            output.WriteLine($"order [{r.Id}]: cancelled: {reason}");
            output.WriteLine($"order [{r.Id}]: it was the order consumer main {tab} works on, so nst sent {tab} the cancel notice, to stop that work and go on with its next order; {tab} stays open for orders {string.Join(", ", others)}");
            if (did is not null) foreach (var l in did.Split('\n')) output.WriteLine($"order [{r.Id}]: consumer's work: {ChatWindow.Line(l)}");
            output.WriteLine($"order [{r.Id}]: nst reverted nothing and removes no folder, since {tab} goes on");
            return 0;
        }
        if (end(tab) is { } gone)
        {
            output.WriteLine($"nst: order {r.Id} is not cancelled: its consumer main tab {tab} could not be closed ({ChatWindow.Line(gone)}), so its consumer may still work");
            return 1;
        }
        r = journal.Records().First(x => x.Id == r.Id);
        if (r.State == OrderState.Done) { output.WriteLine($"nst: order {r.Id} ended done before its consumer main tab closed; it stays done"); return 1; }
        var done = work(r.Folder, r.HandedAt ?? r.Opened);
        journal.Put(r with { State = OrderState.Cancelled, Reason = reason, Reported = true, Work = done, Removing = true });
        output.WriteLine($"order [{r.Id}]: cancelled: {reason}");
        output.WriteLine($"order [{r.Id}]: it was the order consumer main {tab} works on and no other order stood on {tab}, so nst closed {tab}, and its consumer with it");
        if (done is not null) foreach (var l in done.Split('\n')) output.WriteLine($"order [{r.Id}]: consumer's work: {ChatWindow.Line(l)}");
        output.WriteLine($"order [{r.Id}]: the chat tab's handoff removes its worktree {r.Folder} as a finished worker's, when it holds no uncommitted change and no commit missing from origin; nst reverted nothing");
        return 0;
    }

    /// <summary>The line that tells a consumer main order id is cancelled for reason: headed order [id] is cancelled, so the main's
    /// skip of cancelled order lines lets it through, and plain that it is not to start that order, or to stop it, and to send nothing
    /// more for it.</summary>
    public static string Notice(long id, string reason) =>
        $"order [{id}] is cancelled by the producer: {reason}. Do not start order {id}, or stop it now if you started it: commit, push and tell nothing more for it, and go on with your next order.";

    /// <summary>Hands text to the consumer main in the Orca tab labelled label of session, through its inbox as an order reaches it;
    /// null once it took it, else why.</summary>
    static string? SendMain(string session, string label, string text)
    {
        try
        {
            if (InOrca(session, Settings.Machine()) is not { } tabs) return "the producer runs in no Orca tab, so nst reaches no consumer main";
            if (tabs.Find(label) is not { } agent) return $"{label} is not open in Orca";
            agent.Send(text);
            return null;
        }
        catch (InvalidOperationException e) { return e.Message; }
    }

    /// <summary>Closes every tab labelled label in session and waits until none is open; null once none is, else why.</summary>
    /// <remarks>Closing a tab ends the processes in it, so its claude ends too. A session that is gone runs no consumer.</remarks>
    static string? EndConsumer(string session, string label)
    {
        try
        {
            if (InOrca(session, Settings.Machine()) is { } tabs)
            {
                tabs.Close(label);
                return tabs.Find(label) is null ? null : "it is still open in Orca after it was closed";
            }
            var herdr = Herdr.Pinned();
            List<string> Open() => herdr.Tabs(session).Where(t => t.Label == label).Select(t => t.Tab).ToList();
            foreach (var tab in Open()) herdr.CloseTab(new(session, ""), tab);
            for (var tries = 0; tries < 10 && Open().Count > 0; tries++) Thread.Sleep(500);
            return Open().Count == 0 ? null : "it is still open after it was closed";
        }
        catch (SessionGone) { return null; }
        catch (InvalidOperationException e) { return e.Message; }
    }

    [NstAction("consumer-reopen", "open order id's consumer tab again after it closed: the same label in the same folder, resuming that consumer's session with its earlier lines; session, such as nst-2dcc83ffbe42, names the earlier session the order came from, whose order is then opened even when this session holds the same id, under a label naming that session, printed as tab in the reply; an order a consumer main had, its tab consumer-main-<repo>, opens again as that consumer main, in its tab or a new one of its label, on its kept session, after any other tab on that session, such as consumer-<id>, is closed and named, and every order still handed to it and unreported is handed to it again under its own id, oldest first, the ids printed; a consumer main whose tab is open with its consumer running is started again so too when it rests between turns, its transcript's last line a reply that ended its turn and no line waiting in its inbox: its nst agent and the claude under it are ended, as a delivered worker's are, its tab and the workers it hired kept, whose answers then reach its new nst through the sweep that delivers to its tab by label, and one in a turn or a tool call is refused, saying so in one line", 3)]
    public static int Reopen(TextWriter output, string id, string session = "")
    {
        var machine = Settings.Machine();
        var from = session;
        session = AgentPanes.SessionName(AgentPanes.Home(machine, Environment.CurrentDirectory));
        if (Holding(output, session, id, from) is not { } held) return 1;
        var (journal, earlier, own) = held;
        if (Find(output, journal, id) is not { } r) return 1;
        var files = AgentFiles.Of(machine);
        if ((r.Session ?? Recorded(files, r)) is not { } consumer)
        {
            output.WriteLine($"nst: order {r.Id} has no recorded consumer session, and no consumer transcript holds its task");
            return 1;
        }
        if (r.Session is null) journal.Put(r with { Session = consumer });
        // An earlier session's order whose id this session holds too takes a label of its own, so it never takes that order's tab.
        // An order a consumer main had, its tab consumer-main-<repo>, opens again as that consumer main, never as a consumer-<id> tab.
        var isMain = earlier is null && OrcaChain.IsMain(r.Tab);
        var label = isMain ? r.Tab! : Label(r.Id, earlier, own);
        if (InOrca(session, machine) is { } tabs)
        {
            // A consumer main checks its own tab only after the other tabs on its session closed, in ReopenMain.
            if (isMain) return ReopenMain(output, tabs, journal, r, label, consumer, session);
            if (tabs.Find(label) is { } running && running.Running()) { output.WriteLine($"nst: {label} is open in Orca and its consumer runs; read it with consumer-tab {r.Id}{(label == Label(r) ? "" : " " + earlier)}"); return 1; }
            tabs.Close(label);
            try
            {
                // A consumer main opens again under its repository's checkout as the main it was; any other consumer in its folder's workspace.
                var orca = OrcaCli.Of(machine);
                var main = OrcaChain.IsMain(label) ? OrcaPlaces.Checkout(r.Folder) : null;
                var agent = main is not null ? tabs.Start(main, label, AgentPanes.ConsumerMainRole, consumer) : tabs.Start(OrcaPlaces.Of(orca, r.Folder), label, Role(r), consumer);
                Reply.Write(output, new JsonObject { ["session"] = session, ["tab"] = label, ["terminal"] = agent.Handle, ["folder"] = r.Folder, ["consumer"] = consumer, ["orderOf"] = earlier ?? session });
                return 0;
            }
            catch (InvalidOperationException e) { output.WriteLine("nst: " + ChatWindow.Line(e.Message)); return 1; }
        }
        var herdr = Herdr.Pinned();
        var panes = new AgentPanes(herdr);
        if (herdr.Tabs(session).FirstOrDefault(t => t.Label == label).Tab is { Length: > 0 } open)
        {
            if (panes.RunsAgent(session, open, files.Session)) { output.WriteLine($"nst: {label} is open and its consumer runs; read it with consumer-tab {r.Id}{(label == Label(r) ? "" : " " + earlier)}"); return 1; }
            // A tab left with no consumer running in it holds the label, so it closes first.
            herdr.CloseTab(new(session, ""), open);
        }
        try
        {
            var (pane, folder) = panes.Consumer(AgentPanes.NstProgram("agent", Role(r), consumer), session, r.Folder, label);
            Reply.Write(output, new JsonObject { ["session"] = session, ["tab"] = label, ["pane"] = pane, ["folder"] = folder, ["consumer"] = consumer, ["orderOf"] = earlier ?? session });
            return 0;
        }
        catch (InvalidOperationException e) { output.WriteLine("nst: " + ChatWindow.Line(e.Message)); return 1; }
    }

    /// <summary>Opens again the consumer main label that order r was handed to, on its kept session consumer: any other tab running that
    /// session, such as a consumer-<id> tab an earlier reopen opened, closes first, since two processes on one session break its
    /// transcript; the main starts again in its tab at its shell prompt, or a new tab of its label when it is gone, with role consumer
    /// main; then every order still handed to it and unreported is handed again under its own id, oldest first, as the producer's
    /// chain does on a revive.</summary>
    static int ReopenMain(TextWriter output, OrcaTabs tabs, OrderJournal journal, OrderRecord r, string label, string consumer, string session)
    {
        try
        {
            var closed = new JsonArray();
            foreach (var other in tabs.On(consumer, label))
            {
                tabs.Close(other);
                if (tabs.Find(other) is not null) { output.WriteLine($"nst: {other} runs the same session {consumer} and is still open after it was closed, so {label} was not opened"); return 1; }
                output.WriteLine($"nst: closed {other}, which ran the same session {consumer} as {label}");
                closed.Add(other);
            }
            // Its consumer runs only when its own tab runs it: Orca names an agent in that tab and the session's process is alive. A
            // session that ran only in a tab closed above does not count.
            // A main that rests between turns, its last reply ending its turn and no line waiting in its inbox, has its nst agent and
            // the claude under it ended, as a delivered worker's are, its tab and its workers kept, so it starts again below on a new nst;
            // a main in a turn or a tool call is refused, since ending it would cut that work.
            if (tabs.Find(label) is OrcaAgent own && tabs.AgentIn(label) && own.Running())
            {
                if (!own.Resting())
                {
                    output.WriteLine($"nst: {label} is open in Orca and its consumer main is in a turn or a tool call (its transcript's last line is no reply that ended a turn, or a line waits in its inbox), so it was not started again; read it with consumer-tab {r.Id}");
                    return 1;
                }
                var ended = OrcaWorkerRecords.EndAgent(consumer);
                for (var tries = 0; tries < 20 && own.Running(); tries++) Thread.Sleep(500);
                if (own.Running())
                {
                    output.WriteLine($"nst: {label} rested between turns, but its nst agent on session {consumer} still runs after nst ended it, so it was not started again");
                    return 1;
                }
                output.WriteLine($"nst: {label} rested between turns, so nst ended its nst agent and the claude under it ({ended} ended), keeping its tab and the workers it hired");
            }
            var main = OrcaPlaces.Checkout(r.Folder) ?? throw new InvalidOperationException($"{r.Folder} is in no git repository, so no consumer main opens for it");
            var (agent, same) = tabs.Revive(main, label, AgentPanes.ConsumerMainRole, Settings.Positive(OrcaChain.ReviveKey), consumer);
            var handed = OrcaChain.Rehand(journal, agent, label);
            output.WriteLine($"nst: {label} started again as consumer main on session {consumer} {(same ? "in its tab" : "in a new tab, since its tab was gone")}; handed again: {(handed.Count == 0 ? "none" : string.Join(", ", handed))}");
            Reply.Write(output, new JsonObject { ["session"] = session, ["tab"] = label, ["terminal"] = agent.Handle, ["folder"] = main, ["consumer"] = consumer, ["role"] = AgentPanes.ConsumerMainRole, ["closed"] = closed, ["handed"] = new JsonArray([.. handed.Select(h => (JsonNode)h)]), ["orderOf"] = session });
            return 0;
        }
        catch (InvalidOperationException e) { output.WriteLine("nst: " + ChatWindow.Line(e.Message)); return 1; }
    }

    /// <summary>The consumer tabs of session in Orca while its producer runs in an Orca tab, else null, so the actions on a consumer tab
    /// reach it there and not in Herdr.</summary>
    public static OrcaTabs? InOrca(string session, IReadOnlyDictionary<string, IReadOnlyList<string>> machine) =>
        OrcaSeat.Live(session) is null ? null
            : new OrcaTabs(OrcaCli.Of(machine), session, OrcaTabs.Program(machine), AgentFiles.Of(machine), Settings.Positive("HerdrTimeoutMs"));

    /// <summary>The nst agent role order r's consumer runs: research for a research order, consumer for any other.</summary>
    public static string Role(OrderRecord r) => r.Research ? AgentPanes.ResearchRole : AgentPanes.ConsumerTab;

    /// <summary>The nst agent role of the consumer that ran nst agent session in the order journal file: that of the order whose
    /// consumer it is, or consumer when no order names it or the journal cannot be read.</summary>
    public static string Role(string file, string session)
    {
        try { return new OrderJournal(file).Records().FirstOrDefault(r => r.Session == session) is { } r ? Role(r) : AgentPanes.ConsumerTab; }
        catch (InvalidOperationException) { return AgentPanes.ConsumerTab; }
    }

    /// <summary>The newest nst agent session whose transcript was given order r's task, for an order journaled before sessions were kept.</summary>
    static string? Recorded(AgentFiles files, OrderRecord r)
    {
        var folder = Path.Combine(files.Transcripts, "nst");
        if (!Directory.Exists(folder)) return null;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc))
            try
            {
                foreach (var line in File.ReadLines(file.FullName))
                    if (JsonNode.Parse(line)?["message"] is JsonObject m && m["role"]?.GetValue<string>() == "user"
                        && m["content"] is JsonValue said && said.TryGetValue<string>(out var text) && text.Contains(r.Task, StringComparison.Ordinal))
                        return Path.GetFileNameWithoutExtension(file.Name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    /// <summary>Order id of journal, or null after saying there is none.</summary>
    static OrderRecord? Find(TextWriter output, OrderJournal journal, string id)
    {
        if (long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && journal.Records().FirstOrDefault(r => r.Id == n) is { } r) return r;
        output.WriteLine($"nst: no order {ChatWindow.Line(id)} in the order journal");
        return null;
    }

    /// <summary>Prints order id's record from journal; refused when id names no journaled order.</summary>
    public static int Status(TextWriter output, OrderJournal journal, string id)
    {
        if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || journal.Records().FirstOrDefault(r => r.Id == n) is not { } r)
        {
            output.WriteLine($"nst: no order {ChatWindow.Line(id)} in the order journal");
            return 1;
        }
        output.WriteLine($"order [{r.Id}]: {r.State} in {r.Folder}, tab {(r.State == OrderState.Queued ? "not opened yet" : Label(r))}");
        output.WriteLine("task: " + ChatWindow.Escaped(r.Task));
        if (r.Document is { } own)
            output.WriteLine("result document: " + ChatWindow.Escaped(own) + (File.Exists(own) ? "" : ", not written yet"));
        else if (r.Report is not null) output.WriteLine("result document: " + ChatWindow.Escaped(r.Report));
        if (r.Result is not null) output.WriteLine("result: " + ChatWindow.Escaped(r.Result));
        if (r.Reason is not null) output.WriteLine("reason: " + ChatWindow.Line(r.Reason));
        if (r.Work is not null) foreach (var line in r.Work.Split('\n')) output.WriteLine("consumer's work: " + ChatWindow.Line(line));
        return 0;
    }

    /// <summary>Moves every open order, in id order, as far as it can go now, printing its lines.</summary>
    /// <remarks>Returns false once no order is open, or when it stopped because the pane closed or the session is gone; it never throws for either.</remarks>
    public bool Step()
    {
        if (stopped) return false;
        try
        {
            try
            {
                orders = journal.Records().ToList();
                foreach (var id in orders.Select(r => r.Id).ToList()) Move(Get(id));
                return orders.Any(r => r.State is OrderState.Queued or OrderState.Handing or OrderState.Handed);
            }
            catch (SessionGone e)
            {
                stopped = true;
                // The try the session cut short is not spent.
                if (before is { } was) { before = null; journal.Put(was); }
                Show($"nst: the agents' Herdr session is gone ({ChatWindow.Line(e.Message)}); run nst up, and the open orders resume when the handoff starts again\n");
                return false;
            }
        }
        catch (PaneClosed) { stopped = true; return false; }
    }

    void Move(OrderRecord r)
    {
        switch (r.State)
        {
            case OrderState.Queued when Out() >= limits.ConsumerMax:
                Wait(r);
                break;
            case OrderState.Queued:
                if (Place(r) is not { } placed) break;
                before = r;
                Open(Put(placed with { State = OrderState.Handing, Tries = r.Tries + 1, Mark = 0, SendFailedAt = null }));
                break;
            case OrderState.Handing:
                before = r;
                if (tabs.Find(Label(r)) is { } link)
                {
                    // While a failed send's delivery wait runs, the task is not sent again.
                    if (r.SendFailedAt is { } failed) Deliver(r, link, failed);
                    else Send(r, link);
                }
                // A tab gone during the wait leaves the link this run held, which still reads the transcript the task may land in.
                else if (r.SendFailedAt is { } failed && links.TryGetValue(r.Id, out var held)) Deliver(r, held, failed);
                else if (r.Tries >= limits.HandTries) Fail(r, Spent(r.Reason ?? "the handoff stopped during it"));
                else Open(Put(r with { Tries = r.Tries + 1, Mark = 0, SendFailedAt = null }));
                break;
            case OrderState.Handed:
                Watch(r, null);
                break;
            // A cancelled order whose consumer order-cancel ended leaves its worktree as a finished worker's leaves, under the same checks.
            case OrderState.Cancelled when r.Removing:
                Remove(Put(r with { Removing = false }));
                break;
            // A done order whose consumer still worked when its tell ended the order is cleared once that work ends.
            case OrderState.Done when r.Clearing && r.Reported:
                Linger(r);
                break;
            // A left order waits for the producer, and a cancelled one has ended; the handoff hands out neither by itself.
            case OrderState.Left or OrderState.Cancelled:
                break;
            default:
                End(r);
                break;
        }
    }

    /// <summary>How many orders are out with consumers.</summary>
    int Out() => orders.Count(r => r.State is OrderState.Handing or OrderState.Handed);

    void Wait(OrderRecord r)
    {
        if (r.Waited) return;
        Show($"order [{r.Id}]: waits: no consumer is free, since {Out()} orders are out and {limits.ConsumerMax} may be at once; it is handed when one ends\n");
        Put(r with { Waited = true });
    }

    /// <summary>Where queued order r is to be worked, as the worker lifecycle keeps it, with r journaled there; null while it must wait.</summary>
    /// <remarks>No order goes to an idle worker: a done order's worker is cleared away. A folder the producer named
    /// as a linked worktree is kept, and r waits while another consumer works there, so no worktree ever holds two working sessions.
    /// A repository's own checkout is no worker's folder: r gets a new worktree.
    /// A folder that is no repository is used as it is.</remarks>
    OrderRecord? Place(OrderRecord r)
    {
        if (folders is null) return r;
        string? repository;
        bool linked;
        try { (repository, linked) = (folders.Repository(r.Folder), folders.Linked(r.Folder)); }
        catch (InvalidOperationException) { return r; }
        if (repository is null) return r;
        bool Busy(string folder) => orders.Any(o => o.Id != r.Id && Same(o.Folder, folder) && o.State is OrderState.Handing or OrderState.Handed);
        // No order goes to an idle worker any more: a done worker is cleared away, so each order gets a worktree of its own, but for
        // a linked worktree the producer named, which is kept.
        if (linked)
        {
            if (!Busy(r.Folder)) return r;
            if (!r.Waited) Show($"order [{r.Id}]: waits: another consumer works in {r.Folder}, and a worktree holds one working session\n");
            Put(r with { Waited = true });
            return null;
        }
        try { return Put(r with { Folder = folders.Add(r.Folder, Label(r)) }); }
        catch (InvalidOperationException e)
        {
            Show($"nst: order {r.Id}: no new worktree could be made from {r.Folder} ({ChatWindow.Line(e.Message)}), so its consumer works there\n");
            return r;
        }
    }

    static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens a fresh tab for r's try, or finds the tab an older journal's r took over from an idle worker, and sends it the task; a tab that fails to open spends the try.</summary>
    void Open(OrderRecord r)
    {
        IConsumerLink link;
        if (r.Tab is not null && tabs.Find(Label(r)) is { } kept) { Send(r, kept); return; }
        try { link = tabs.Open(r.Folder, Label(r), r.Research); }
        catch (InvalidOperationException e) when (e is not SessionGone)
        {
            tabs.Close(Label(r));
            Spend(r, e.Message);
            return;
        }
        // The time its session started, kept in the journal with the order.
        Send(Put(r with { Opened = clock.GetUtcNow() }), link);
    }

    /// <summary>Hands r's task to link unless its transcript holds it already; a send that fails starts the delivery wait.</summary>
    void Send(OrderRecord r, IConsumerLink link)
    {
        if (Holds(r, link) is { } held) { Handed(r, link, held); return; }
        var end = link.End();
        if (end != r.Mark) r = Put(r with { Mark = end });
        try { link.Send(r.Task); }
        catch (InvalidOperationException e) when (e is not SessionGone)
        {
            // A failed send may still have been queued, so the transcript decides whether the consumer has the task; the wait is
            // journaled and read on in later steps, so it holds up no other order and survives a restart.
            Put(r with { SendFailedAt = clock.GetUtcNow(), Reason = ChatWindow.Line(e.Message) });
            links[r.Id] = link;
            before = null;
            return;
        }
        Handed(r, link, Holds(r, link));
    }

    /// <summary>Reads link's transcript for the task of r's send that failed at failed: Handed once it shows there, the tab closed and the try
    /// spent once DeliveryMs has passed without it, and left as it is before that.</summary>
    void Deliver(OrderRecord r, IConsumerLink link, DateTimeOffset failed)
    {
        if (Holds(r, link) is { } queued) { Handed(r, link, queued); return; }
        if (clock.GetUtcNow() - failed < TimeSpan.FromMilliseconds(limits.DeliveryMs)) { before = null; return; }
        tabs.Close(Label(r));
        Spend(r, r.Reason ?? "the send failed");
    }

    /// <summary>Where r's task is in link's transcript after r's mark, or null when it is not there.</summary>
    static long? Holds(OrderRecord r, IConsumerLink link) =>
        link.After(r.Mark).FirstOrDefault(e => e.Role == "user" && ChatWindow.Same(e.Text, r.Task))?.Position;

    void Handed(OrderRecord r, IConsumerLink link, long? task)
    {
        r = Put(r with { State = OrderState.Handed, HandedAt = clock.GetUtcNow(), Mark = task + 1 ?? r.Mark, SendFailedAt = null });
        before = null;
        Watch(r, link);
    }

    void Spend(OrderRecord r, string why)
    {
        before = null;
        // A fresh try never reads the link of the spent one.
        links.Remove(r.Id);
        r = r with { SendFailedAt = null };
        if (r.Tries >= limits.HandTries) Fail(r, Spent(why));
        else Put(r with { State = OrderState.Queued, Reason = ChatWindow.Line(why) });
    }

    string Spent(string why) =>
        $"all {limits.HandTries} tries to hand it to a consumer failed, and no consumer has its task; the last failure: {ChatWindow.Line(why)}";

    /// <summary>Prints what r's consumer wrote since the last look, and ends r when its result came, its consumer exited or its time is up.</summary>
    void Watch(OrderRecord r, IConsumerLink? link)
    {
        if (r.HandedAt is null) r = Put(r with { HandedAt = clock.GetUtcNow() });
        r = Announce(r);
        link ??= tabs.Find(Label(r));
        if (link is null)
        {
            // The tab is gone, but a link held from this run still reads the transcript, where the result may have been written just before.
            if (!links.TryGetValue(r.Id, out var held) || !Look(ref r, held)) Exited(r);
            return;
        }
        links[r.Id] = link;
        // The consumer's session is kept, so consumer-reopen can resume it after its tab closed.
        if (r.Session is null && link.Session is { } consumer) r = Put(r with { Session = consumer });
        if (Look(ref r, link)) return;
        if (!link.Running())
        {
            // The result may have been written just before the exit.
            if (!Look(ref r, link)) Exited(r);
            return;
        }
        if (clock.GetUtcNow() - r.HandedAt >= TimeSpan.FromMilliseconds(limits.ResultMs))
        {
            // A consumer that told its result and is still working was done by that tell, and its work goes on.
            if (r.Report is { } told) { Told(r, told, $"was still working after {limits.ResultMs} ms"); return; }
            tabs.Close(Label(r));
            Fail(r, $"no result within {limits.ResultMs} ms of handing it to {Label(r)}, so its tab was closed");
        }
    }

    /// <summary>Prints the guard lines in link's transcript after r's mark, and ends r as Done once a turn of its consumer ended
    /// having sent the producer, with tell, the path of the result document nst named for r, which then exists, the order's result
    /// (for an order journaled before nst named one, any existing result document's path); a turn that ended without one
    /// sends the consumer back to write it, OrderHandTries times, and then fails r. True when r ended.</summary>
    /// <remarks>A turn that ends before the consumer took the task, such as its opening, is none of the order's.</remarks>
    bool Look(ref OrderRecord r, IConsumerLink link)
    {
        var entries = link.After(r.Mark).ToList();
        var (text, mark) = (r.Task, r.Mark);
        var task = entries.FindIndex(e => e.Role == "user" && ChatWindow.Same(e.Text, text));
        if (task >= 0) r = Put(r with { Mark = entries[task].Position + 1 });
        // Read on from a task taken before the mark; one not taken yet, or taken only since entries were read, is read next step.
        else if (!link.After(0).Any(e => e.Role == "user" && e.Position < mark && ChatWindow.Same(e.Text, text))) return false;
        // A tell an earlier look saw is kept in the journal, so a mark moved past it, as by a guard line after it, or a handoff
        // started again, never loses it.
        var told = r.Report;
        foreach (var e in entries.Skip(task + 1))
        {
            if (e.Role == "denied")
            {
                Show($"guard [{r.Id}]: {ChatWindow.Escaped(e.Text)}\n");
                r = Put(r with { Mark = e.Position + 1 });
            }
            // A consumer that told its result and went on to its next message keeps working on something else: that tell ended the order.
            else if (e.Role == "user" && told is not null)
            {
                Told(r, told, "went on to its next message");
                return true;
            }
            else if (e.Role == "assistant")
            {
                if (e.Told is { } line && Tell.Report(line) && Own(r, line) && line != r.Report) r = Put(r with { Report = told = line });
                if (!e.EndsTurn) continue;
                if (told is not null)
                {
                    r = Put(r with { State = OrderState.Done, Result = e.Text, Report = told, Mark = e.Position + 1 });
                    End(r);
                    return true;
                }
                r = Put(r with { Mark = e.Position + 1 });
                if (r.Returns >= limits.HandTries)
                {
                    tabs.Close(Label(r));
                    Fail(r, $"{Label(r)} ended {r.Returns + 1} times without sending a result document's path, so its tab was closed");
                    return true;
                }
                // The producer hears of it through its input and reports it; the owner is asked nothing.
                try { link.Send(SendBackOf(r)); }
                catch (InvalidOperationException ex) when (ex is not SessionGone) { Show($"nst: order {r.Id}: {Label(r)} could not be sent back: {ChatWindow.Line(ex.Message)}\n"); }
                r = Put(r with { Returns = r.Returns + 1 });
                Show($"nst: order {r.Id}: {Label(r)} ended without a result document, so nst sent it back to write one (time {r.Returns} of {limits.HandTries}); its last words: {ChatWindow.Line(e.Text)}\n");
            }
        }
        return false;
    }

    /// <summary>Ends r as Done by told, the result document its consumer sent the producer, when the turn of that tell is not read to
    /// its end: why says what came instead, such as its next message, its exit or the end of its time. A consumer still working, as
    /// working says, goes on: its tab closes and its worktree is cleared once that work ends; one that exited is cleared by Release at once.</summary>
    void Told(OrderRecord r, string told, string why, bool working = true)
    {
        r = Put(r with { State = OrderState.Done, Report = told, Result = $"{Label(r)} told {told} and then {why}, so that tell ended the order", Clearing = working });
        End(r);
    }

    /// <summary>Whether told, a path a consumer sent the producer, is order r's result document: the one nst named for it, or,
    /// for an order journaled before nst named one, any.</summary>
    static bool Own(OrderRecord r, string told) =>
        r.Document is not { } own || string.Equals(Path.GetFullPath(told), Path.GetFullPath(own), StringComparison.OrdinalIgnoreCase);

    /// <summary>What r's consumer is sent back when it ended without telling r's result document: the one nst named for it, or
    /// SendBack for an order journaled before nst named one.</summary>
    public static string SendBackOf(OrderRecord r) => r.Document is not { } own ? SendBack
        : $"nst: your order is not done: its result document {own} did not reach the producer. nst named that path for this order alone: write your result there, send that full path and nothing else with TOOL {{\"action\":\"tell\",\"args\":[\"producer\",\"{own.Replace("\\", "\\\\", StringComparison.Ordinal)}\"]}}, then end the turn.";

    /// <summary>What a consumer that ended without a result document is sent back.</summary>
    public const string SendBack = "nst: your order is not done: no result document reached the producer. Write your result to a result document, send its full path and nothing else with TOOL {\"action\":\"tell\",\"args\":[\"producer\",\"<full path>\"]}, then end the turn.";

    /// <summary>Fails r, whose consumer exited before its result, and closes its tab; it is not handed again, since the consumer may have changed the folder.
    /// A consumer that told its result before it exited ended its order by that tell.</summary>
    void Exited(OrderRecord r)
    {
        if (r.Report is { } told) { Told(r, told, "exited", working: false); return; }
        tabs.Close(Label(r));
        Fail(r, $"{Label(r)} exited before its result; the order is not handed again, since the consumer may have changed the folder");
    }

    void Fail(OrderRecord r, string reason)
    {
        before = null;
        End(Put(r with { State = OrderState.Failed, Reason = reason }));
    }

    /// <summary>Prints the lines an ended order has not printed yet.</summary>
    void End(OrderRecord r)
    {
        links.Remove(r.Id);
        r = Announce(r);
        if (r.Reported) return;
        Show(r.State == OrderState.Done
            ? $"consumer [{r.Id}]:\n{ChatWindow.Escaped(r.Result ?? "")}\n\n"
            : $"nst: order {r.Id}: {ChatWindow.Line(r.Reason ?? "it failed")}\n");
        Put(r with { Reported = true });
        if (r.State == OrderState.Done) Release(r);
    }

    /// <summary>Clears done order r's worker away: its tab and the empty shell tabs in its worktree close, and the worktree goes once
    /// nothing in it is left, so Orca's sidebar holds only the workers that work. A worker an older nst kept as the idle one, or a
    /// folder it kept as an empty slot, goes the same way the first time this runs. A consumer still working when its tell ended r
    /// is cleared by Linger once that work ends.</summary>
    void Release(OrderRecord r)
    {
        if (folders is null) return;
        foreach (var o in orders.Where(o => (o.Idle || o.Slot) && o.Id != r.Id).ToList())
            Clear(Put(o with { Idle = false, Slot = false, EmptySince = null }));
        var own = Get(r.Id);
        if (!own.Clearing) Clear(own);
    }

    /// <summary>Clears done order r, whose consumer still worked when its tell ended it, once that work ended: its turn ended, its
    /// agent exited or its tab is gone; while it works, r is left alone.</summary>
    void Linger(OrderRecord r)
    {
        if (folders is not null && tabs.Find(Label(r)) is { } link && link.Running()
            && link.After(r.Mark).LastOrDefault() is not { Role: "assistant", EndsTurn: true }) return;
        r = Put(r with { Clearing = false });
        if (folders is not null) Clear(r);
    }

    /// <summary>Closes o's tab, unless it is a consumer main's or o's folder is no linked worktree, and then removes the worktree as
    /// Remove does; a folder another open order works in is left alone.</summary>
    void Clear(OrderRecord o)
    {
        if (folders is null || OrcaChain.IsMain(Label(o))) return;
        if (orders.Any(x => x.Id != o.Id && Same(x.Folder, o.Folder) && x.State is OrderState.Queued or OrderState.Handing or OrderState.Handed)) return;
        try { if (!Directory.Exists(o.Folder) || !folders.Linked(o.Folder)) return; }
        catch (InvalidOperationException) { return; }
        CloseEditors(o);
        tabs.Close(Label(o));
        Remove(o);
    }

    /// <summary>Closes the hidden Unity editors nst started on o's worktree or a Unity project inside it, as unity-close does, before
    /// its tabs close and it is removed, since a worktree an editor runs in cannot be removed and the editor holds memory; one line
    /// per step. None is no line.</summary>
    void CloseEditors(OrderRecord o)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var said = new StringWriter();
        try { UnityActions.CloseIn(said, o.Folder); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { said.WriteLine($"its hidden editor could not be closed: {e.Message}"); }
        foreach (var line in said.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            Show($"nst: order {o.Id}: {ChatWindow.Line(line)}\n");
    }

    /// <summary>Removes o's worktree, whose worker's tab closed, and keeps its branch, when it is a linked worktree no other order's
    /// worker stands in and it holds no uncommitted change and no commit missing from origin; one that fails a check holds work, so
    /// it stays, and one line says why.</summary>
    void Remove(OrderRecord o)
    {
        if (folders is null || orders.Any(x => x.Id != o.Id && Same(x.Folder, o.Folder) && (x.Idle || x.State is OrderState.Queued or OrderState.Handing or OrderState.Handed))) return;
        string? kept = null;
        var ahead = 0;
        IReadOnlyList<string> dirty = [];
        IReadOnlyList<string> agents = [];
        try
        {
            if (!Directory.Exists(o.Folder) || !folders.Linked(o.Folder)) return;
            CloseEditors(o);
            // An empty shell tab left in the worktree, such as the one Orca opens in a new worktree, holds no work and closes; a tab an
            // agent runs in stays, and so does its worktree.
            foreach (var t in tabs.Terminals(o.Folder).Where(t => t.Agent.Length == 0)) tabs.CloseTerminal(t.Handle);
            agents = [.. tabs.Terminals(o.Folder).Where(t => t.Agent.Length > 0).Select(t => $"{t.Agent} ({t.Handle})")];
            if (!folders.Clean(o.Folder)) { kept = "it holds uncommitted changes"; dirty = folders.Uncommitted(o.Folder); }
            else if (agents.Count > 0) kept = "a tab with an agent is still open in it: " + string.Join(", ", agents);
            else
            {
                // The branch stays, so a commit not on origin is kept by it and blocks nothing; the line says how many there are.
                ahead = folders.Ahead(o.Folder);
                kept = tabs.ListsWorktree(o.Folder) ? tabs.RemoveWorktree(o.Folder)
                    : folders.Release(o.Folder) is { Count: > 0 } files ? "it holds files not committed: " + string.Join(", ", files) : null;
            }
        }
        catch (InvalidOperationException e) { kept = ChatWindow.Line(e.Message); }
        if (kept is null)
        {
            Show($"order [{o.Id}]: {Label(o)} closed and its worktree {o.Folder} was removed; its branch stays, holding {ahead} commit{(ahead == 1 ? "" : "s")} not on origin\n");
            return;
        }
        Show($"nst: order {o.Id}: {Label(o)} closed; its worktree {o.Folder} stays: {kept}\n");
        Left(o, dirty, agents);
    }

    /// <summary>Appends to o's result document a section naming the worktree that stayed, each uncommitted file in it and each tab
    /// with an agent left in it, one a line, so the reader knows what is left to clear.</summary>
    static void Left(OrderRecord o, IReadOnlyList<string> dirty, IReadOnlyList<string> agents)
    {
        if ((o.Report ?? o.Document) is not { Length: > 0 } document || !System.IO.File.Exists(document)) return;
        var text = new StringBuilder("\n\n## 남은 worktree\n\n").Append(o.Folder).Append('\n');
        foreach (var file in dirty) text.Append(file.Trim()).Append('\n');
        foreach (var agent in agents) text.Append(agent).Append('\n');
        try { System.IO.File.AppendAllText(document, text.ToString(), new UTF8Encoding(false)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Prints r's handed line once its task reached a consumer, unless it was printed.</summary>
    OrderRecord Announce(OrderRecord r)
    {
        if (r.HandedAt is null || r.Announced) return r;
        Show($"order [{r.Id}]: handed to {Label(r)} in {r.Folder}\n");
        return Put(r with { Announced = true });
    }

    static string Label(OrderRecord r) => r.Tab ?? $"consumer-{r.Id}";

    OrderRecord Get(long id) => orders.First(r => r.Id == id);

    OrderRecord Put(OrderRecord r)
    {
        journal.Put(r);
        orders[orders.FindIndex(o => o.Id == r.Id)] = r;
        return r;
    }

    void Show(string text)
    {
        try { pane.Write(text); }
        catch (IOException e) { throw new PaneClosed(e); }
    }
}

/// <summary>The folders orders work in, as far as the handoff removes them once their work ends.</summary>
public interface IWorkFolders
{
    /// <summary>Whether folder is a linked worktree of a repository, the kind made for an order.</summary>
    bool Linked(string folder);

    /// <summary>Removes the worktree folder and keeps its branch, and returns no files; when it holds files not committed, keeps it and returns them.</summary>
    /// <remarks>An InvalidOperationException says why it could not be removed.</remarks>
    IReadOnlyList<string> Release(string folder);

    /// <summary>The full path of the common git folder of the repository folder is in, its checkout or one of its worktrees; null when folder is in none.</summary>
    string? Repository(string folder);

    /// <summary>Whether folder holds no uncommitted change, untracked files included.</summary>
    bool Clean(string folder);

    /// <summary>Whether every commit folder's HEAD holds is on origin.</summary>
    bool Pushed(string folder);

    /// <summary>The changes folder holds uncommitted, untracked files included, one git status --porcelain line each.</summary>
    IReadOnlyList<string> Uncommitted(string folder) => Clean(folder) ? [] : ["uncommitted changes"];

    /// <summary>How many commits folder's HEAD holds that are not on origin; at least 1 where only Pushed tells.</summary>
    int Ahead(string folder) => Pushed(folder) ? 0 : 1;

    /// <summary>Makes a new worktree of the repository folder is in, detached at its checkout's HEAD, named after label, and returns its full path.</summary>
    string Add(string folder, string label);
}

/// <summary>The work folders as git sees them; new worktrees go under root, or, when none is given, beside the repository's checkout
/// in a folder named after it with -wt.</summary>
public sealed class GitWorkFolders(string? root = null) : IWorkFolders
{
    public string? Repository(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        var (code, said, _) = Proc.Run("git", ["-C", folder, "rev-parse", "--path-format=absolute", "--git-common-dir"], folder, 30000);
        return code == 0 && said.Trim().Length > 0 ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(said.Trim())) : null;
    }

    public bool Clean(string folder)
    {
        var (code, said, error) = Proc.Run("git", ["-C", folder, "status", "--porcelain", "--untracked-files=all"], folder, 30000);
        return code == 0 ? said.Trim().Length == 0 : throw new InvalidOperationException($"git status failed: {(said + error).Trim()}");
    }

    public bool Pushed(string folder)
    {
        var (code, said, error) = Proc.Run("git", ["-C", folder, "rev-list", "--count", "HEAD", "--not", "--remotes=origin"], folder, 30000);
        return code == 0 ? said.Trim() == "0" : throw new InvalidOperationException($"git rev-list failed: {(said + error).Trim()}");
    }

    public IReadOnlyList<string> Uncommitted(string folder)
    {
        var (code, said, error) = Proc.Run("git", ["-C", folder, "status", "--porcelain", "--untracked-files=all"], folder, 30000);
        return code == 0
            ? [.. said.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0)]
            : throw new InvalidOperationException($"git status failed: {(said + error).Trim()}");
    }

    public int Ahead(string folder)
    {
        var (code, said, error) = Proc.Run("git", ["-C", folder, "rev-list", "--count", "HEAD", "--not", "--remotes=origin"], folder, 30000);
        return code == 0 && int.TryParse(said.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n
            : throw new InvalidOperationException($"git rev-list failed: {(said + error).Trim()}");
    }

    public string Add(string folder, string label)
    {
        var main = Path.GetDirectoryName(Repository(folder) ?? throw new InvalidOperationException($"{folder} is in no git repository"))!;
        var under = root ?? main + "-wt";
        var made = Path.Combine(under, $"{label}-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}");
        Directory.CreateDirectory(under);
        var (code, said, error) = Proc.Run("git", ["-C", main, "worktree", "add", "--detach", made], main, 120000);
        return code == 0 ? made : throw new InvalidOperationException($"git worktree add failed: {(said + error).Trim()}");
    }

    public bool Linked(string folder)
    {
        var (code, said, _) = Proc.Run("git", ["-C", folder, "rev-parse", "--path-format=absolute", "--git-dir", "--git-common-dir"], folder, 30000);
        var dirs = said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return code == 0 && dirs.Length == 2 && !string.Equals(Path.GetFullPath(dirs[0]), Path.GetFullPath(dirs[1]), StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> Release(string folder)
    {
        var (code, said, error) = Proc.Run("git", ["-C", folder, "status", "--porcelain", "--untracked-files=all"], folder, 30000);
        if (code != 0) throw new InvalidOperationException($"git status failed: {(said + error).Trim()}");
        var files = said.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Where(l => l.Length > 3).Select(l => l[3..]).ToList();
        if (files.Count > 0) return files;
        // git removes a worktree from the repository's own checkout, beside the common git folder, and leaves its branch.
        var (_, common, _) = Proc.Run("git", ["-C", folder, "rev-parse", "--path-format=absolute", "--git-common-dir"], folder, 30000);
        var main = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(common.Trim())))!;
        // The closed tab's processes may still hold the folder a moment, so the removal is tried a few times.
        for (var tries = 0; tries < 5; tries++)
        {
            (code, said, error) = Proc.Run("git", ["-C", main, "worktree", "remove", folder], main, 60000);
            if (code == 0) break;
            Thread.Sleep(1000);
        }
        if (code != 0) throw new InvalidOperationException($"git worktree remove failed: {(said + error).Trim()}");
        return [];
    }
}

/// <summary>What a consumer did in its folder since it was handed its order, read from git, so order-cancel can tell the producer what to
/// take back.</summary>
public static class ConsumerWork
{
    /// <summary>One line each: the commits made in folder's worktree since since, oldest first, each with the origin branches that hold
    /// it, the branch it stands on, and a change left uncommitted; null when folder is no git folder.</summary>
    /// <remarks>A commit is told from the worktree's own HEAD reflog, so one made on any branch it switched to is named, and one made
    /// there before since, by an earlier order of the same worker, is not.</remarks>
    public static string? Of(string folder, DateTimeOffset? since)
    {
        if (!Directory.Exists(folder)) return $"its folder {folder} is gone, so what it did is not known";
        var (code, head, _) = Proc.Run("git", ["-C", folder, "rev-parse", "--abbrev-ref", "HEAD"], folder, 30000);
        if (code != 0) return null;
        var on = head.Trim() == "HEAD" ? "a detached HEAD" : $"branch {head.Trim()}";
        var lines = new List<string>();
        if (since is not { } at) lines.Add($"nst did not journal when its consumer started, so its commits in {folder} are not told apart ({on})");
        else if (Commits(folder, at) is not { Count: > 0 } commits) lines.Add($"it committed nothing in {folder} ({on})");
        else
        {
            lines.Add($"it made {commits.Count} commit(s) in {folder}, which now stands on {on}:");
            foreach (var (sha, subject) in commits)
            {
                var origin = Origin(folder, sha);
                lines.Add($"{sha[..Math.Min(7, sha.Length)]} {subject}: " + (origin.Count > 0 ? "pushed, on " + string.Join(", ", origin) : "not pushed"));
            }
        }
        var (status, said, _) = Proc.Run("git", ["-C", folder, "status", "--porcelain", "--untracked-files=all"], folder, 30000);
        if (status == 0 && said.Trim().Length > 0) lines.Add($"it left uncommitted changes in {folder}");
        return string.Join("\n", lines);
    }

    /// <summary>The commits folder's HEAD reflog took in at or after since, oldest first, with their subjects.</summary>
    static List<(string Sha, string Subject)> Commits(string folder, DateTimeOffset since)
    {
        var (code, said, _) = Proc.Run("git", ["-C", folder, "log", "-g", "--date=unix", "--format=%H%x09%gd%x09%gs", "HEAD"], folder, 30000);
        var made = new List<(string Sha, string Subject)>();
        if (code != 0) return made;
        var from = since.ToUnixTimeSeconds();
        string[] kinds = ["commit", "merge", "cherry-pick", "revert", "pull"];
        foreach (var line in said.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.TrimEnd('\r').Split('\t', 3);
            if (parts.Length < 3) continue;
            var open = parts[1].IndexOf("@{", StringComparison.Ordinal);
            if (open < 0 || !long.TryParse(parts[1][(open + 2)..].TrimEnd('}'), NumberStyles.None, CultureInfo.InvariantCulture, out var at) || at < from) continue;
            if (!kinds.Any(k => parts[2].StartsWith(k, StringComparison.Ordinal)) || made.Any(m => m.Sha == parts[0])) continue;
            var colon = parts[2].IndexOf(": ", StringComparison.Ordinal);
            made.Add((parts[0], colon >= 0 ? parts[2][(colon + 2)..] : parts[2]));
        }
        made.Reverse();
        return made;
    }

    /// <summary>The origin branches that hold sha, as the repository last saw origin; a push from any of its worktrees moves them.</summary>
    static List<string> Origin(string folder, string sha)
    {
        var (code, said, _) = Proc.Run("git", ["-C", folder, "branch", "-r", "--contains", sha, "--format=%(refname:short)"], folder, 30000);
        return code != 0 ? [] : said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(b => b.StartsWith("origin/", StringComparison.Ordinal) && b != "origin/HEAD").ToList();
    }
}

/// <summary>Where nst chat's handoff writes its lines: a file beside the order journal, so the chat shows only the owner and
/// the producer, and the producer reads an order through order-status.</summary>
public sealed class OrderLog(string file) : IChatPane
{
    /// <summary>The order log of the agents' session, beside its order journal.</summary>
    public static string Of(string session) => Path.ChangeExtension(OrderJournal.Of(session), ".log");

    public string? ReadLine() => null;

    public void Write(string text) =>
        File.AppendAllText(file, $"[{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}] {text}", new UTF8Encoding(false));
}
/// <summary>Where nst chat's handoff writes: every line into the order log, and an order that failed typed as one line into the
/// producer's pane, so the producer hears it and the chat never shows it.</summary>
/// <remarks>A consumer's answer reaches the producer from the consumer itself, through tell, which its turn cannot end without.</remarks>
public sealed class ProducerInbox(IChatPane log, Action<string> tell) : IChatPane
{
    public string? ReadLine() => null;

    public void Write(string text)
    {
        log.Write(text);
        if (!text.StartsWith("nst: order ", StringComparison.Ordinal)) return;
        var line = text.TrimEnd('\n');
        // A producer that is not running misses the line; the order log and order-status still hold it.
        try { tell(line); }
        catch (InvalidOperationException e) { log.Write($"nst: the producer was not told ({ChatWindow.Line(e.Message)}): {line}\n"); }
    }
}

/// <summary>The one-line channel between the agents of the session, as the handoff uses it: a line typed into another agent's pane, then Enter.</summary>
public static class Tell
{
    [NstAction("tell", "report finished work to the agent in another tab of the agents' session, producer or a consumer tab such as consumer-1: file is the result document, whose full path is typed into its input; a report under an output/reports/ folder is first checked for what report-check refused before the report form, a letter label, a bare #number or no ## 문제 section, then rewritten in place once per version of its text by the stranger's read, a Sonnet reader given the document alone that takes out unknown words, code names and the telling of the process and brings each conclusion to the top, losing no fact (a read that fails or outlasts StrangerReadTimeoutMs says so in one line and tell goes on), then checked in full as report-check does, a report whose read failed and that only holds what the read was to fix, a 틀 hint, a commit id or order number in its body or a top of under three or over twelve lines, told still with a line naming them, and is then put into the reading list of the .wiki it lies in, wiki/안 읽은 문서.md, at its bottom before the hidden layer as an unchecked line with its title (its # line, else its file name without the date prefix) and its gist (its first > quote line, else its first sentence), unless a link there names it already, checked or not", 3)]
    public static int Run(TextWriter output, string tab, string file)
    {
        var machine = Settings.Machine();
        var home = AgentPanes.Home(machine, Environment.CurrentDirectory);
        var session = AgentPanes.SessionName(home);
        var read = StrangerRead.Engine(machine, home);
        // A session whose producer runs in an Orca tab hears a consumer's tell through its inbox, which a producer that started again
        // takes too; a consumer tab there is typed into through Orca.
        if (tab == AgentPanes.ProducerTab && File.Exists(OrcaSeat.File(session)))
            return Send(output, tab, file, line =>
            {
                try { OrcaSeat.Post(session, line); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"the producer's inbox took no line: {e.Message}", e); }
            }, read);
        if (Handoff.InOrca(session, machine) is { } tabs)
            return Send(output, tab, file, line => (tabs.Find(tab) ?? throw new InvalidOperationException($"no tab {tab} is open in Orca")).Send(line), read);
        // Herdr is found only when the line is sent, so a report is checked, and listed, before a missing Herdr is told.
        return Send(output, tab, file, line => new HerdrAgent(Herdr.Pinned(), session, tab, AgentFiles.Of(machine)).Send(line), read);
    }

    /// <summary>Sends the full path of the result document file to the agent of tab through send; the chat tab is the owner's and takes none.</summary>
    /// <remarks>Sessions do not talk to each other, so neither context grows without end: the one input tell has is the result file, so what
    /// goes between them is only its path.</remarks>
    /// <param name="read">The stranger's read a report gets before it is told; null runs none, as a caller with no engine has it.</param>
    /// <param name="marks">The file that keeps what the read left, nst's own when null.</param>
    public static int Send(TextWriter output, string tab, string file, Action<string> send, StrangerRead.Reader? read = null, string? marks = null)
    {
        if (tab == AgentPanes.ChatTab) { output.WriteLine($"nst: the {AgentPanes.ChatTab} tab is the owner's; tell takes the producer or a consumer tab"); return 1; }
        string path;
        try { path = Path.GetFullPath(file.Trim()); }
        catch (ArgumentException) { path = file; }
        if (!File.Exists(path)) { output.WriteLine($"nst: no file {ChatWindow.Line(path)}"); return 1; }
        // A report under an output/reports/ folder counts as done only once it ends with its 문제 section.
        if (ReportShape.IsReport(path))
        {
            // Before the read only the checks a report had before the report form refuse: the read fixes what the form's own checks would refuse.
            if ((read is null ? ReportShape.Refusal(File.ReadAllText(path)) : ReportShape.Earlier(File.ReadAllText(path))) is { } why) { output.WriteLine($"nst: not told: {why}"); return 1; }
            // The stranger's read rewrites a report once per version of its text, and the check then runs on what it left.
            if (read is not null)
            {
                var said = StrangerRead.Before(path, report: true, read, marks ?? StrangerRead.MarksFile(), out var failed);
                foreach (var line in said) output.WriteLine(line);
                var left = File.ReadAllText(path);
                if (ReportShape.Earlier(left) is { } broke) { output.WriteLine($"nst: not told: after the stranger's read, {broke}"); return 1; }
                // What the read was to fix refuses only when the read ran: a report whose read failed is told with it, said in one line.
                if (ReportShape.Added(left) is { Count: > 0 } held)
                {
                    if (!failed) { output.WriteLine($"nst: not told: after the stranger's read, {held[0]}"); return 1; }
                    output.WriteLine($"nst: the stranger's read did not run to its end, so {path} is told with what the read would have fixed still in it: {string.Join(" | ", held)}");
                }
            }
            // A report that is done goes into the owner's reading list, so none is left out though no session lists it.
            output.WriteLine(ReadingList.Add(path));
        }
        try { send(path); }
        catch (InvalidOperationException e) { output.WriteLine("nst: " + ChatWindow.Line(e.Message)); return 1; }
        output.WriteLine($"told {tab}");
        return 0;
    }

    /// <summary>Whether line is what tell sends: nothing but the full path of a file that exists, as the handoff and the producer recognise a report.</summary>
    public static bool Report(string line) =>
        line.Length > 0 && !line.Any(char.IsControl) && line == line.Trim() && Path.IsPathFullyQualified(line) && File.Exists(line);

    /// <summary>How much of a result document nst hands the producer with its report; the rest it reads with read.</summary>
    const int HandedChars = 20000;

    /// <summary>What the producer's engine gets for line: for a report, the result document's text as nst reads it from disk
    /// now, under its path, so the producer works from what the file holds and never from what a consumer said it holds; any
    /// other line as it is.</summary>
    public static string Handed(string line)
    {
        if (!Report(line)) return line;
        string text;
        try { text = File.ReadAllText(line).ReplaceLineEndings("\n").TrimEnd(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"{line}\n(nst could not read this result document: {e.Message})"; }
        var cut = text.Length > HandedChars ? text[..HandedChars] + $"\n... {text.Length - HandedChars} more characters; read the rest with read" : text;
        return $"{line}\nA consumer reported with this result document; nst read it from disk, and this is what it holds:\n{cut}";
    }
}

/// <summary>A chat pane whose writes take one lock, so the chat window and the handoff never interleave their text.</summary>
public sealed class LockedPane(IChatPane pane) : IChatPane
{
    readonly Lock gate = new();

    public string? ReadLine() => pane.ReadLine();

    public void Write(string text)
    {
        lock (gate) pane.Write(text);
    }
}

/// <summary>Steps a handoff on a thread of its own until stopped; a step that fails prints its reason, but not the same reason
/// twice in a row, and the next step runs a fresh handoff.</summary>
public sealed class HandoffLoop(Func<Handoff> make, IChatPane pane, int stepMs)
{
    /// <summary>How often nst chat steps its handoff.</summary>
    public const int StepMs = 250;

    /// <summary>The machine file's key for the folder new order worktrees go under; without it they go beside the repository's checkout.</summary>
    public const string WorktreeRootKey = "WorktreeRoot";

    readonly ManualResetEventSlim stop = new();

    Thread? thread;

    /// <summary>The loop nst chat runs beside its window: a handoff over pane, the consumer tabs of session through herdr, and
    /// the session's order journal, with the limits Directory.Build.props sets.</summary>
    public static HandoffLoop Over(IChatPane pane, Herdr herdr, string session, IReadOnlyDictionary<string, IReadOnlyList<string>> machine, AgentFiles files)
    {
        var (orders, limits) = (new OrderJournal(OrderJournal.Of(session)), HandoffLimits.Configured());
        var startMs = Settings.Positive("HerdrTimeoutMs");
        return new(() => new Handoff(pane, new HerdrConsumerTabs(herdr, session, AgentPanes.AgentLaunch(machine, consumer: true), AgentPanes.AgentLaunch(machine, research: true), files, startMs), orders, limits, TimeProvider.System,
            new GitWorkFolders(machine.TryGetValue(WorktreeRootKey, out var root) && root.Count == 1 ? Settings.Full(root[0]) : null)), pane, StepMs);
    }

    public void Start()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "handoff" };
        thread.Start();
    }

    /// <summary>Stops stepping and waits for a step under way to end.</summary>
    public void Stop()
    {
        stop.Set();
        thread?.Join();
    }

    /// <summary>Whether the loop ended within ms, by Stop or because its handoff stopped.</summary>
    public bool Ended(int ms) => thread is null || thread.Join(ms);

    void Run()
    {
        var handoff = make();
        string? said = null;
        while (true)
        {
            try
            {
                handoff.Step();
                // The pane closed or the session went; the chat window sees the same and ends too.
                if (handoff.Stopped) return;
                said = null;
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                handoff = make();
                var reason = ChatWindow.Line(e.Message);
                if (reason != said)
                {
                    try { pane.Write($"nst: {reason}\n"); }
                    catch (IOException) { return; }
                    said = reason;
                }
            }
            if (stop.Wait(stepMs)) return;
        }
    }
}
