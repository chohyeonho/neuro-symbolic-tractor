using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The pull request actions, so the producer takes a purpose branch to a merged PR on its own and the owner's only part is
/// one tick before its draft opens: draft-request asks for that tick in his decision list, his tick opens the draft when settle or
/// settle-ticked drops the entry, review asks the reviewer program for a round and reads it back, findings answers each finding,
/// merge leaves the merge comment and merges, close closes, and pr-check runs the PR check.</summary>
/// <remarks>There is no action that opens a draft: the open option of a draft request, ticked in his list, is the only path. Every
/// program runs with its flags fixed here, filled only from the action's inputs, in the current folder, with no shell. gh runs as
/// the owner's account, except the reviewer program, which runs under the reviewer account's gh config.</remarks>
public static class PrActions
{
    const string Asking = "PR 초안 열기: ";
    const string OpenWords = "draft 열기";
    const string KeepWords = "열지 않기";

    /// <summary>The open option as draft-request writes it: the repository, the branch and, when given, the body file.</summary>
    static readonly Regex OpenOption = new(@"^draft 열기: (?<repo>[\w.-]+/[\w.-]+) (?<branch>\S+)(?: 본문 (?<body>.+))?$", RegexOptions.CultureInvariant);

    static string Base => Settings.Value("PrBase");
    static int Rounds => Settings.Positive("PrReviewRounds");
    static string Reviewer => Settings.Value("PrReviewer");

    [NstAction("draft-request", "ask the owner to open the draft PR of branch, already pushed to origin, into develop: puts one entry under 체크해야 진행되는 것 in his decision list with purpose, what the PR is for in one plain Korean sentence, and two options with keys, open (recommended) and not open; his tick of open is what opens the draft, when settle or settle-ticked drops the entry, and nothing else opens one; body, a file, is the PR body, else the purpose is", 3)]
    public static int DraftRequest(TextWriter output, string branch, string purpose, string body = "")
    {
        if (branch.Trim().Length == 0 || branch.StartsWith('-') || branch.Any(char.IsWhiteSpace)) { output.WriteLine($"nst: branch is \"{branch}\": give the pushed branch's name"); return 1; }
        if (!purpose.Any(c => c is >= '가' and <= '힣')) { output.WriteLine("nst: purpose holds no Korean: his decision list is read by him, so write what the PR is for in one plain Korean sentence; nothing was written"); return 1; }
        if (HashNumbers.Refusal("purpose", purpose) is { } bare) { output.WriteLine($"nst: {bare}; nothing was written"); return 1; }
        var bodyFile = body.Length == 0 ? "" : Path.GetFullPath(body);
        if (bodyFile.Length > 0 && !File.Exists(bodyFile)) { output.WriteLine($"nst: there is no body file {bodyFile}; nothing was written"); return 1; }
        var repo = Repo();
        var (code, heads) = Git(["ls-remote", "--heads", "origin", branch]);
        if (code != 0 || heads.Trim().Length == 0) { output.WriteLine($"nst: origin of {repo} has no branch {branch}, so his tick could not open its draft; push it first; nothing was written"); return 1; }
        var list = Recall.DecisionList();
        var entry = Decide.Ask(list, Asking + purpose, $"{OpenWords}: {repo} {branch}{(bodyFile.Length > 0 ? " 본문 " + bodyFile : "")}", [KeepWords],
            $"{repo}의 {branch}를 {Base}로 보내는 draft PR을 체크하시면 엽니다", DateTime.Now, "nst draft-request");
        output.WriteLine($"nst added to {list}:");
        foreach (var line in entry) output.WriteLine(line);
        return 0;
    }

    /// <summary>What his tick did when a ticked option of a waiting entry is a draft request's open option: the draft opened, or why
    /// not; null when no ticked option is one, so the entry is any other waiting decision.</summary>
    public static (bool Ok, string Said)? Opened(string title, IEnumerable<string> ticked)
    {
        var open = ticked.Select(t => OpenOption.Match(t.Trim())).FirstOrDefault(m => m.Success);
        if (open is null) return null;
        var (repo, branch, body) = (open.Groups["repo"].Value, open.Groups["branch"].Value, open.Groups["body"].Value.Trim());
        var purpose = title.StartsWith(Asking, StringComparison.Ordinal) ? title[Asking.Length..] : title;
        if (body.Length > 0 && !File.Exists(body)) return (false, $"its body file {body} is gone, so the draft of {branch} was not opened");
        try
        {
            var (code, said) = Gh(["pr", "create", "--repo", repo, "--base", Base, "--head", branch, "--draft", "--title", purpose,
                .. body.Length > 0 ? new[] { "--body-file", body } : ["--body", purpose]]);
            return code == 0 ? (true, $"nst opened the draft PR {said.Trim().Split('\n')[^1]} of {branch} into {Base} on his tick")
                : (false, $"gh could not open the draft of {branch}: {ChatWindow.Line(said)}");
        }
        catch (InvalidOperationException e) { return (false, $"gh could not open the draft of {branch}: {ChatWindow.Line(e.Message)}"); }
    }

