using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Finds what a PR leaks or breaks before review, without judging its writing.</summary>
/// <remarks>Private DJ links in the body and comments, shell blocks that do not parse in Windows PowerShell 5.1,
/// CI past its time budget, commits after the first review round that fix none of its findings, and Blk tests
/// a changed test or deleted code leaves behind. Prints one finding per line and exits 1 if there are any.</remarks>
public static class PrCheck
{
    /// <summary>The GitHub account the first review round posts as, the PrReviewer setting the review action posts under too, so the two
    /// never name different accounts; reviews and comments by any other author never count as that round.</summary>
    static string CodexReviewer => Settings.Value("PrReviewer");

    /// <summary>The usage text printed when the arguments name neither PRs nor a head, base and body file.</summary>
    public const string Usage =
        "nst pr-check --repo <folder> --pr <number>[,<number>...]            (reads body, head, base branch and CI from GitHub)\n" +
        "nst pr-check --repo <folder> --head <ref> --base <ref> --body-file <file>   (without GitHub; skips the CI part)\n" +
        "  --judge   in Blk, asks Jev about each pair of tests where one holds every call and assertion of the other, and drops the pairs it judges to guard different behaviour (key: JEV_API_KEY or ~/.config/typesafe/api_key)\n" +
        "  For a trigri-official/Dojuck PR it lists each EditMode or PlayMode test the PR adds and prints the EditMode and PlayMode test counts at the merge base and at the head.";

