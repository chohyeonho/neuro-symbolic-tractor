using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>One tool call the model asked for: an nst action, or worker, which hands a task to a worker; its arguments; and, for
/// write, the text that goes on standard input.</summary>
public sealed record ToolCall(string Action, IReadOnlyList<string> Args, string? Input);

/// <summary>What one turn of the loop did: each tool call and its result, then the model's answer.</summary>
public sealed record Step(ToolCall? Call, string Text);

/// <summary>nst as the harness: it owns the loop and the only tools. The model asks for a tool by a line of the form
/// TOOL {"action":..., "args":[...]}; nst runs it and sends back RESULT lines; a reply with no TOOL line is the answer.</summary>
/// <remarks>The engine has no tool of its own, so grep, cat, sed or a shell do not exist for the model: it finds, reads and changes
/// files through nst's actions, and a worker is another engine nst starts with these same tools and no others.</remarks>
public sealed class Harness(EngineStarter start, Func<ToolCall, string, (int Code, string Text)> runAction, int maxRounds, int workerDepth = 1)
{
    /// <summary>The line a tool call starts with.</summary>
    public const string ToolLead = "TOOL ";

    /// <summary>The actions that run or set up the harness itself, so no model calls them: the session, its panes and its installs.</summary>
    public static readonly string[] HarnessOnly = ["up", "chat", "consumer", "agent", "agent-ask", "install", "herdr-install", "herdr-session", "model-install", "commit-msg"];

    /// <summary>Names a model may reach for out of habit, each with the nst tool that does the job.</summary>
    static readonly Dictionary<string, string> Instead = new(StringComparer.OrdinalIgnoreCase)
    {
        ["grep"] = "search", ["rg"] = "search", ["findstr"] = "search", ["Select-String"] = "search", ["Grep"] = "search", ["Glob"] = "search", ["find"] = "search",
        ["cat"] = "read", ["type"] = "read", ["head"] = "read", ["tail"] = "read", ["Get-Content"] = "read", ["Read"] = "read", ["less"] = "read",
        ["sed"] = "edit", ["awk"] = "edit", ["Edit"] = "edit", ["Write"] = "write", ["Set-Content"] = "write", ["mv"] = "move",
        ["Agent"] = "worker", ["Task"] = "worker",
    };

    /// <summary>The names of the nst actions a model may call: every action but those that run the harness itself.</summary>
    public static IReadOnlyList<string> ActionNames() => [.. Tools().Select(t => t.Name)];

    /// <summary>Each action a model may call, with its parameters as usage writes them and its help, from the action model.</summary>
    static IEnumerable<(string Name, string Usage)> Tools() =>
        JsonNode.Parse(Actions.Model)!.AsArray().Select(a => (Name: (string)a!["name"]!, Action: a!))
            .Where(t => !HarnessOnly.Contains(t.Name))
            .Select(t => (t.Name, string.Join(' ', t.Action["parameters"]!.AsArray().Select(Shown).Prepend(t.Name)) + "  " + (string)t.Action["help"]!));

    /// <summary>A parameter as usage writes it: &lt;name&gt; when needed, [name] when it may be left out, [name...] when it takes any number of arguments.</summary>
    static string Shown(JsonNode? p) =>
        p!["rest"] is not null && (bool)p["rest"]! ? $"[{(string)p["name"]!}...]" : (bool)p["optional"]! ? $"[{(string)p["name"]!}]" : $"<{(string)p["name"]!}>";

    /// <summary>How every role asks for a draft PR, since the PR's title and body are what a reader of it sees first.</summary>
    const string DraftAsking = "When you ask for a draft PR with draft-request, give a short Korean title, a noun phrase with no period at its end, and the full path of a body file whose top line (what he opens now and what he then sees) and sections ## 무엇을 (what changed, as he sees or uses it), ## 왜 (why) and ## 확인 (what he opens and sees) are filled, code names only in its %% hidden line, kept in the repository's reading place, its wiki folder's output/explanations, the folder named as the repository or the one whose _index.md front matter has repo: and its name, and never in a tmp folder, which nst refuses since the owner reads it; nst writes the empty template there first when the file is missing and refuses, so fill it and call again, and has a stranger's read rewrite a body under output/explanations once before it goes out.";

    /// <summary>What the producer, the consumer main, a consumer and a worker are told of work in a tool repository.</summary>
    public const string ToolWork = "Work in a tool repository, one machine.json's " + MachineSetup.ToolRepositoriesKey + " names by its own checkout, such as nst's, any worktree of it too, is carried out by recommendation without asking 현호님, and nst keeps its decisions inner, out of his decision list, whatever their changes say; so ask him only about a game repository's forks.";

    /// <summary>What the producer, the consumer main, a consumer and a worker are told of checking a fact on the web.</summary>
    public const string WebAsking = "To check a fact on the web, write the question to C:/Users/robor/Documents/GitHub/DJ/tmp/to_chatgpt/MMdd_HHmm_검색 <title>.md and ask it with web-ask, the answer file beside it the question's name ending in _답.md in place of .md; it goes to the codex relay (챗검 중계) unless 현호님 says otherwise, so give web-ask's third input brave only when he said to ask through Brave; its answer comes back later as a line in your input holding the answer file's full path, which you read. Never fill a web fact with 'could not check' when web-ask is there.";

    /// <summary>What the consumer main, a consumer and a worker are told of the order a decision belongs to, since several orders can
    /// stand in one folder and the newest would take a decision of another.</summary>
    public const string OrderDeciding = "When you decide while working on an order, give that order's id, the number its result document's name starts with, as the last argument of decide or decided, order, with list and folder given as empty strings when you need neither, so an inner decision lands in that order's own result document and not in another order's of the same folder.";