    [NstAction("review", "ask the reviewer program for a review round of pull request pr of the current folder's repository and read it back: when the reviewer's last round read the PR's head, prints that round's findings with their comment ids and how each was answered; when a round is running, says so; else starts the next round on the head, at most three rounds per PR, after which a real fix goes through close and a new branch", 3)]
    public static int Review(TextWriter output, string pr)
    {
        if (!IsNumber(pr)) { output.WriteLine($"nst: pr is {pr}: give the pull request's number"); return 1; }
        var repo = Repo();
        var view = Settings.Json(Must(Gh(["pr", "view", pr, "--json", "headRefOid,headRefName,baseRefName,url"]), "read the PR")) as JsonObject
            ?? throw new InvalidOperationException("gh pr view printed no object");
        var head = Text(view["headRefOid"]);
        var reviews = Reviews(repo, pr);
        if (reviews.Count > 0 && Text(reviews[^1]["commit_id"]) == head)
        {
            PrintRound(output, repo, pr, reviews.Count, reviews[^1]);
            return 0;
        }
        if (Running(repo, pr) is { } running)
        {
            output.WriteLine($"review round {running.Round} of {Rounds} on {Text(view["url"])} is running since {running.Started} (process {running.Pid}); call review again once it has posted");
            return 0;
        }
        if (reviews.Count >= Rounds)
        {
            output.WriteLine($"{Text(view["url"])} has had its {Rounds} review rounds, the last on {Short(Text(reviews[^1]["commit_id"]))}; the head is now {Short(head)}. No round is started: answer the findings, then merge, or, for a real fix, close it and carry the fix on a new branch");
            return 0;
        }
        var round = reviews.Count + 1;
        var brief = Path.Combine(Ledgers(), $"{Slug(repo)}-{pr}-review-{round}.txt");
        File.WriteAllText(brief, Brief(repo, pr, Text(view["headRefName"]), Text(view["baseRefName"]), head, round), new UTF8Encoding(false));
        var pid = Launch(brief);
        var marker = new JsonObject { ["round"] = round, ["pid"] = pid, ["started"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), ["head"] = head };
        File.WriteAllText(RunningFile(repo, pr), marker.ToJsonString(), new UTF8Encoding(false));
        output.WriteLine($"nst started review round {round} of {Rounds} on {Text(view["url"])} at {Short(head)} (process {pid}, brief {brief}); call review again once it has posted");
        return 0;
    }

    [NstAction("findings", "answer one finding of a review of pull request pr of the current folder's repository: comment is the finding's comment id as review prints it, kind is fix, issue or unfair, reason why in a sentence; replies on the PR under the finding, files an issue for issue, and records it for the merge comment", 3)]
    public static int Findings(TextWriter output, string pr, string comment, string kind, string reason)
    {
        if (!IsNumber(pr) || !IsNumber(comment)) { output.WriteLine("nst: pr and comment are numbers: the PR's and the finding's comment id, as review prints them"); return 1; }
        if (kind is not ("fix" or "issue" or "unfair")) { output.WriteLine($"nst: kind is {kind}: give fix, issue or unfair"); return 1; }
        if (reason.Trim().Length == 0) { output.WriteLine("nst: give the reason"); return 1; }
        var repo = Repo();
        var found = Settings.Json(Must(Gh(["api", $"repos/{repo}/pulls/comments/{comment}"]), "read the finding")) as JsonObject
            ?? throw new InvalidOperationException("the finding is not an object");
        var where = "this PR";
        if (kind == "issue")
        {
            var title = reason.Trim().ReplaceLineEndings(" ");
            var issueBody = $"Found by the review of {Text(found["html_url"])} at {Text(found["path"])}:\n\n{Text(found["body"])}\n\nNot a merge blocker: {reason.Trim()}";
            where = Must(Gh(["issue", "create", "--repo", repo, "--title", title.Length > 120 ? title[..120] : title, "--body", issueBody]), "file the issue").Trim().Split('\n')[^1];
        }
        var reply = kind switch { "fix" => $"Fix: {reason.Trim()}", "issue" => $"Filed as {where}: {reason.Trim()}", _ => $"Not a defect: {reason.Trim()}" };
        Must(Gh(["api", "-X", "POST", $"repos/{repo}/pulls/{pr}/comments/{comment}/replies", "-f", "body=" + reply]), "reply on the PR");
        var ledger = Ledger(repo, pr);
        ledger[comment] = new JsonObject { ["kind"] = kind, ["reason"] = reason.Trim(), ["where"] = where, ["path"] = Text(found["path"]), ["line"] = Text(found["line"] ?? found["original_line"]) };
        File.WriteAllText(LedgerFile(repo, pr), ledger.ToJsonString(), new UTF8Encoding(false));
        output.WriteLine($"nst answered finding {comment} of PR {pr} as {kind}{(kind == "issue" ? " in " + where : "")} and recorded it for the merge comment");
        return 0;
    }