    /// <summary>A fenced code block in markdown: its info word and its text.</summary>
    static readonly Regex Fence = new(@"^```([\w-]*)[^\n]*\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline);

    /// <summary>A table row naming PowerShell whose next cell is a code span, which a reader copies as a command.</summary>
    static readonly Regex PsRow = new(@"^\|[^|\n]*PowerShell[^|\n]*\|\s*`([^`\n]+)`", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>The fence info words whose blocks a reader may paste into a shell, the bare fence included.</summary>
    static readonly HashSet<string> ShellFences = ["sh", "bash", "shell", "console", "powershell", "pwsh", "ps1", "ps", ""];

    /// <summary>Runs pr-check on the PRs or the head the arguments name and writes every line, findings and usage alike, to o.</summary>
    /// <returns>0 with no finding, 1 with findings, 2 when the arguments or the head cannot be used.</returns>
    public static int Run(string[] args, TextWriter o)
    {
        string? Opt(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var repo = Opt("--repo") ?? Directory.GetCurrentDirectory();
        var prs = Opt("--pr");
        var judge = args.Contains("--judge");
        var findings = new List<string>();
        var notes = new List<string>();
        if (prs is not null)
        {
            Tool("git", repo, ["fetch", "-q", "origin"]);
            var views = new List<(string N, string Head, string Base, string Body, string Slug)>();
            foreach (var n in prs.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var (code, json) = Tool("gh", repo, ["pr", "view", n, "--json", "body,headRefOid,baseRefName,url"]);
                if (code != 0) { findings.Add($"#{n}: gh pr view failed"); continue; }
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                views.Add((n, r.GetProperty("headRefOid").GetString()!, "origin/" + r.GetProperty("baseRefName").GetString(), r.GetProperty("body").GetString() ?? "",
                    Regex.Match(r.GetProperty("url").GetString() ?? "", @"github\.com/([\w.-]+/[\w.-]+)/pull/").Groups[1].Value));
            }
            foreach (var v in views)
            {
                findings.AddRange(Check($"#{v.N}", repo, v.Head, v.Base, v.Body, online: true));
                findings.AddRange(PrivateComments($"#{v.N}", repo, v.N));
                AddDojuckTests($"#{v.N}", repo, v.Base, v.Head, notes);
                // Blk tests a changed test or deleted code leaves behind, against the same base branch the merge gate uses.
                findings.AddRange(Living.TestFindings($"#{v.N}", repo, v.Base, v.Head, v.Body, judge));
                // Once the first review round is in, only fixes of its findings go in.
                if (FirstCodexRound(repo, v.Slug, v.N) is { } round) findings.AddRange(AfterReview($"#{v.N}", repo, round.Commit, v.Head, round.Ids, v.Body, v.Base));
            }
        }
        else
        {
            var head = Opt("--head"); var baseRef = Opt("--base"); var bodyFile = Opt("--body-file");
            if (head is null || baseRef is null || bodyFile is null) { o.WriteLine(Usage); return 2; }
            var (c, full) = Tool("git", repo, ["rev-parse", head]);
            if (c != 0) { o.WriteLine($"cannot find {head}"); return 2; }
            var body = File.ReadAllText(bodyFile);
            findings.AddRange(Check("PR body", repo, full, baseRef, body, online: false));
            AddDojuckTests("PR body", repo, baseRef, full, notes);
            findings.AddRange(Living.TestFindings("PR body", repo, baseRef, full, body, judge));
        }
        foreach (var n in notes) o.WriteLine(n);
        foreach (var f in findings) o.WriteLine(f);
        o.WriteLine(findings.Count == 0 ? "pr-check: no mismatch found" : $"pr-check: {findings.Count} mismatches");
        return findings.Count == 0 ? 0 : 1;
    }

    /// <summary>Adds the notes of a Dojuck PR, the tests it adds and both folder totals, so the reader sees what the PR does to the tests.</summary>
    static void AddDojuckTests(string who, string repo, string baseRef, string head, List<string> notes)
    {
        if (DojuckTests.Read(repo, baseRef, head) is not { } r) return;
        notes.AddRange(r.Notes(who));
    }

    /// <summary>Private DJ links in the body, CI past its time budget, and shell blocks in changed markdown that do not parse.</summary>
    public static IEnumerable<string> Check(string who, string repo, string head, string baseRef, string body, bool online)
    {
        // Whether CI on the head stayed within the time budget.
        if (online)
        {
            var (rc, runs) = Tool("gh", repo, ["run", "list", "--commit", head, "--json", "name,status,startedAt,updatedAt"]);
            if (rc == 0)
                foreach (var r in JsonDocument.Parse(runs).RootElement.EnumerateArray())
                {
                    if (r.GetProperty("status").GetString() != "completed") continue;
                    var took = r.GetProperty("updatedAt").GetDateTime() - r.GetProperty("startedAt").GetDateTime();
                    if (took > CiBudget)
                        yield return $"{who}: CI '{r.GetProperty("name").GetString()}' took {took.TotalSeconds:0}s. Past the {CiBudget.TotalSeconds:0}s budget, cut another step before adding one";
                }
        }

        // A body outside DJ must not link to private DJ documents; Run checks the comments when PRs are named.
        if (PrivateDocs.Slug(repo, PrGuard.Git) is { } slug)
            foreach (var (line, hit) in PrivateDocs.Hits(body, slug))
                yield return $"{who}: body line {line} ('{hit}'). {PrivateDocs.Why(slug)}";

        // Shell blocks in the markdown the PR changed, fed to the Windows PowerShell 5.1 parser.
        var (dc, names) = Tool("git", repo, ["diff", "--name-only", "--diff-filter=AM", $"{baseRef}...{head}", "--", "*.md"]);
        if (dc != 0) { yield return $"{who}: could not read the changed files of {baseRef}...{head[..7]}"; yield break; }
        var blocks = new List<(string Where, string Code)>();
        foreach (var name in names.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var (sc, text) = Tool("git", repo, ["show", $"{head}:{name}"]);
            if (sc != 0) continue;
            text = text.Replace("\r\n", "\n");
            foreach (Match f in Fence.Matches(text))
                if (ShellFences.Contains(f.Groups[1].Value.ToLowerInvariant()))
                    blocks.Add(($"{name}:{LineOf(text, f.Index)}", f.Groups[2].Value));
            foreach (Match r in PsRow.Matches(text))
                blocks.Add(($"{name}:{LineOf(text, r.Index)}", r.Groups[1].Value.Replace(@"\|", "|")));
        }
        foreach (var e in PowerShellErrors(blocks)) yield return $"{who}: {e}";
    }

    /// <summary>Private DJ links in the PR's issue comments, line review comments and review bodies; a repository inside DJ is skipped.</summary>
    static IEnumerable<string> PrivateComments(string who, string repo, string n)
    {
        if (PrivateDocs.Slug(repo, PrGuard.Git) is not { } slug) yield break;
        foreach (var (kind, path) in new[] { ("conversation comment", $"repos/{{owner}}/{{repo}}/issues/{n}/comments"), ("line review comment", $"repos/{{owner}}/{{repo}}/pulls/{n}/comments"), ("review body", $"repos/{{owner}}/{{repo}}/pulls/{n}/reviews") })
        {
            var (c, json) = Tool("gh", repo, ["api", "--paginate", path + "?per_page=100", "--jq", ".[] | [.html_url, (.body // \"\")] | @json"]);
            if (c != 0) { yield return $"{who}: could not read {kind}s"; continue; }
            foreach (var row in json.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                using var doc = JsonDocument.Parse(row);
                var url = doc.RootElement[0].GetString() ?? "";
                foreach (var (line, hit) in PrivateDocs.Hits(doc.RootElement[1].GetString() ?? "", slug))
                    yield return $"{who}: {kind} {url} line {line} ('{hit}'). {PrivateDocs.Why(slug)}";
            }
        }
    }

    /// <summary>The longest a completed CI run on the head may take.</summary>
    /// <remarks>CI is limited by time and overlap, not count. 3 min is the middle of 1 min (any addition trips it)
    /// and XP's 10-minute build (Kent Beck); durations grow by multiplication, so the geometric middle is used.</remarks>
    static readonly TimeSpan CiBudget = TimeSpan.FromMinutes(3);

    /// <summary>Feeds each block to the Windows PowerShell 5.1 parser and reports the first error of any block that fails, so a pasted command does not break.</summary>
    static IEnumerable<string> PowerShellErrors(List<(string Where, string Code)> blocks)
    {
        if (blocks.Count == 0 || !OperatingSystem.IsWindows()) yield break;
        var dir = Directory.CreateTempSubdirectory("nst-pr-check-");
        try
        {
            for (var i = 0; i < blocks.Count; i++)
                File.WriteAllText(Path.Combine(dir.FullName, $"{i}.ps1"), blocks[i].Code, new UTF8Encoding(true));
            // Words after -Command are appended to the command, not passed as $args, so the folder is quoted in the text.
            var script =
                "$ErrorActionPreference='Stop'; Get-ChildItem -LiteralPath '" + dir.FullName.Replace("'", "''") + "' -Filter *.ps1 | ForEach-Object { " +
                "$t=$null; $e=$null; [void][System.Management.Automation.Language.Parser]::ParseFile($_.FullName,[ref]$t,[ref]$e); " +
                "if ($e.Count -gt 0) { $_.BaseName + \"`t\" + $e[0].Extent.StartLineNumber + \"`t\" + $e[0].Message } }";
            var (code, output) = Tool("powershell.exe", dir.FullName, ["-NoProfile", "-NonInteractive", "-Command", script]);
            if (code != 0) { yield return "could not run the PowerShell 5.1 parser"; yield break; }
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = line.TrimEnd('\r').Split('\t', 3);
                if (p.Length == 3 && int.TryParse(p[0], out var i) && i < blocks.Count)
                    yield return $"{blocks[i].Where} block line {p[1]} does not parse in Windows PowerShell 5.1: {p[2]}";
            }
        }
        finally { dir.Delete(true); }
    }

    /// <summary>A conventional-commit fix subject, such as fix: or fix(scope)!:.</summary>
    static readonly Regex FixSubject = new(@"^fix(?:\([^)]*\))?!?:", RegexOptions.IgnoreCase);

    /// <summary>A body line 'after review sha: why' that lets that commit pass, with a reason of at least ten characters.</summary>
    static readonly Regex AfterReviewLine = new(@"^[\s>*_-]*after review\s+(?<sha>[0-9a-f]{7,40})\s*:[ \t]*\S.{9,}$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>Lists commits after the first review round that fix none of its findings, so a reviewed PR takes only fixes.</summary>
    /// <remarks>A fix has a 'fix:' subject and names a finding by comment id or discussion_r link.
    /// A body line 'after review sha: why' lets a commit pass.
    /// A commit whose patch-id matches one the reviewed head held was reviewed, even when a rebase gave it a new sha, and a commit of the PR's base is never this PR's.</remarks>
    public static IEnumerable<string> AfterReview(string who, string repo, string reviewed, string head, IReadOnlyCollection<string> findingIds, string body, string? baseRef = null)
    {
        // A rebased stack leaves the reviewed head out of the history; GitHub still serves it by sha.
        if (Tool("git", repo, ["cat-file", "-e", reviewed + "^{commit}"]).Code != 0) Tool("git", repo, ["fetch", "-q", "origin", reviewed]);
        string[] outside = baseRef is null ? [] : ["^" + baseRef];
        var (rc, list) = Tool("git", repo, ["rev-list", "--no-merges", "--reverse", head, "^" + reviewed, .. outside]);
        if (rc != 0) { yield return $"{who}: could not list the commits after the first Codex review ({reviewed[..Math.Min(7, reviewed.Length)]})"; yield break; }
        var seen = PatchIds(repo, [reviewed, .. outside]).Values.ToHashSet();
        var mine = PatchIds(repo, [head, "^" + reviewed, .. outside]);
        var excused = AfterReviewLine.Matches(body.Replace("\r\n", "\n")).Select(m => m.Groups["sha"].Value.ToLowerInvariant()).ToList();
        foreach (var sha in list.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()))
        {
            if (mine.TryGetValue(sha, out var patch) && seen.Contains(patch)) continue;
            var message = Tool("git", repo, ["log", "-1", "--format=%B", sha]).Out;
            var subject = message.Split('\n')[0];
            var named = Regex.IsMatch(message, @"discussion_r\d+") || findingIds.Any(id => Regex.IsMatch(message, $@"(?<!\d){Regex.Escape(id)}(?!\d)"));
            if ((FixSubject.IsMatch(subject) && named) || excused.Any(e => sha.StartsWith(e, StringComparison.Ordinal))) continue;
            yield return $"{who}: commit {sha[..7]} '{subject}' came after the first Codex review ({reviewed[..7]}) and fixes none of its findings. "
                       + $"Only fixes go in now: a 'fix:' subject naming the finding's comment, or 'after review {sha[..7]}: <why it had to go in>' in the body";
        }
    }

    /// <summary>The stable patch-id of each non-merge commit the revisions select, by commit sha; a commit with no diff has none.</summary>
    static Dictionary<string, string> PatchIds(string repo, string[] revisions)
    {
        var (code, patches) = Tool("git", repo, ["log", "-p", "--no-merges", "--no-color", "--no-ext-diff", "--format=commit %H", .. revisions]);
        var ids = new Dictionary<string, string>();
        if (code != 0 || patches.Length == 0) return ids;
        var (_, output) = Tool("git", repo, ["patch-id", "--stable"], patches + "\n");
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            if (line.Trim().Split(' ') is [var patch, var commit]) ids[commit] = patch;
        return ids;
    }

    /// <summary>Reads the commit the first review round reviewed, and its finding ids, from the PR's review comments and reviews.</summary>
    static (string Commit, List<string> Ids)? FirstCodexRound(string repo, string slug, string n)
    {
        var (cc, cs) = Tool("gh", repo, ["api", "--paginate", $"repos/{slug}/pulls/{n}/comments",
            "--jq", ".[] | select(.in_reply_to_id == null and .pull_request_review_id != null) | [.id, .pull_request_review_id, (.user.login // \"\")] | @tsv"]);
        var (rc, rs) = Tool("gh", repo, ["api", "--paginate", $"repos/{slug}/pulls/{n}/reviews", "--jq", ".[] | [.id, (.user.login // \"\"), .state, .commit_id] | @tsv"]);
        if (cc != 0 || rc != 0) return null;
        return PickFirstCodexRound(
            rs.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim().Split('\t')).Where(p => p.Length == 4).Select(p => (p[0], p[1], p[2], p[3])),
            cs.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim().Split('\t')).Where(p => p.Length == 3).Select(p => (p[0], p[1], p[2])));
    }