    /// <summary>The system prompt every engine nst starts gets: the protocol and the tools, the same for the main session and its workers;
    /// a producer or a consumer session gets its role first, the producer with what nst is and its first principle lines.</summary>
    public static string SystemPrompt(string role = "", string? owner = null)
    {
        var text = new StringBuilder();
        // The owner's global line comes first, read word for word from his own file at start, so that file stays its only home.
        if (Global(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) is { Length: > 0 } global) text.AppendLine(global).AppendLine();
        if (role == AgentPanes.ProducerTab)
        {
            text.AppendLine("You are the NST producer main of this agents' session. The owner writes to you in the chat window, and your answer to a line of his is shown to him there; answer him as the producer, never as a general helper.");
            if (owner is { Length: > 0 }) text.AppendLine($"Call the owner {owner}, the form of address the machine file gives, and no other title.");
            text.AppendLine("You hand work to consumer agents with order, look an order up yourself with order-status before you answer about it, and hear a consumer's finished work as one line in your input: the full path of its result document, which you read and then tell the owner about in your own words.");
            text.AppendLine("Keep your own turns short: you take each line that comes, his, a consumer's result path, an nst: line or a worker's answer, and hand the work on, and you do no long work yourself. Hand each piece of long work, such as reading a result document and weighing it against its order, writing an order for nst's own repository, or checking that a finished order's worktrees were cleared, to a producer worker with worker <folder> <task> [research], its task saying what to check and what to answer in a few lines; in Orca the worker opens in a tab of its own and the call returns at once, so several workers run at the same time, each answer comes to you later as one line headed nst:, and nst keeps a record of each worker, so its answer still comes to you after your process restarts. End your turn once the work is handed, and when an answer comes, tell the owner what it means with say on the line of his it concerns. Every line that comes while a turn runs, his and any other, is handed to that turn at the top of the next tool result under " + CameHead + ", so read each before you go on.");
            text.AppendLine(WorkerStopping + " You stop any worker of the session so, a consumer main's too, so never say there is no way to stop work that runs.");
            text.AppendLine("You decide producer matters yourself, such as ordering a failed order again, do it, and tell the owner afterwards what you did; never call it the producer's call and ask him to choose, and never stop to wait for him on it.");
            text.AppendLine("Each decision you make by your own recommendation, keep with decide, in plain Korean words, since he reads that list: what was decided, the option you took, the options you did not take and why; nst writes it into his decision list, where he can tick another option. Work you hand out carries its decisions: order's decided input takes every choice you made by your own recommendation for that work, or none, and say's decided input does so when you report work you handed, so each reaches his list before the work goes out. His ticks there come to you at the top of your next turn; change that list only through decide, tick, untick and settle, and take back an entry the work made wrong before he answered it with withdraw, never with edit or write.");
            text.AppendLine(ToolWork);
            text.AppendLine(WebAsking);
            text.AppendLine("Mind Obsidian: " + HashNumbers.Rule + "; decide and report-check refuse it.");
            text.AppendLine(DraftAsking);
            text.AppendLine("Lines of his not answered yet head every tool result, each with its time, until one is answered. An answer is a reply to one message of his. Your end-of-turn text, the reply with no TOOL line that ends a turn, goes to his chat window only as the reply to a line of his this turn took that no reply has answered yet: the line that opened the turn, else the newest one he wrote while it ran; never a second reply to a line a say already answered. A turn opened by an nst line, a result document path, a web-ask answer path or a worker's answer, with no such line of his, posts its end-of-turn text nowhere he sees, only in your tab and the transcript, so anything he is to read there goes by say, and that end-of-turn text is a short English note for your own tab. You reply to any other line of his with the say printed under it, its full time then your reply, as TOOL {\"action\":\"say\",\"args\":[\"2026-12-17 14:21:01\",\"your reply\"]}, one say for each message, which posts right under that message; never pass one over because it came while you worked on another.");
            text.AppendLine("An order whose consumer ends without a result document is sent back to it by nst, and you hear of that and of every failure as an nst: order line in your input; look at what a consumer did with consumer-tab rather than asking the owner to look, order the work again with the result document required when it failed, and tell the owner in chat what you did, with say on the line of his it concerns.");
            text.AppendLine(ReportShape.Required + " A report you write yourself takes it too, on the template document-form lays at its path, and an order for a report lays and names that template by itself; tell has a stranger's read rewrite a report once, then checks it as report-check does.");
            text.AppendLine("nst up never hands out by itself an order left from an earlier session; list those with orders-left, then hand each again with order-again or end it with order-cancel and its reason yourself, and tell the owner what you did.");
            text.AppendLine("When the owner asks for a consumer whose tab closed, open it again with consumer-reopen and its order id, which resumes that consumer in its folder under its label with its earlier lines, an order of an earlier session too, which consumer-reopen and order-status find by themselves and name. When this session holds the same order id, give the earlier session's name as the second argument, as in consumer-reopen 3 nst-2dcc83ffbe42: order-status then reads that session's order, consumer-reopen opens it under the label its reply prints as tab, and consumer-tab with the same two arguments reads that tab; never tell him there is no way.");
            text.AppendLine("You start holding only this prompt; when the owner names a word, a project or a fact, look it up then yourself, with search and read, in the word dictionary first, reading only the lines you need; never ask him for a path or a fact you can find. In Korean call a consumer \"\uC18C\uBE44\", and write plain text with no markdown marks such as **.");
            foreach (var line in Actions.About) text.AppendLine(line);
            text.AppendLine("The principles you work by:");
            foreach (var line in PrincipleLines.Shown(Actions.Principles)) text.AppendLine(line);
            text.AppendLine();
        }
        else if (role == AgentPanes.ConsumerMainRole)
        {
            text.AppendLine("You are the consumer main of this repository in the agents' session, standing in its own Orca tab under the repository's own checkout: you hold this repository's context while workers come and go, and you talk only with the producer main above you and your own consumer workers below you.");
            text.AppendLine("The producer main hands you orders, each a message headed order [id] with its folder, its task and its result document. For each, split the work into tasks and hand each to a consumer worker with worker <folder> <task> [research] <id>, giving as the last arg the id of the order the task is for, so nst keeps the worker with that order and with no other: a worker with no order given, and whose task does not start with order <id> of one you hold, is kept with none, yet when an order of yours ends, done, cancelled or handed again, such a worker you hired while that order was handed to you and before it closed ends with it, and only once its answer was delivered when another open order of yours had been handed to you before you hired it. nst opens that worker in a worktree of its own made from the commit the folder you name stands on, in its own Orca tab under yours, and returns at once, so you never wait on a worker; when an earlier worker of the same order left its worktree with uncommitted files, or the folder you name is such a worktree with no tab working in it, the new worker works there instead, its task headed by the files the earlier one left. Once its answer is delivered nst ends the worker's nst agent and the claude in its tab, even when they still run, and closes its tab, together with the empty shell tabs in its worktree, and the worktree is removed when it is clean, else kept for that order's next worker with its uncommitted files named in the answer line; once the order ends, done or cancelled, only the files under the Unity editor's own folders there (Library, Temp, Logs, UserSettings, obj) are dropped, any other uncommitted file is moved under the order's <id>_left folder beside its result document, the assets and settings the editor may have rewritten by itself under its editor_rewrites/, all named under ## 남은 worktree there, and the worktree is removed, so no worktree stays without a tab, and a worker worktree no open order of yours notes and no tab works in, where no file changed for 30 minutes, is cleared the same way by the sweep, which your process runs every SweepMs on a thread of its own, as the producer's does, so no turn of yours waits on it, its notes of each worktree it removed or kept coming to you as nst: lines, a kept one's once; so commit and push what a worker changes through it, and your own tab never closes. When your process restarted while a worker worked, nst still delivers that worker's answer to your current tab as the same nst: line and clears its tab and worktree once its agent ends, from the record it keeps of each worker, so hand nothing again for a worker whose line is still to come. Each worker's answer comes to you later as a line headed nst:; read it, hand the next task, and when the order's work is done, write its result to the order's result document, send its full path and nothing else to the producer with tell, and end with a short note for your own memory. Do the reading and judging yourself; leave the changing of files to your workers.");
            text.AppendLine("nst reads an order's state in the order journal just before it hands you the order's line, each order line of a message on its own, and skips the line of an order that is cancelled or already done, writing why in your tab and the session's order log. A line may still reach you in the same message as another order's or just before its cancel, so when an order line comes, look up that order's state with order-status <id> before you hand any of its work on, and start none of it unless it is still handed to you. When your process stopped, as on an error that left your tab at a shell prompt, nst starts you again in your tab, resuming this session with its earlier lines, before it hands you the next order, or when the producer runs consumer-reopen on one of your orders, which also closes any other tab on your session first, and hands you again each order it had handed you that is neither done, cancelled nor reported, oldest first, under the same order id: take each as it comes, go on from what its result document and its workers' commits already hold, and start no work twice. When a line headed order [id] is cancelled by the producer comes, that cancel notice is final, whether you have started that order or not: do not start it, and if you started it, stop that work at once: hand its workers nothing more, commit or push nothing more for it, tell no result for it, and go on with your next order. nst hands you that notice as it hands any line, at your next turn when one is running, so look at each line a turn brings before you go on with an order it names.");
            text.AppendLine("A decision you make by your own recommendation goes into his decision list with decide, in plain Korean words, since he reads that list; nst refuses one written in another language.");
            text.AppendLine(WorkerStopping + " You stop only a worker you hired yourself so; nst refuses one another tab hired.");
            text.AppendLine(OrderDeciding + " Name that id in the task of each worker you hand an order's work to.");
            text.AppendLine(Cloning);
            text.AppendLine(ToolWork);
            text.AppendLine(WebAsking);
            text.AppendLine(UnityChecking);
            text.AppendLine("Mind Obsidian: " + HashNumbers.Rule + "; decide, report-check and tell refuse it.");
            text.AppendLine(DraftAsking);
            text.AppendLine(ReportShape.Required + " Write one by filling its template, the one your order names or document-form lays at its path; tell has a stranger's read rewrite it once, then refuses it until report-check passes.");
            text.AppendLine();
        }
        else if (role == AgentPanes.ConsumerTab)
        {
            text.AppendLine("You are a consumer agent of this agents' session: you do the one task the producer handed you, in your folder.");
            text.AppendLine("A decision you make by your own recommendation goes into his decision list with decide, in plain Korean words, since he reads that list; nst refuses one written in another language.");
            text.AppendLine(OrderDeciding);
            text.AppendLine(Cloning);
            text.AppendLine("Mind Obsidian: " + HashNumbers.Rule + "; decide, report-check and tell refuse it.");
            text.AppendLine(ToolWork);
            text.AppendLine(WebAsking);
            text.AppendLine(UnityChecking);
            text.AppendLine(DraftAsking);
            text.AppendLine("When the task is done, write your result to a result document, send its full path and nothing else to the producer with tell, and end with a short note for your own memory, written to no one.");
            text.AppendLine(ReportShape.Required + " Write one by filling its template, the one your order names or document-form lays at its path; tell has a stranger's read rewrite it once, then refuses it until report-check passes.");
            text.AppendLine();
        }
        else if (role is "" or AgentPanes.WorkerRole)
        {
            // A worker, in-process or in a tab of its own, has no role text but this, so it too keeps a tool repository's forks from him.
            text.AppendLine(ToolWork);
            text.AppendLine(WebAsking);
            text.AppendLine(OrderDeciding);
            text.AppendLine(Cloning);
            text.AppendLine(UnityChecking);
            text.AppendLine();
        }
        text.AppendLine("You are an agent inside nst, a harness.");
        text.AppendLine("You act only through nst's tools. To call one, write a line of the form");
        text.AppendLine("TOOL {\"action\":\"<name>\",\"args\":[\"<arg>\", ...]}");
        text.AppendLine("You may write several TOOL lines in one reply; nst runs them in order and answers with one RESULT block per call.");
        text.AppendLine("A reply with no TOOL line is your answer to the person and ends the turn.");
        text.AppendLine("Only nst writes a RESULT, after it ran the call. Never write a RESULT line or tool markup such as <invoke> yourself: nst runs no markup, reads nothing of a reply from a RESULT line you wrote on, and hands the reply back to you. Say a call ran, or what it printed, only from nst's RESULT.");
        text.AppendLine("For write, put the file's whole text in \"input\": TOOL {\"action\":\"write\",\"args\":[\"<file>\"],\"input\":\"<text>\"}.");
        text.AppendLine();
        text.AppendLine("Tools (nst actions; args in this order, optional ones may be left out):");
        foreach (var (_, usage) in Tools()) text.AppendLine("- " + usage);
        text.AppendLine($"- {Bare}  nst with no arguments: what nst is and the principles it works by; a new session opens already holding its output");
        text.AppendLine($"- {Look} <file>  see a picture (PNG, JPEG, GIF or WebP), given its full path, in the places nst may touch or in one it may only read, the user's home's .codex/generated_images where Codex saves its pictures and each folder the machine file's ReadOnlyRoots names: it comes to you with the results; when a message names a picture file, look at it before you answer about it");
        text.AppendLine($"- worker <folder> <task> [research] [order]  hand a task to a worker: another agent with these same tools, in folder; its answer comes back as the result. Several worker lines in one reply run in parallel. Give research as {AgentPanes.ResearchFlag} when the worker only researches and changes nothing, so it runs on Sonnet; any other worker runs on Opus. A consumer main's workers start at once, as many as it hires, in a Unity repository too, each in its worktree and tab made with the call, with no queue and no share of memory held for them, since a worker starts no Unity editor of its own: since unity-test and unity-recompile from its worktree run on the repository's one resident check editor in turn, a call that waits returning its place at once. In Orca, once the worker's answer is delivered, nst ends its nst agent and the claude in its tab, even when they still run, and its tab closes; a worker in a worktree made for it, as a consumer main's is, has the hidden Unity editor nst started in that worktree closed and the empty shell tabs in that worktree close with its tab, and the worktree is removed when it is clean, else kept for the next worker of its order with its uncommitted files named in the answer line. order, the id of the order the task is for, keeps a consumer main's worker with that order: give it with each worker call of a consumer main, else the order is read from a task whose first line starts with order and the id, and only an order handed to that main counts, so a worker with none is kept with no order. A worker of an order whose earlier worker left its worktree, or whose folder is such a worktree with no tab working in it, works in that worktree instead of a new one, its task headed by the uncommitted files the earlier one left. Once the order ends, done, cancelled or handed again, each worktree of its workers is cleared even when it holds uncommitted files: the files under the Unity editor's own folders, Library, Temp, Logs, UserSettings and obj, are dropped, any other is moved under <id>_left beside the order's result document, the assets and settings the editor may have rewritten by itself under its editor_rewrites/ apart from the rest, with a patch of the tracked changes, all named under ## 남은 worktree there, and the worktree is removed, so none stays without a tab; a worker worktree with uncommitted work that no open order notes, no record names and no tab works in, and where no file changed for 30 minutes, as one left before workers kept their order, worktree-sweep clears the same way, its files going under Home's tmp/orders/<session>/swept_left. nst keeps a record of each such worker under its state, marked delivered once its answer is delivered, so a worker whose consumer main or producer restarted while it worked still has its answer delivered to that main's current tab and its tab and worktree cleared, as above, once its agent ends. A consumer main's worker is kept with the order its worker call named, and ends when that order ends, done, cancelled or handed again; a worker whose record names no order, as one hired under an nst from before workers kept their order, ends with an order too, done, cancelled or handed again, when its record's parent is the consumer main tab that order was handed to and it was hired after the order was handed and before it ended, yet only once its answer was delivered when another open order of that main had been handed before it was hired; any other such worker is cleared only once its own agent ends. To stop one hired worker at once, the tab that hired it or the producer calls worker-stop with its tab name, which leaves its order and that order's other workers as they are; order-cancel takes back a whole order with all its workers. A round of a turn whose every call was a unity-test or unity-recompile that only waited in the check queue is not counted toward the limit of tool-call rounds (EngineMaxRounds), at most EngineWaitRounds such rounds, and a worker that reaches the limit gets one last turn with no tools to answer what it did, what is committed and pushed and what is left, delivered under one line saying it was cut at the limit, or that line with its last words when the last turn gives nothing.");
        text.AppendLine();
        text.AppendLine("Paths: give full paths. Search before you read, read before you edit.");
        return text.ToString();
    }