    [NstAction("merge", "merge pull request pr of the current folder's repository: first posts the merge comment as the owner's account, with the head, the head the last review read, where each finding went and next, the next step in a sentence; marks a draft ready, then merges it with a merge commit", 3)]
    public static int Merge(TextWriter output, string pr, string next)
    {
        if (!IsNumber(pr)) { output.WriteLine($"nst: pr is {pr}: give the pull request's number"); return 1; }
        var repo = Repo();
        var view = Settings.Json(Must(Gh(["pr", "view", pr, "--json", "headRefOid,isDraft,url"]), "read the PR")) as JsonObject
            ?? throw new InvalidOperationException("gh pr view printed no object");
        var reviews = Reviews(repo, pr);
        var ledger = Ledger(repo, pr);
        var note = new StringBuilder("Merge note\n\n");
        note.AppendLine($"- Head: {Text(view["headRefOid"])}");
        note.AppendLine(reviews.Count == 0 ? "- Reviewed head: no review round was run" : $"- Reviewed head: {Text(reviews[^1]["commit_id"])}, round {reviews.Count} of {Rounds}");
        var comments = reviews.SelectMany(r => Comments(repo, pr, Text(r["id"]))).ToList();
        note.AppendLine(comments.Count == 0 ? "- Findings: none" : "- Findings:");
        foreach (var c in comments)
        {
            var id = Text(c["id"]);
            var at = $"{Text(c["path"])}:{Text(c["line"] ?? c["original_line"])}";
            note.AppendLine(ledger[id] is JsonObject done
                ? $"  - {at}: {Text(done["kind"])}, {(Text(done["kind"]) == "issue" ? Text(done["where"]) + ", " : "")}{Text(done["reason"])}"
                : $"  - {at}: not answered");
        }
        note.AppendLine($"- Next: {next.Trim()}");
        Must(Gh(["pr", "comment", pr, "--body", note.ToString()]), "post the merge comment");
        if (view["isDraft"] is JsonValue draft && draft.GetValue<bool>()) Must(Gh(["pr", "ready", pr]), "mark the draft ready");
        var (code, said) = Gh(["pr", "merge", pr, "--merge"]);
        output.WriteLine(code == 0 ? $"nst posted the merge comment on {Text(view["url"])} and merged it" : $"nst posted the merge comment on {Text(view["url"])}, but gh did not merge it: {ChatWindow.Line(said)}");
        return code;
    }

    [NstAction("close", "close pull request pr of the current folder's repository with reason as its closing comment, as when a real fix is needed after its third review round and goes on a new branch; branch, as --delete-branch, also deletes the PR's branch on origin, as for a throwaway branch", 3)]
    public static int Close(TextWriter output, string pr, string reason, string branch = "")
    {
        if (!IsNumber(pr)) { output.WriteLine($"nst: pr is {pr}: give the pull request's number"); return 1; }
        if (reason.Trim().Length == 0) { output.WriteLine("nst: give the reason, which becomes the closing comment"); return 1; }
        if (branch.Length > 0 && branch != "--delete-branch") { output.WriteLine($"nst: branch is {branch}: give --delete-branch or leave it out"); return 1; }
        var (code, said) = Gh(["pr", "close", pr, "--comment", reason.Trim(), .. branch.Length > 0 ? new[] { "--delete-branch" } : []]);
        output.WriteLine(code == 0 ? $"nst closed PR {pr}{(branch.Length > 0 ? " and deleted its branch" : "")}" : $"gh did not close PR {pr}: {ChatWindow.Line(said)}");
        return code;
    }