    /// <summary>The first review by CodexReviewer and its finding ids; other authors never count.</summary>
    public static (string Commit, List<string> Ids)? PickFirstCodexRound(IEnumerable<(string Id, string Login, string State, string Commit)> reviews, IEnumerable<(string Id, string ReviewId, string Login)> comments)
    {
        static bool Codex(string login) => string.Equals(login, CodexReviewer, StringComparison.OrdinalIgnoreCase);
        // A round has line comments, or approves, or asks for changes.
        var mine = comments.Where(c => Codex(c.Login)).ToList();
        var owners = mine.Select(c => c.ReviewId).ToHashSet();
        var rounds = reviews.Where(r => Codex(r.Login) && (owners.Contains(r.Id) || r.State is "APPROVED" or "CHANGES_REQUESTED")).OrderBy(r => long.Parse(r.Id)).ToList();
        return rounds.Count == 0 ? null : (rounds[0].Commit, mine.Select(c => c.Id).ToList());
    }

    /// <summary>The 1-based line of text that holds index, for naming where a block starts.</summary>
    static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    /// <summary>gh's environment for pr-check: the owner's own gh config, no pager and no color, so gh reads as the owner and prints plain text.</summary>
    static readonly IReadOnlyDictionary<string, string?> GhAsOwner = new Dictionary<string, string?> { ["GH_CONFIG_DIR"] = null, ["GH_PAGER"] = "", ["NO_COLOR"] = "1" };

    /// <summary>Runs exe with args in cwd, feeding input to its standard input when given, and returns its exit code and its trimmed standard output.</summary>
    /// <remarks>git runs with core.quotePath=false so paths with Korean folder names come out as written; gh runs as the owner.
    /// A program that cannot start or outlasts EngineToolTimeoutMs is an InvalidOperationException.</remarks>
    internal static (int Code, string Out) Tool(string exe, string cwd, string[] args, string? input = null)
    {
        string[] full = exe == "git" ? ["-c", "core.quotePath=false", .. args] : args;
        var (code, output, _) = Proc.Run(exe, full, cwd, timeoutMs: Settings.Positive("EngineToolTimeoutMs"), encoding: new UTF8Encoding(false),
            env: exe == "gh" ? GhAsOwner : null, input: input);
        return (code, output.Trim());
    }
}