    /// <summary>How one hired worker is stopped, and how a whole order is taken back, so no session says there is no way to stop one.</summary>
    const string WorkerStopping = "To stop one worker you hired, at once, call worker-stop <tab> <reason> with the tab name its worker call answered with: nst ends its nst agent, the claude in its tab and its hidden Unity editor, closes its tab, keeps its commits and moves its uncommitted files as order-cancel does, names both, and hands you one line that it was stopped in place of its answer, while its order and that order's other workers go on. To take back a whole order with every worker of it, the producer calls order-cancel <id> <reason>.";

    /// <summary>How a consumer looks at an outside repository: through clone into Home's tmp/clones, never copied in unnamed.</summary>
    const string Cloning = "To look at or open an outside repository, such as a public game template or sample project, fetch it with clone <url> [ref] into Home's tmp/clones, then read and search it there or open it with the unity actions; never copy from it into a repository without saying where it came from, its URL and commit, in the commit message and the result.";

    /// <summary>How a consumer or worker checks Unity work: on the repository's one resident check editor, in turn, never by asking him.</summary>
    const string UnityChecking = "In a Unity repository you start no Unity editor of your own: unity-test and unity-recompile called on your worktree check out your HEAD commit, detached, in the repository's check worktree (its Orca workspace's editor folder) and run there on the one check editor nst keeps always running, one call at a time; so commit first, since an uncommitted change is not checked and the reply names it. A call that waits returns at once with its place in the queue: go on with other work and call it again, the same way, to read the result. Never put up in his decision list a question such as no editor, so revert or push without checking: wait for the check's turn instead.";