    [NstAction("pr-check", "run the PR check on pull request pr of the current folder's repository and print what it found; judge, as --judge, adds the judged checks of the body's claims, the issues it touches and the stored principles", 3)]
    public static int PrCheck(TextWriter output, string pr, string judge = "")
    {
        if (!IsNumber(pr)) { output.WriteLine($"nst: pr is {pr}: give the pull request's number"); return 1; }
        if (judge.Length > 0 && judge != "--judge") { output.WriteLine($"nst: judge is {judge}: give --judge or leave it out"); return 1; }
        // nst's own check, so nst stands without skim: skim may call nst, never the reverse.
        return Nst.PrCheck.Run(["--repo", Environment.CurrentDirectory, "--pr", pr, .. judge.Length > 0 ? new[] { "--judge" } : []], output);
    }

    static void PrintRound(TextWriter output, string repo, string pr, int round, JsonObject review)
    {
        var ledger = Ledger(repo, pr);
        var comments = Comments(repo, pr, Text(review["id"]));
        output.WriteLine($"review round {round} of {Rounds} on PR {pr} read the head {Short(Text(review["commit_id"]))} and left {comments.Count} findings ({Text(review["state"])} by {Reviewer}):");
        var said = ChatWindow.Line(Text(review["body"]));
        if (said.Length > 0) output.WriteLine($"  review: {(said.Length > 300 ? said[..300] + "…" : said)}");
        foreach (var c in comments)
        {
            var id = Text(c["id"]);
            var body = ChatWindow.Line(Text(c["body"]));
            var answer = ledger[id] is JsonObject done ? $" [answered {Text(done["kind"])}]" : "";
            output.WriteLine($"- comment {id} {Text(c["path"])}:{Text(c["line"] ?? c["original_line"])}{answer}: {(body.Length > 400 ? body[..400] + "…" : body)}");
        }
        output.WriteLine("Answer each with findings <pr> <comment> fix|issue|unfair <reason>.");
    }

    /// <summary>The reviewer account's reviews of the PR, oldest first; each is one round.</summary>
    static List<JsonObject> Reviews(string repo, string pr) =>
        [.. (Settings.Json(Must(Gh(["api", $"repos/{repo}/pulls/{pr}/reviews?per_page=100"]), "read the reviews")) as JsonArray ?? [])
            .OfType<JsonObject>().Where(r => Text((r["user"] as JsonObject)?["login"]) == Reviewer)];

    static List<JsonObject> Comments(string repo, string pr, string review) =>
        [.. (Settings.Json(Must(Gh(["api", $"repos/{repo}/pulls/{pr}/reviews/{review}/comments?per_page=100"]), "read the findings")) as JsonArray ?? []).OfType<JsonObject>()];

    static string Brief(string repo, string pr, string branch, string baseBranch, string head, int round) =>
        $"""
        Review pull request {pr} of {repo} (branch {branch}, base {baseBranch}) at head {head}.

        1. Run git fetch origin, then read the pull request body and the full diff against origin/{baseBranch} at that head (git diff origin/{baseBranch}...{head}), and review only what this pull request adds over its base. Look for real defects: wrong behaviour, crashes, leaks, races, broken builds, tests that do not test what they claim, and body sentences the code does not make true.
        2. Post each finding as an inline review comment on the line it concerns, starting with a priority tag: P1 when the PR fails to do what its body says or breaks the build or tests, P2 for a real bug outside that, P3 for a minor one. Then give the concrete failure (inputs or state, then the wrong result). Leave out style preferences.
        3. Submit one review with the GitHub CLI under the reviewer account: GH_CONFIG_DIR is already set to it here, so first run gh api user --jq .login, and post nothing if it does not print {Reviewer}. Use event APPROVE whether or not you found something; the approval only marks that the review is done, and the findings carry the judgement.
        4. Do not push, commit or change any file.
        5. When the review is submitted, print one last line: REVIEW DONE <number of findings>
        6. This is review round {round} of {Rounds}.{(round > 1 ? " The earlier rounds' findings and the replies to them are on the pull request; raise one again only when its reply is wrong." : "")}
        """;