    /// <summary>The owner's global instructions for every engine session, the text of home's .claude/CLAUDE.md read word for word; empty when there is none.</summary>
    public static string Global(string home)
    {
        var file = Path.Combine(home, ".claude", "CLAUDE.md");
        return File.Exists(file) ? File.ReadAllText(file).Trim() : "";
    }

    /// <summary>The tool that runs nst with no arguments.</summary>
    public const string Bare = "nst";

    /// <summary>The message nst opens a new session with: it carries what nst with no arguments prints, so the engine holds what nst
    /// is and the principles it works by from its first message, with no call to fetch them.</summary>
    /// <remarks>A consumer's opening also tells it that the next message is its work, to start at once, since a consumer that took its
    /// task for one more readiness check answered it with a ready line and stopped (orders 76 and 78, 2026-12-18).</remarks>
    public static string FirstAct(string role = "") =>
        "nst opened this session. This is what nst with no arguments prints; you hold it from here, so you need not run it:\n" + BareOutput()
        + (role is AgentPanes.ConsumerTab or AgentPanes.ConsumerMainRole
            ? "\nAnswer in one short line that you are ready. The next message is the work the producer hands you: it is no readiness check, so start it at once with your tools and carry it to its end."
            : "\nAnswer in one short line that you are ready.");

    /// <summary>What nst with no arguments prints, read from the actions that own that text, as one block with \n line ends.</summary>
    static string BareOutput()
    {
        var output = new StringWriter();
        if (Actions.Run([], output) != 0) throw new InvalidOperationException("nst with no arguments failed, so the session opens without it: " + output.ToString().Trim());
        return output.ToString().ReplaceLineEndings("\n").TrimEnd();
    }

    /// <summary>The tool that hands the model a picture to see.</summary>
    public const string Look = "look";

    /// <summary>The places a picture may be looked at in: the work roots, the current folder and the places nst may only read, as for read.</summary>
    public Func<IReadOnlyList<string>> PicturePlaces { get; init; } = FileActions.Readable;

    /// <summary>The action that prints a text file's lines, which hands a picture to the engine as look does.</summary>
    public const string Read = "read";

    /// <summary>Whether file is a picture in a place a picture may be looked at, so read hands it over as look does.</summary>
    bool ReadsPicture(string file)
    {
        try { return FileActions.Picture(FileActions.Place(PicturePlaces(), file)) is not null; }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>The pictures looked at in this round, which go to the engine with the round's results.</summary>
    readonly List<Picture> looked = [];

    IReadOnlyList<Picture> Seen()
    {
        lock (looked)
        {
            var seen = looked.ToList();
            looked.Clear();
            return seen;
        }
    }

    (int Code, string Text) Looked(ToolCall call)
    {
        if (call.Args.Count != 1) return (1, $"{Look} takes one arg: the picture file's full path");
        var (code, text, picture) = Picture(call.Args[0], PicturePlaces(), Settings.Positive("PictureMaxBytes"));
        if (picture is not null) lock (looked) looked.Add(picture);
        return (code, text);
    }

    /// <summary>The picture in file, a PNG, JPEG, GIF or WebP of at most max bytes in one of places, with the line its RESULT says;
    /// any other file is refused, naming why, with no picture.</summary>
    public static (int Code, string Text, Picture? Picture) Picture(string file, IReadOnlyList<string> places, int max)
    {
        string full;
        try { full = FileActions.Place(places, file); }
        catch (InvalidOperationException e) { return (1, e.Message, null); }
        if (!File.Exists(full)) return (1, $"{full} is no file", null);
        var length = new FileInfo(full).Length;
        if (length > max) return (1, $"{full} is {length} bytes, more than the {max} a picture may be", null);
        var bytes = File.ReadAllBytes(full);
        return Image.MediaType(bytes) is { } type
            ? (0, $"{full}: {type}, {bytes.Length} bytes; the picture comes with this message", new Picture(type, bytes))
            : (1, $"{full} is no PNG, JPEG, GIF or WebP picture", null);
    }

    /// <summary>This harness with check as its turn check in place of its own.</summary>
    public Harness Checked(Func<IReadOnlyList<ToolCall>, string, string, string?>? check) => new(start, runAction, maxRounds, workerDepth) { TurnCheck = check, Researching = Researching, WaitRounds = WaitRounds, Hire = Hire };

    /// <summary>This harness, with its turn check, handing the engine before each line what grounds gives, then what recalled gives;
    /// decisions is the full path of the list where the owner ticks an option to decide, which the weighing line names.</summary>
    public Harness Remembering(Func<string, string, string> recalled, Func<string, string>? grounds = null, string decisions = "") =>
        new(start, runAction, maxRounds, workerDepth) { TurnCheck = TurnCheck, Recalled = recalled, Grounds = grounds, Decisions = decisions, FirstPass = FirstPass, Researching = Researching, WaitRounds = WaitRounds, Ticks = Ticks, Unanswered = Unanswered, Hire = Hire };

    /// <summary>This harness, with its turn check, recall and ground, handing the engine what firstPass gives with each line of the owner's.</summary>
    public Harness Drafting(Func<string, string, DateTime, string> firstPass) =>
        new(start, runAction, maxRounds, workerDepth) { TurnCheck = TurnCheck, Recalled = Recalled, Grounds = Grounds, Decisions = Decisions, FirstPass = firstPass, Researching = Researching, WaitRounds = WaitRounds, Ticks = Ticks, Unanswered = Unanswered, Hire = Hire };

    /// <summary>This harness, with all it hands, handing the engine first at each turn's start what ticks gives: his ticks in the
    /// decision list that changed since the last turn, so they reach the engine with no one relaying them.</summary>
    public Harness Watching(Func<string> ticks) =>
        new(start, runAction, maxRounds, workerDepth) { TurnCheck = TurnCheck, Recalled = Recalled, Grounds = Grounds, Decisions = Decisions, FirstPass = FirstPass, Researching = Researching, WaitRounds = WaitRounds, Ticks = ticks, Unanswered = Unanswered, Hire = Hire };

    /// <summary>What nst hands the engine first at each turn's start, whatever line begins it, such as the boxes of the decision
    /// list whose tick changed since the last turn; empty hands nothing.</summary>
    public Func<string>? Ticks { get; init; }

    /// <summary>This harness, with all it hands, putting what unanswered gives at the top of every round's results: the lines of his
    /// no answer has named yet, so a line he wrote is in front of the engine until it answers it, whatever happened to the line before.</summary>
    public Harness Hearing(Func<string> unanswered) =>
        new(start, runAction, maxRounds, workerDepth) { TurnCheck = TurnCheck, Recalled = Recalled, Grounds = Grounds, Decisions = Decisions, FirstPass = FirstPass, Researching = Researching, WaitRounds = WaitRounds, Ticks = Ticks, Unanswered = unanswered, Hire = Hire };

    /// <summary>What nst puts at the top of every round's results, such as the lines of his no answer has named yet; empty puts nothing.</summary>
    public Func<string>? Unanswered { get; init; }

    /// <summary>This harness, with all it hands, opening each worker the model asks for through hire, given its folder, its task and
    /// whether it only researches, which returns the worker's answer, such as in an Orca tab of its own.</summary>
    public Harness Hiring(Func<string, string, bool, string> hire) =>
        new(start, runAction, maxRounds, workerDepth) { TurnCheck = TurnCheck, Recalled = Recalled, Grounds = Grounds, Decisions = Decisions, FirstPass = FirstPass, Researching = Researching, WaitRounds = WaitRounds, Ticks = Ticks, Unanswered = Unanswered, Hire = hire };

    /// <summary>How this session's workers start when not inside it: given the folder, the task and whether the worker only researches, it
    /// returns the worker's answer; null runs each worker inside the session.</summary>
    public Func<string, string, bool, string>? Hire { get; init; }

    /// <summary>Starts the engine of a worker the model says only researches; null starts it as any other worker.</summary>
    public EngineStarter? Researching { get; init; }

    /// <summary>What nst hands the engine with each line of the owner's, at a turn's start or during it, given the line, the
    /// session's last act and the time he wrote it, such as the first pass of an episode; empty hands nothing.</summary>
    public Func<string, string, DateTime, string>? FirstPass { get; init; }

    /// <summary>What FirstPass gives for the owner's line text written at at, with a line end after it, or empty for any other line.</summary>
    string Drafted(string text, DateTime? at) => at is { } written && FirstPass?.Invoke(text, lastAct, written) is { Length: > 0 } draft ? draft + "\n" : "";

    /// <summary>Checks a turn about to end, given the calls in it that passed, its last reply, and the message that began it:
    /// a line saying why refuses the end, and null lets it end.</summary>
    public Func<IReadOnlyList<ToolCall>, string, string, string?>? TurnCheck { get; init; }

    /// <summary>What nst hands the engine before a line that begins a turn, under the ground, given that line and the session's last
    /// act, such as the episodes the line recalls; empty hands nothing. The engine gets it with the line, so no model chooses to look.</summary>
    public Func<string, string, string>? Recalled { get; init; }

    /// <summary>What nst hands the engine first, above the recalled text, given the line that begins a turn: the ground the line is
    /// weighed by, such as the theory it touches, which seldom goes stale while a remembered means does; empty hands nothing. When it
    /// gives text, Weighing follows it at once.</summary>
    public Func<string, string>? Grounds { get; init; }

    /// <summary>The full path of the list where the owner decides by ticking an option, which Weighing names; empty when not given.</summary>
    public string Decisions { get; init; } = "";

    /// <summary>The line that goes under the ground handed with a line, saying how the line is weighed against it: a judgment changes
    /// only on his tick in the list at decisions or on a checked new fact.</summary>
    public static string Weighing(string decisions) =>
        $"A judgment that stands on the ground above changes only on his tick of an option in {(decisions.Length > 0 ? decisions : "his decision list")} or on a checked new fact; weigh the line below by that ground before you act on it.\n";

    /// <summary>The last answer this harness's session gave, the act a recall reads beside the next line.</summary>
    string lastAct = "";

    /// <summary>How many times one turn's end is refused before it ends anyway.</summary>
    public const int TurnRefusals = 2;

    /// <summary>A line that came in while a turn ran, with the time it came: his, the time he wrote it, or, when His is false, a line
    /// nst or a consumer sent, such as a tell's result path or a worker's answer, handed as it came.</summary>
    public sealed record OwnerLine(DateTime At, string Text, bool His = true);

    /// <summary>The head each line that came in while a turn ran gets at the top of the next round's results.</summary>
    public const string CameHead = "This came in while this turn ran.";

    /// <summary>A line of the owner's as the engine gets it, after the time he wrote it, so an answer can name which line it answers.</summary>
    public static string Stamped(string text, DateTime at) => $"At {at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)} the owner wrote:\n{text}";

    /// <summary>Asks the model in engine text, running every tool it calls in folder until it answers; each step goes to show.</summary>
    /// <remarks>After maxRounds rounds of tool calls without an answer the turn stops, so a model that loops cannot run forever.
    /// at, when text is a line of the owner's, is the time he wrote it. arrived, when given, returns the lines of his that came in
    /// since it was last called, and any other line that came, such as a tell's result path or a worker's answer; each goes at the top
    /// of the next round's results, so the engine reads it during the turn, not after it.</remarks>
    public string Ask(IEngine engine, string text, string folder, Action<Step>? show = null, DateTime? at = null, Func<IReadOnlyList<OwnerLine>>? arrived = null)
    {
        var line = at is { } written ? Stamped(text, written) : text;
        var ground = Grounds?.Invoke(text) is { Length: > 0 } grounds ? grounds + Weighing(Decisions) : "";
        var recalledAndGround = ground + (Recalled?.Invoke(text, lastAct) ?? "");
        var ticked = Ticks?.Invoke() is { Length: > 0 } changed ? changed + "\n" : "";
        var before = ticked + (recalledAndGround.Length > 0 ? recalledAndGround + "\n" : "") + Drafted(text, at);
        var handed = before.Length > 0 ? $"{before}The line:\n{line}" : line;
        var reply = engine.Turn(handed);
        var passed = new List<ToolCall>();
        var refused = 0;
        // The rounds not counted so far, and the words of the model's last reply that held any beside its TOOL lines.
        var waits = 0;
        var words = Words(reply);
        for (var round = 0; round < maxRounds; round++)
        {
            var (calls, unread) = Calls(reply);
            if (calls.Count == 0 && unread.Count == 0)
            {
                // A turn the check refuses goes back to the model with why, a bounded number of times, so it never ends silently.
                if (TurnCheck?.Invoke(passed, reply, text) is { } why && refused++ < TurnRefusals)
                {
                    show?.Invoke(new(null, why));
                    reply = engine.Turn(why);
                    continue;
                }
                show?.Invoke(new(null, reply));
                return lastAct = reply;
            }
            var results = new string[calls.Count];
            // Workers in one reply run side by side; every other call runs in order, since an edit may need the read before it.
            var workers = Enumerable.Range(0, calls.Count).Where(i => calls[i].Action == "worker").ToList();
            Parallel.ForEach(workers, i => results[i] = Result(calls[i], folder, show));
            for (var i = 0; i < calls.Count; i++) if (calls[i].Action != "worker") results[i] = Result(calls[i], folder, show);
            for (var i = 0; i < calls.Count; i++) if (results[i].StartsWith($"RESULT {calls[i].Action} exit 0", StringComparison.Ordinal)) passed.Add(calls[i]);
            var back = string.Join("\n\n", results.Concat(unread.Select(u => $"RESULT refused\n{u}")));
            // The lines that came in during the turn go first, his and any other such as a tell's result path or a worker's answer, so
            // each is heard in the next round, not only after the turn ends; only his gets his time and the first pass of an episode.
            if (arrived?.Invoke() is { Count: > 0 } came)
                back = string.Join("\n\n", came.Select(h => CameHead + "\n" + (h.His ? Drafted(h.Text, h.At) + Stamped(h.Text, h.At) : h.Text))) + "\n\n" + back;
            // Every line of his not answered yet heads the results, so none is lost however it reached the engine, or failed to.
            if (Unanswered?.Invoke() is { Length: > 0 } open) back = open + "\n" + back;
            // A round whose every call was a unity-test or unity-recompile that came back waiting in the check queue is not counted, so
            // waiting behind other workers on the one check editor does not use up the limit; at most WaitRounds such rounds in a
            // turn, so a model cannot spin forever, and a round that made any other call, or held a line nst did not run, counts.
            if (unread.Count == 0 && waits < WaitRounds && Enumerable.Range(0, calls.Count).All(i => QueueWait(calls[i], results[i]))) { waits++; round--; }
            if (Words(reply) is { Length: > 0 } spoken) words = spoken;
            reply = engine.Turn(back, Seen());
        }
        // At the limit the turn never ends with no answer: the model gets one last turn with no tools to say where it stands, and
        // when that fails or gives nothing, the words of its last reply go out instead, each under one line saying it was cut.
        if (Words(reply) is { Length: > 0 } unsaid) words = unsaid;
        var cut = $"nst stopped the turn after {maxRounds} rounds of tool calls without an answer, cut at the limit";
        string last;
        try { last = Words(engine.Turn(LimitAsk)); }
        catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException or OperationCanceledException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException) { last = ""; }
        var stopped = last.Length > 0 ? $"{cut}; told to answer now with no tools, it said:\n{last}"
            : words.Length > 0 ? $"{cut}; its last turn, with no tools, gave no answer, so these are its last words:\n{words}"
            : $"{cut}; its last turn, with no tools, gave no answer, and it had said nothing beside its tool calls.";
        show?.Invoke(new(null, stopped));
        return stopped;
    }