    /// <summary>Starts the reviewer program on brief in a window of its own, under the reviewer account's gh config, so it outlives
    /// this call, and returns its process id.</summary>
    /// <remarks>The program is found on PATH as Windows finds it, a .cmd included, and gets one argument, a sentence pointing at the
    /// brief, so no brief text passes through a command line.</remarks>
    static int Launch(string brief)
    {
        var program = Settings.Machine().TryGetValue("CodexProgram", out var mine) && mine.Count > 0 ? mine : Settings.Value("CodexProgram").Split('|');
        var exe = Find(program[0]) ?? throw new InvalidOperationException($"the reviewer program {program[0]} is not on PATH");
        var args = program.Skip(1).Append($"Read the review brief in the file {brief} and do exactly what it says.").Select(Quote);
        var config = Environment.ExpandEnvironmentVariables(Settings.Value("PrReviewerGhConfig"));
        if (!Directory.Exists(config)) throw new InvalidOperationException($"the reviewer account's gh config {config} is not there");
        var was = Environment.GetEnvironmentVariable("GH_CONFIG_DIR");
        Environment.SetEnvironmentVariable("GH_CONFIG_DIR", config);
        try
        {
            using var started = Process.Start(new ProcessStartInfo(exe, string.Join(' ', args)) { UseShellExecute = true, WorkingDirectory = Environment.CurrentDirectory, WindowStyle = ProcessWindowStyle.Minimized })
                ?? throw new InvalidOperationException($"{exe} did not start");
            return started.Id;
        }
        finally { Environment.SetEnvironmentVariable("GH_CONFIG_DIR", was); }
    }

    /// <summary>The full path of program as the command line finds it: a path as given, else the first PATH folder holding it with
    /// one of PATHEXT's endings.</summary>
    static string? Find(string program)
    {
        if (Path.IsPathRooted(program)) return File.Exists(program) ? program : null;
        var endings = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var ending in Path.HasExtension(program) ? [""] : endings)
                if (File.Exists(Path.Combine(folder.Trim('"'), program + ending))) return Path.Combine(folder.Trim('"'), program + ending);
        return null;
    }

    /// <summary>One argument as a Windows command line reads it back whole.</summary>
    static string Quote(string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => c is ' ' or '\t' or '"')) return arg;
        var text = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            text.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return text.Append('\\', slashes * 2).Append('"').ToString();
    }

    /// <summary>The review round nst started on the PR while its process still runs, or null.</summary>
    static (int Round, int Pid, string Started)? Running(string repo, string pr)
    {
        var file = RunningFile(repo, pr);
        if (!File.Exists(file) || Settings.Json(File.ReadAllText(file)) is not JsonObject marker) return null;
        var pid = marker["pid"]!.GetValue<int>();
        try { using var p = Process.GetProcessById(pid); if (p.HasExited) return null; }
        catch (ArgumentException) { return null; }
        return (marker["round"]!.GetValue<int>(), pid, Text(marker["started"]));
    }

    /// <summary>Where nst keeps its PR records, beside the machine file.</summary>
    static string Ledgers()
    {
        var folder = Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "prs");
        Directory.CreateDirectory(folder);
        return folder;
    }

    static string LedgerFile(string repo, string pr) => Path.Combine(Ledgers(), $"{Slug(repo)}-{pr}.json");
    static string RunningFile(string repo, string pr) => Path.Combine(Ledgers(), $"{Slug(repo)}-{pr}.review.json");

    /// <summary>How each finding of the PR was answered, by comment id.</summary>
    static JsonObject Ledger(string repo, string pr) =>
        File.Exists(LedgerFile(repo, pr)) && Settings.Json(File.ReadAllText(LedgerFile(repo, pr))) is JsonObject ledger ? ledger : [];

    static string Slug(string repo) => repo.Replace('/', '-');
    static string Short(string sha) => sha.Length > 7 ? sha[..7] : sha;
    static bool IsNumber(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);
    static string Text(JsonNode? node) => node is JsonValue v ? v.ToString() : "";

    /// <summary>The owner/name of the current folder's repository on GitHub.</summary>
    static string Repo() => Must(Gh(["repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner"]), "name the repository").Trim();

    static string Must((int Code, string Text) run, string doing) =>
        run.Code == 0 ? run.Text : throw new InvalidOperationException($"gh could not {doing}: {ChatWindow.Line(run.Text)}");

    /// <summary>Runs gh as the owner's account in the current folder: the reviewer's GH_CONFIG_DIR is taken away and no pager runs.</summary>
    static (int Code, string Text) Gh(IReadOnlyList<string> args)
    {
        var (code, o, e) = Proc.Run("gh", args, Environment.CurrentDirectory, Settings.Positive("EngineToolTimeoutMs"), new UTF8Encoding(false),
            new Dictionary<string, string?> { ["GH_CONFIG_DIR"] = null, ["GH_PAGER"] = "", ["NO_COLOR"] = "1" });
        return (code, code == 0 ? o.TrimEnd() : (o + e).TrimEnd());
    }

    static (int Code, string Text) Git(IReadOnlyList<string> args)
    {
        var (code, o, e) = Proc.Run("git", args, Environment.CurrentDirectory, Settings.Positive("EngineToolTimeoutMs"), new UTF8Encoding(false));
        return (code, code == 0 ? o.TrimEnd() : (o + e).TrimEnd());
    }
}