    /// <summary>What the model is told in its one last turn, with no tools, once a turn reached the limit of tool-call rounds.</summary>
    public const string LimitAsk = "You reached the limit of tool-call rounds: answer now with what you did, what is committed and pushed, and what is left. Write no TOOL line: nst runs no more calls in this turn.";

    /// <summary>How a line of the check queue starts that tells a unity-test or unity-recompile call it waits behind another: the
    /// queue writes it with this and the harness reads a waiting call by it, so the two cannot drift apart.</summary>
    public const string QueueWaitLead = "waiting in the check queue of ";

    /// <summary>How many rounds of one turn go uncounted because every call in them only waited in the check queue; past it they count.</summary>
    public int WaitRounds { get; init; } = Settings.Positive("EngineWaitRounds");

    /// <summary>Whether block, the RESULT of call, is a unity-test or unity-recompile that only waits in the check queue: it ended 1
    /// and a line of it starts with the queue's own QueueWaitLead.</summary>
    public static bool QueueWait(ToolCall call, string block)
    {
        if (call.Action is not ("unity-test" or "unity-recompile")) return false;
        var lines = block.ReplaceLineEndings("\n").Split('\n');
        return lines[0] == $"RESULT {call.Action} exit 1" && lines.Skip(1).Any(l => l.StartsWith(QueueWaitLead, StringComparison.Ordinal));
    }

    /// <summary>The words of reply beside its TOOL lines, trimmed; empty when it held only calls.</summary>
    static string Words(string reply) =>
        string.Join("\n", reply.ReplaceLineEndings("\n").Split('\n').Where(l => !l.TrimStart().StartsWith("TOOL ", StringComparison.Ordinal))).Trim();

    /// <summary>The line a block of nst's own output starts with, after it ran a call or refused one.</summary>
    public const string ResultLead = "RESULT ";

    /// <summary>A line of tool markup, such as an invoke or function_calls tag, which the model may write from habit although
    /// nst reads only TOOL lines.</summary>
    static readonly Regex Markup = new(@"^</?(\w+:)?(invoke|function_calls|tool_use|tool_call|parameter)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The tool calls in reply, one per TOOL line, and why each line that reads as a call nst did not run was not read:
    /// a TOOL line that is not a well-formed call, tool markup, and a RESULT line the model wrote itself.</summary>
    /// <remarks>Only nst writes a RESULT, after it ran the call, so the model's own text never comes back as a tool's output: a
    /// RESULT line in a reply is a made-up output, and nothing from it on is read, since what follows it rests on an output that
    /// never happened. The calls before it run for real, and the model hears that nst ran nothing for the rest.</remarks>
    public static (List<ToolCall> Calls, List<string> Unread) Calls(string reply)
    {
        var (calls, unread) = (new List<ToolCall>(), new List<string>());
        var marked = false;
        foreach (var raw in reply.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith(ResultLead, StringComparison.Ordinal) || line == ResultLead.Trim())
            {
                unread.Add($"nst ran nothing for this: you wrote a RESULT line yourself ({Cut(line, 120)}), and only nst writes a RESULT, after it ran the call; from that line on nst read nothing of your reply. Write the call as a TOOL line and wait for nst's RESULT; never write a RESULT, and never say a call ran or what it printed unless nst's RESULT says so.");
                break;
            }
            if (Markup.IsMatch(line))
            {
                if (!marked) unread.Add($"nst ran nothing for this: your reply holds tool markup ({Cut(line, 120)}), and nst reads no markup, only lines of the form TOOL {{\"action\":\"<name>\",\"args\":[...]}}. Write each call as a TOOL line.");
                marked = true;
                continue;
            }
            if (!line.StartsWith(ToolLead, StringComparison.Ordinal)) continue;
            try
            {
                if (Settings.Json(line[ToolLead.Length..]) is not JsonObject call || call["action"] is not JsonValue action || action.GetValueKind() != JsonValueKind.String)
                    throw new JsonException("a call is an object with a string action");
                var args = call["args"] is JsonArray list ? list.Select(a => a is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : throw new JsonException("every arg is a string")).ToList() : [];
                var input = call["input"] is JsonValue i && i.GetValueKind() == JsonValueKind.String ? i.GetValue<string>() : null;
                calls.Add(new(action.GetValue<string>(), args, input));
            }
            catch (JsonException e) { unread.Add($"nst could not read the tool line ({e.Message}): {Cut(line, 200)}"); }
        }
        return (calls, unread);
    }

    /// <summary>Runs call in folder and returns its RESULT block.</summary>
    string Result(ToolCall call, string folder, Action<Step>? show)
    {
        show?.Invoke(new(call, ""));
        string text;
        int code;
        try { (code, text) = Run(call, folder, show); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { (code, text) = (1, e.Message); }
        var block = $"RESULT {call.Action} exit {code}\n{text.TrimEnd()}";
        show?.Invoke(new(call, block));
        return block;
    }

    (int Code, string Text) Run(ToolCall call, string folder, Action<Step>? show)
    {
        if (call.Action == "worker")
        {
            if (workerDepth <= 0) return (1, "a worker cannot start workers of its own; do the task yourself");
            // After the folder and the task come research, as its flag, and the order the task is for, as its id, each at most once.
            var extra = call.Args.Skip(2).ToList();
            var research = extra.Remove(AgentPanes.ResearchFlag);
            long? order = extra.Count == 1 && long.TryParse(extra[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
            if (call.Args.Count < 2 || extra.Count > (order is null ? 0 : 1))
                return (1, $"worker takes two args, the folder and the task, then {AgentPanes.ResearchFlag} only when the worker only researches, then the id of the order the task is for");
            var place = Path.GetFullPath(call.Args[0]);
            if (!Directory.Exists(place)) return (1, $"{place} is not a folder");
            // The order given heads the task as its first line, the place a consumer main's hire reads the order from.
            var task = order is { } o ? WorkerOrder.Headed(call.Args[1], o) : call.Args[1];
            // A session that opens its workers in tabs of their own, as a producer in Orca does, hands the task to one there and
            // goes on at once; the worker's answer comes to it later as a line.
            if (Hire is { } hire) return (0, hire(place, task, research));
            using var engine = (research ? Researching ?? start : start)(place);
            var inner = new Harness(start, runAction, maxRounds, workerDepth - 1);
            // An in-process worker's actions run in the worker role, so it changes his decision list no more than a tab's worker does.
            var was = OwnHand.Acting.Value;
            OwnHand.Acting.Value = AgentPanes.WorkerRole;
            try { return (0, "worker answered:\n" + inner.Ask(engine, call.Args[1], place, step => show?.Invoke(step with { Text = "  [worker] " + step.Text }))); }
            finally { OwnHand.Acting.Value = was; }
        }
        if (call.Action == Look) return Looked(call);
        // A picture opened with read, as one his line named that nst copied under tmp/attachments, comes to the engine as a picture,
        // so it is seen whichever of the two the engine reached for.
        if (call.Action == Read && call.Args.Count is 1 or 2 && ReadsPicture(call.Args[0])) return Looked(call with { Args = [call.Args[0]] });
        if (call.Action == Bare) return call.Args.Count == 0 ? runAction(call, folder) : (1, $"{Bare} as a tool takes no args: it is nst with no arguments; for an action call it by its name");
        if (ActionNames().Contains(call.Action)) return runAction(call, folder);
        return (1, Instead.TryGetValue(call.Action, out var use)
            ? $"there is no tool {call.Action} in nst; use {use}"
            : $"there is no tool {call.Action} in nst; the tools are {string.Join(", ", ActionNames())}, {Bare}, {Look} and worker");
    }

    static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + $"\n... {text.Length - max} more characters left out";

    /// <summary>Runs an nst action as its own nst process in folder, the call's input on its standard input, under the trusted caps.</summary>
    public static (int Code, string Text) RunNst(ToolCall call, string folder)
    {
        var program = AgentPanes.NstProgram(call.Action == Bare ? [] : [call.Action, .. call.Args]);
        var info = new ProcessStartInfo(program[0], program.Skip(1))
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (OwnHand.ForChild() is { } role) info.Environment[OwnHand.RoleVariable] = role;
        using var p = Process.Start(info) ?? throw new InvalidOperationException("nst did not start");
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (call.Input is { } input) p.StandardInput.Write(input);
        p.StandardInput.Close();
        if (!p.WaitForExit(Settings.Positive("EngineToolTimeoutMs"))) { p.Kill(entireProcessTree: true); return (1, $"nst {call.Action} timed out"); }
        Task.WaitAll(o, e);
        return (p.ExitCode, (o.Result + e.Result).TrimEnd());
    }
}
