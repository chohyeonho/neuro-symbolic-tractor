using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The pull request actions, so the producer takes a purpose branch to a merged PR on its own and the owner's only part is
/// one tick before its draft opens: draft-request asks for that tick in his decision list, his tick opens the draft when settle or
/// settle-ticked drops the entry, review asks the reviewer program for a round and reads it back, findings answers each finding,
/// merge leaves the merge comment and merges, close closes, pr-reopen reopens a closed one, and pr-check runs the PR check.</summary>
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

    /// <summary>The sections a PR body holds, as the explanation template lays them, each with its hint in an HTML comment.</summary>
    static readonly string[] Sections = ["## 무엇을", "## 왜", "## 확인"];

    /// <summary>The body template draft-request writes when the body file is missing: the explanation template, its top line of
    /// what he opens now and what he then sees, then the three sections, each with its hint.</summary>
    public static string Template => DocumentForm.Explanation;

    /// <summary>An HTML comment, which GitHub does not show, or a %% hidden line, so a hint left in a section fills nothing.</summary>
    static readonly Regex Comment = new(@"<!--[\s\S]*?-->|%%[^\n]*?%%", RegexOptions.CultureInvariant);

    /// <summary>The longest PR title draft-request takes, in characters.</summary>
    const int TitleMost = 50;

    /// <summary>Why title cannot stand as a PR title, in one line; null when it is a short Korean noun phrase.</summary>
    public static string? TitleRefusal(string title)
    {
        if (title.Contains('\n') || title.Contains('\r')) return "title holds a line break: give one short line";
        var t = title.Trim();
        if (t.Length == 0) return "title is empty: give the PR title, a short noun phrase";
        if (t.EndsWith('.') || t.EndsWith('。')) return $"title \"{t}\" ends in a period: a PR title is a short noun phrase, not a sentence";
        if (!t.Any(c => c is >= '가' and <= '힣')) return $"title \"{t}\" holds no Korean: his decision list is read by him, so write the title in plain Korean";
        if (t.Length > TitleMost) return $"title \"{t}\" is {t.Length} characters, over {TitleMost}: make it a short noun phrase";
        return null;
    }

    /// <summary>Why the body text cannot go out as a PR body, in one line; null when each section has a line of its own words under
    /// it and no bare #number stands outside a comment.</summary>
    /// <param name="opening">Whether a missing top line refuses; false before the stranger's read, which writes one.</param>
    public static string? BodyRefusal(string text, bool opening = true)
    {
        var lines = Comment.Replace(text.Replace("\r\n", "\n"), "").Split('\n');
        // The top is what he reads first: what he opens now and what he then sees, above the first section, a # title not counted.
        var top = lines.TakeWhile(l => l.Trim() != Sections[0]);
        if (opening && !top.Any(l => l.Trim().TrimStart('>').Trim().Length > 0 && !l.TrimStart().StartsWith('#'))) return $"the body's top, above {Sections[0]}, has no line saying what he opens now and what he then sees";
        foreach (var heading in Sections)
        {
            var at = Array.FindIndex(lines, l => l.Trim() == heading);
            if (at < 0) return $"the body has no {heading} section";
            var under = lines.Skip(at + 1).TakeWhile(l => !l.TrimStart().StartsWith("## ", StringComparison.Ordinal));
            if (!under.Any(l => l.Trim().Length > 0)) return $"the {heading} section is empty";
        }
        return HashNumbers.Refusal("the body", string.Join('\n', lines));
    }

    /// <summary>The machine file's key for the folder each repository's PR bodies are written in, a list of repository=folder
    /// lines, the repository by its name or owner/name, as before-2026-jam=C:/Users/me/Documents/GitHub/DJ/.wiki/before 2026 jam/output/explanations.</summary>
    public const string BodyFoldersKey = "PrBodyFolders";

    /// <summary>The folder a repository's PR bodies are read from, since he reads them there, null when none is known: the machine
    /// file's PrBodyFolders line for repo, by owner/name or by name, else output/explanations of the one wiki folder under Home's
    /// .wiki whose name is the repository's name with each - and _ as a space, letters of either case, as before-2026-jam's is
    /// .wiki/before 2026 jam, else output/explanations of the one folder right under Home's .wiki whose _index.md names the
    /// repository by a repo: line of its front matter, as .wiki/게임잼 does with repo: before-2026-jam.</summary>
    public static string? ReadingPlace(string home, string? repo, IReadOnlyDictionary<string, IReadOnlyList<string>> machine) => ReadingPlace(home, repo, machine, out _);

    /// <summary>ReadingPlace, with ambiguous set to the one line that refuses when more than one wiki folder's _index.md names the
    /// repository by its repo: line, the place then null.</summary>
    public static string? ReadingPlace(string home, string? repo, IReadOnlyDictionary<string, IReadOnlyList<string>> machine, out string? ambiguous)
    {
        ambiguous = null;
        if (repo is not { Length: > 0 }) return null;
        var name = repo[(repo.LastIndexOf('/') + 1)..];
        if (machine.TryGetValue(BodyFoldersKey, out var lines))
            foreach (var line in lines)
            {
                var at = line.IndexOf('=');
                if (at <= 0) continue;
                var key = line[..at].Trim();
                if ((key.Equals(repo, StringComparison.OrdinalIgnoreCase) || key.Equals(name, StringComparison.OrdinalIgnoreCase)) && line[(at + 1)..].Trim() is { Length: > 0 } folder)
                    return Settings.Full(folder);
            }
        var wiki = Path.Combine(home, ".wiki");
        if (!Directory.Exists(wiki)) return null;
        var found = Directory.GetDirectories(wiki).Where(d => WikiName(Path.GetFileName(d)) == WikiName(name)).ToList();
        if (found.Count == 1) return Path.Combine(found[0], "output", "explanations");
        // A wiki folder named as people call it, such as 게임잼, names its repository in its _index.md instead.
        var named = Directory.GetDirectories(wiki).Where(d => IndexRepos(Path.Combine(d, IndexFile)).Any(r => r.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
        if (named.Count > 1)
        {
            ambiguous = $"more than one wiki folder under {wiki} names {name} by a repo: line in its {IndexFile}: {string.Join(", ", named.Select(Path.GetFileName))}; leave the line in one of them, or add a line {name}=<folder> to {BodyFoldersKey} in the machine file";
            return null;
        }
        return named.Count == 1 ? Path.Combine(named[0], "output", "explanations") : null;
    }

    /// <summary>The file in a wiki folder whose front matter may name the folder's repository by a repo: line.</summary>
    public const string IndexFile = "_index.md";

    /// <summary>The repository names the repo: lines of file's front matter, the lines between its first two --- lines, give, each by
    /// its name alone when written as owner/name and with any quotes around it taken off; none when the file or its front matter is missing.</summary>
    static IEnumerable<string> IndexRepos(string file) => FrontMatter(file, "repo").Select(v => v[(v.LastIndexOf('/') + 1)..]);

    /// <summary>The values the key: lines of file's front matter, the lines between its first two --- lines, give, each with any
    /// quotes around it taken off and the empty ones left out; none when the file or its front matter is missing, so a key: line in
    /// the page's own text below it counts for nothing.</summary>
    static IEnumerable<string> FrontMatter(string file, string key)
    {
        if (!File.Exists(file)) yield break;
        var lines = File.ReadAllLines(file);
        if (lines.Length == 0 || lines[0].Trim().TrimStart('\uFEFF') != "---") yield break;
        foreach (var line in lines.Skip(1))
        {
            if (line.Trim() == "---") yield break;
            var at = line.IndexOf(':');
            if (at <= 0 || !line[..at].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            var value = line[(at + 1)..].Trim().Trim('"', '\'').Trim();
            if (value.Length > 0) yield return value;
        }
    }

    /// <summary>The front matter key of a wiki folder's _index.md that says how its repository's PRs open.</summary>
    public const string PrKey = "pr";

    /// <summary>The pr: value that has a repository's draft-request open its PR at once, ready, with no tick of his first.</summary>
    public const string OpenNowValue = "open-now";

    /// <summary>Whether repo's PRs open at once: the one folder right under Home's .wiki whose _index.md names repo by a repo: line
    /// of its front matter, as ReadingPlace finds it, has a line pr: open-now in that front matter too, as he asked for the game jam's
    /// repository (2026-12-18 21:32 "걍 pr 올리고 디벨롭에 합치라고"); false when no such folder or more than one, or the line is missing
    /// or stands outside the front matter.</summary>
    public static bool OpensNow(string home, string? repo)
    {
        if (repo is not { Length: > 0 }) return false;
        var name = repo[(repo.LastIndexOf('/') + 1)..];
        var wiki = Path.Combine(home, ".wiki");
        if (!Directory.Exists(wiki)) return false;
        var named = Directory.GetDirectories(wiki).Select(d => Path.Combine(d, IndexFile))
            .Where(f => IndexRepos(f).Any(r => r.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
        return named.Count == 1 && FrontMatter(named[0], PrKey).Any(v => v.Equals(OpenNowValue, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A name as the wiki's folder names are compared: each - and _ a space, in lower case.</summary>
    static string WikiName(string name) => name.Replace('-', ' ').Replace('_', ' ').Trim().ToLowerInvariant();

    /// <summary>Whether file lies in a tmp folder, Home's or any other, a place the work writes and throws away, so he never reads
    /// a PR body there: under Home's tmp, or with a folder named tmp, of either case, anywhere on its path.</summary>
    public static bool InTmp(string file, string home)
    {
        var full = Path.GetFullPath(file);
        var tmp = Path.GetFullPath(Path.Combine(home, "tmp")).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (full.StartsWith(tmp, StringComparison.OrdinalIgnoreCase)) return true;
        var folders = Path.GetDirectoryName(full)?.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries) ?? [];
        return folders.Any(f => f.Equals("tmp", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What draft-request does with its body file before it reads the repository: null when the body stands to go out, else
    /// the one line it refused with. A body in a tmp folder is refused, nothing written, with the same name in the repository's
    /// reading place offered, or the machine file's key to fill when none is known; a missing one gets the template and is refused;
    /// a body left unfilled is refused.</summary>
    public static string? BodyGate(string bodyFile, string home, string? repo, IReadOnlyDictionary<string, IReadOnlyList<string>> machine)
    {
        if (InTmp(bodyFile, home))
        {
            var place = ReadingPlace(home, repo, machine, out var ambiguous);
            var name = repo is { Length: > 0 } r ? r[(r.LastIndexOf('/') + 1)..] : "<repository>";
            if (ambiguous is not null) return $"nst: the body {bodyFile} is in a tmp folder, which the work throws away, while the owner reads PR bodies, and {ambiguous}, then call draft-request again with a body there; nothing was written";
            return place is not null
                ? $"nst: the body {bodyFile} is in a tmp folder, which the work throws away, while the owner reads PR bodies; write it in {name}'s reading place, as {Path.Combine(place, Path.GetFileName(bodyFile))}, then call draft-request again; nothing was written"
                : $"nst: the body {bodyFile} is in a tmp folder, which the work throws away, while the owner reads PR bodies, and no reading place of {name} is known: add a line {name}=<folder> to {BodyFoldersKey} in the machine file, or make its wiki folder under {Path.Combine(home, ".wiki")}, or put a line repo: {name} in the front matter of the {IndexFile} of its wiki folder there, then call draft-request again with a body there; nothing was written";
        }
        if (!File.Exists(bodyFile))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(bodyFile)!);
            File.WriteAllText(bodyFile, Template, new UTF8Encoding(false));
            return $"nst: there was no body file, so nst wrote the template to {bodyFile}: fill its top line, what he opens now and what he then sees, and each section, ## 무엇을, ## 왜 and ## 확인, under its comment, then call draft-request again; nothing was written to the list";
        }
        // An explanation body's missing top line is left to the stranger's read, which BodyRead runs next and then checks in full.
        if (BodyRefusal(File.ReadAllText(bodyFile), opening: !DocumentForm.IsExplanation(bodyFile)) is { } badBody) return $"nst: {badBody} in {bodyFile}: fill its top line and each section, ## 무엇을, ## 왜 and ## 확인, with lines of your own under its comment, then call again; nothing was written";
        return null;
    }

    /// <summary>The stranger's read of a body that stands to go out: a body under an output/explanations folder is rewritten in
    /// place once per version of its text by read, the lines of what it did written to output, and the body is then checked again;
    /// null when it still stands, else the one line it is refused with. Any other body gets no read.</summary>
    public static string? BodyRead(TextWriter output, string bodyFile, StrangerRead.Reader read, string marks)
    {
        if (!DocumentForm.IsExplanation(bodyFile)) return null;
        var said = StrangerRead.Before(bodyFile, report: false, read, marks, out var failed);
        foreach (var line in said) output.WriteLine(line);
        var left = File.ReadAllText(bodyFile);
        // A missing top line refuses only when the read ran: a body whose read failed goes out with it, said in one line.
        if (failed && BodyRefusal(left, opening: false) is null && BodyRefusal(left) is { } held)
        {
            output.WriteLine($"nst: the stranger's read did not run to its end, so {bodyFile} goes out with what the read would have fixed still in it: {held}");
            return null;
        }
        return BodyRefusal(left) is { } broke
            ? $"nst: after the stranger's read, {broke} in {bodyFile}: fill its top line and each section, ## 무엇을, ## 왜 and ## 확인, then call again; nothing was written"
            : null;
    }

    [NstAction("draft-request", "ask the owner to open the draft PR of branch, already pushed to origin, into develop: puts one entry, PR 초안 열기: and the title, under 체크해야 진행되는 것 in his decision list, with two options with keys, open (recommended) and not open; his tick of open is what opens the draft, when settle or settle-ticked drops the entry, and nothing else opens one, except that from a tool repository's current folder (one machine.json's ToolRepositories lists by its main checkout) the draft opens at once and is recorded inner, with no entry for him, and that from a repository whose wiki folder's _index.md, the one whose front matter names it by a repo: line, holds a line pr: open-now in that front matter too, the PR opens at once, ready, with no tick of his and no entry for him, recorded inner with the PR's link and the body's, and the last line printed names the PR's number and address: title is the PR title, a short Korean noun phrase of at most 50 characters on one line with no period at its end; body is the PR body file's full path, refused in one line, nothing written, when it lies in a tmp folder, under Home's tmp or with a folder named tmp anywhere on its path, since the owner reads it, naming the same file in the repository's reading place, the machine file's PrBodyFolders line for it (repository=folder), else output/explanations of its wiki folder under Home's .wiki, its name with each - and _ as a space, else of the one folder there whose _index.md front matter has a line repo: and its name, more than one such folder refused by name; when it is missing, nst writes it as the explanation template, a top line of what he opens now and what he then sees, then three sections, ## 무엇을 (what changed, as he sees or uses it), ## 왜 (why, the purpose) and ## 확인 (what he opens now and what he sees, work not done yet as one last line), each with a comment saying what to write, code names, commits and branches only in its %% hidden line, and refuses, so fill it and call again; a body with a section empty or left as the comment, or with a bare #number, is refused, and so is one with no top line unless it lies under an output/explanations folder; a body under an output/explanations folder is then rewritten in place once per version of its text by the stranger's read, as tell's report is, which writes a missing top line, and checked again in full, one whose read failed and that only lacks its top line going out still with a line saying so; the entry names the body by an Obsidian wiki link, [[its path from the vault, no .md|PR 본문]], when it lies in the list's vault (the nearest folder above the list holding .obsidian, else the .wiki holding it) and its path holds none of | [ ] # ^, else by a file link as before, and settle reads either back to the file" + Decide.OtherList, 3)]
    public static int DraftRequest(TextWriter output, string branch, string title, string body, string list = "")
    {
        if (branch.Trim().Length == 0 || branch.StartsWith('-') || branch.Any(char.IsWhiteSpace)) { output.WriteLine($"nst: branch is \"{branch}\": give the pushed branch's name"); return 1; }
        if (TitleRefusal(title) is { } badTitle) { output.WriteLine($"nst: {badTitle}; nothing was written"); return 1; }
        title = title.Trim();
        if (body.Trim().Length == 0 || !Path.IsPathFullyQualified(body)) { output.WriteLine($"nst: body is \"{body}\": give the PR body file's full path; nothing was written"); return 1; }
        var bodyFile = Path.GetFullPath(body);
        var machine = Settings.Machine();
        var home = AgentPanes.Home(machine, Environment.CurrentDirectory);
        // The body is his to read, so it is refused in a tmp folder before any template is written there.
        if ((BodyGate(bodyFile, home, Living.Slug(Environment.CurrentDirectory, (dir, args) => Nst.PrCheck.Tool("git", dir, args)), machine)
            ?? BodyRead(output, bodyFile, StrangerRead.Engine(machine, home), StrangerRead.MarksFile())) is { } refused)
        {
            output.WriteLine(refused);
            return 1;
        }
        var repo = Repo();
        // The PRs and issues the title names become links first, so a #number it names opens as one instead of being refused as a tag.
        var linked = Linked(repo, title);
        if (HashNumbers.Refusal("title", linked) is { } bare) { output.WriteLine($"nst: {bare}; nothing was written"); return 1; }
        var (code, heads) = Git(["ls-remote", "--heads", "origin", branch]);
        if (code != 0 || heads.Trim().Length == 0) { output.WriteLine($"nst: origin of {repo} has no branch {branch}, so his tick could not open its draft; push it first; nothing was written"); return 1; }
        list = Decide.List(list);
        if (Decide.ToolRepository(Environment.CurrentDirectory))
        {
            var openOption = $"{OpenWords}: {repo} {branch} 본문 {bodyFile}";
            // A tool repository's work is carried out by recommendation: the draft opens now, by the same path his tick of open takes.
            var tried = Opened(Asking + linked, [openOption], list);
            if (tried is not { Ok: true } opened)
            {
                output.WriteLine($"nst: this folder is a tool repository's, so the draft was to open at once, but {(tried is { } o ? o.Said : "its open option could not be read")}; nothing was written");
                return 1;
            }
            output.WriteLine(opened.Said.Replace(" on his tick", ", since this folder is a tool repository's and its work is carried out by recommendation"));
            try
            {
                var inner = Decide.Keep([new Decide.Decision(Asking + linked, openOption, [KeepWords], $"{repo}의 {branch}를 {Base}로 보내는 draft PR을 도구 저장소의 일이라 추천대로 바로 열었습니다")],
                    DateTime.Now, Decide.WorkingDocument(), list, tool: true)[0];
                output.WriteLine(inner.Said());
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { output.WriteLine("nst: the draft opened, but it could not be recorded inner: " + ChatWindow.Line(e.Message)); return 1; }
            return 0;
        }
        return Requested(output, list, home, repo, branch, title, linked, bodyFile, DateTime.Now, OpenReady, Decide.WorkingDocument());
    }

    /// <summary>The title of the inner record a PR opened at once gets, before the PR title.</summary>
    static string Merging => $"{Base}에 합치는 PR: ";

    /// <summary>The option taken for a PR opened at once, and the one not taken.</summary>
    static string MergeWords => $"열어서 {Base}에 합친다";
    const string CloseWords = "합치지 않는다(닫는다)";

    /// <summary>What draft-request does once its branch stands on origin, outside a tool repository's folder: when repo's wiki
    /// _index.md says pr: open-now (OpensNow), open opens the PR at once and nothing goes into list, since merging a PR is no
    /// judgement of his: the record, 열어서 develop에 합친다 (taken) and 합치지 않는다(닫는다), each with the PR's link and the body's, is
    /// kept inner by Decide.Keep, in decisions-internal.md and under ## 속 사정 결정 of document when given, as a tool repository's
    /// is, and the last line printed names the PR's number and address; else the entry PR 초안 열기: under 체크해야 진행되는 것 waits on
    /// his tick, as before.</summary>
    /// <param name="open">Opens the PR of branch in repo with title and the body file, ready, and says its address, or why not.</param>
    /// <param name="document">The result document of the order worked in the folder, null when none.</param>
    public static int Requested(TextWriter output, string list, string home, string repo, string branch, string title, string linked, string bodyFile, DateTime at,
        Func<string, string, string, string, (bool Ok, string Said)> open, string? document = null)
    {
        // The description is what he reads and clicks: the branch opens its compare view, the body file opens itself. The option
        // lines stay plain, as OpenOption reads them when settle carries his tick out.
        var compare = Target($"https://github.com/{repo}/compare/{Base}...{branch}");
        // He reads the list in Obsidian, which opens no file:/// link and no backslash path, so a body in the list's own vault is
        // named by a wiki link there, in the description and the open option alike, and Opened reads that link back to the file.
        var wiki = WikiLink(bodyFile, list, BodyWords);
        var fileLink = $"[{BodyWords}](<file:///{bodyFile.Replace('\\', '/')}>)";
        if (OpensNow(home, repo))
        {
            // His wiki says this repository's PRs open and merge with no tick of his, so the PR opens now and its record stays
            // inner: his list holds judgements only, never a line per merged PR.
            var (ok, said) = open(repo, branch, title, bodyFile);
            if (!ok) { output.WriteLine($"nst: the {IndexFile} of {repo}'s wiki folder says {PrKey}: {OpenNowValue}, so the PR of {branch} was to open at once, but {said}; nothing was written"); return 1; }
            var url = said.Trim();
            var number = Regex.Match(url, @"/pull/(?<n>\d+)") is { Success: true } m ? m.Groups["n"].Value : null;
            var pr = number is not null ? $"[PR {number}]({Target(url)})" : $"[PR]({Target(url)})";
            var links = $"({pr}, {wiki ?? fileLink})";
            var decision = new Decide.Decision(Merging + linked, $"{MergeWords} {links}", [$"{CloseWords} {links}"],
                $"{repo}의 [{branch}]({compare})를 {Base}로 보내는 PR을, 위키 {IndexFile}의 {PrKey}: {OpenNowValue}에 따라 체크를 기다리지 않고 바로 열었습니다. 컴파일이 통과하면 합칩니다");
            var opened = $"nst opened PR {number ?? "?"} {url}";
            try
            {
                var kept = Decide.Keep([decision], at, document, list, tool: true)[0];
                output.WriteLine($"nst kept this out of his decision list, since {PrKey}: {OpenNowValue} opens the PR with no tick of his, and wrote it in {kept.Where} under ## {Decide.InnerSection}:");
                foreach (var line in kept.Lines) output.WriteLine(line);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                output.WriteLine($"nst: the PR opened, but it could not be recorded inner: {ChatWindow.Line(e.Message)}");
                output.WriteLine(opened);
                return 1;
            }
            output.WriteLine(opened);
            return 0;
        }
        var openOption = $"{OpenWords}: {repo} {branch} 본문 {bodyFile}";
        var listedOption = wiki is not null ? $"{OpenWords}: {repo} {branch} 본문 {wiki}" : openOption;
        var entry = Decide.Ask(list, Asking + linked, listedOption, [KeepWords],
            $"{repo}의 [{branch}]({compare})를 {Base}로 보내는 draft PR을 체크하시면 엽니다({wiki ?? fileLink})", at, "nst draft-request");
        output.WriteLine($"nst added to {list}:");
        foreach (var line in entry) output.WriteLine(line);
        return 0;
    }

    /// <summary>Opens the PR of branch into the base, ready from the start, as a repository whose wiki says pr: open-now has it, and
    /// says its address, gh's last line, or why it could not.</summary>
    static (bool Ok, string Said) OpenReady(string repo, string branch, string title, string body)
    {
        try
        {
            var (code, said) = Gh(["pr", "create", "--repo", repo, "--base", Base, "--head", branch, "--title", title, "--body-file", body]);
            return code == 0 ? (true, said.Trim().Split('\n')[^1].Trim()) : (false, $"gh could not open the PR of {branch}: {ChatWindow.Line(said)}");
        }
        catch (InvalidOperationException e) { return (false, $"gh could not open the PR of {branch}: {ChatWindow.Line(e.Message)}"); }
    }

    /// <summary>A place in a purpose that names a PR or an issue of the repository, as PR 87, 드래프트 108, 이슈 32 or #87, or a link, a
    /// code span or an address already there, which is left as it is.</summary>
    static readonly Regex Named = new(@"!?\[[^\]]*\]\((?:<[^>]*>|[^)]*)\)|`[^`]*`|<https?://[^>]*>|https?://\S+|(?<![\p{L}\p{N}_])(?<word>PR|드래프트|이슈) ?(?<n>\d+)(?!\d)|(?<![\p{L}\p{N}_&/#])#(?<hash>\d+)(?!\d)", RegexOptions.CultureInvariant);

    /// <summary>A Markdown link, whose words are its text.</summary>
    static readonly Regex Link = new(@"\[(?<text>[^\]]*)\]\((?:<[^>]*>|[^)]*)\)", RegexOptions.CultureInvariant);

    /// <summary>purpose with each PR and issue it names linked to its page in repo, so he opens it with one click from his list: PR
    /// and 드래프트 to the pull request, 이슈 and #number to the issue, whose page GitHub forwards to the pull request a number is.</summary>
    public static string Linked(string repo, string purpose) => Named.Replace(purpose, m =>
        m.Groups["word"].Success ? $"[{m.Value}](https://github.com/{repo}/{(m.Groups["word"].Value == "이슈" ? "issues" : "pull")}/{m.Groups["n"].Value})"
        : m.Groups["hash"].Success ? $"[{m.Value}](https://github.com/{repo}/issues/{m.Groups["hash"].Value})"
        : m.Value);

    /// <summary>text with each Markdown link left as its words.</summary>
    public static string Unlinked(string text) => Link.Replace(text, m => m.Groups["text"].Value);

    /// <summary>An address as a Markdown link's target: in angle brackets when a space or a parenthesis in it would end the link.</summary>
    static string Target(string url) => url.Any(c => c is ' ' or '(' or ')') ? $"<{url}>" : url;

    /// <summary>The words a draft request's link to its body shows.</summary>
    const string BodyWords = "PR 본문";

    /// <summary>The Obsidian vault file lies in: the nearest folder above it that holds a .obsidian folder, else the nearest folder
    /// above it named .wiki, as Home's wiki is; null when neither is there.</summary>
    public static string? Vault(string file)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        for (var at = dir; at is not null; at = Path.GetDirectoryName(at))
            if (Directory.Exists(Path.Combine(at, ".obsidian"))) return at;
        for (var at = dir; at is not null; at = Path.GetDirectoryName(at))
            if (Path.GetFileName(at).Equals(".wiki", StringComparison.OrdinalIgnoreCase)) return at;
        return null;
    }

    /// <summary>The characters a wiki link's path cannot hold, since Obsidian reads them as the link's end, its words or a heading.</summary>
    static readonly char[] Unlinkable = ['|', '[', ']', '#', '^'];

    /// <summary>A wiki link to file showing words, its path from the vault of list with / between folders and a .md left off, so he
    /// opens it from the list in Obsidian; null when file lies outside that vault, there is no vault, or its path holds a character
    /// a wiki link cannot carry, | [ ] # or ^, where the caller keeps the file link it wrote before.</summary>
    public static string? WikiLink(string file, string list, string words)
    {
        if (Vault(list) is not { } vault) return null;
        var full = Path.GetFullPath(file);
        var root = vault.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        var path = full[root.Length..].Replace('\\', '/');
        if (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) path = path[..^3];
        if (path.Length == 0 || path.IndexOfAny(Unlinkable) >= 0) return null;
        return $"[[{path}|{words}]]";
    }

    /// <summary>A wiki link, its path and its words.</summary>
    static readonly Regex WikiLinked = new(@"^\[\[(?<path>[^\]|]+)(?:\|[^\]]*)?\]\]$", RegexOptions.CultureInvariant);

    /// <summary>The body file an open option names: its full path as written, or, for a wiki link WikiLink wrote, the file it names
    /// in the vault of list, the .md it left off put back unless only the name as written is there; empty when it names none.</summary>
    public static string BodyFile(string named, string list)
    {
        named = named.Trim();
        if (WikiLinked.Match(named) is not { Success: true } link) return named;
        if (Vault(list) is not { } vault) return named;
        var full = Path.GetFullPath(Path.Combine(vault, link.Groups["path"].Value.Trim().Replace('/', Path.DirectorySeparatorChar)));
        return File.Exists(full + ".md") || !File.Exists(full) ? full + ".md" : full;
    }

    /// <summary>What his tick did when a ticked option of a waiting entry is a draft request's open option: the draft opened, or why
    /// not; null when no ticked option is one, so the entry is any other waiting decision.</summary>
    /// <param name="list">The decision list the entry stands in, whose vault a wiki link in the open option is read against.</param>
    public static (bool Ok, string Said)? Opened(string title, IEnumerable<string> ticked, string list)
    {
        var open = ticked.Select(t => OpenOption.Match(t.Trim())).FirstOrDefault(m => m.Success);
        if (open is null) return null;
        var (repo, branch) = (open.Groups["repo"].Value, open.Groups["branch"].Value);
        // An open option names its body by a full path, as every entry before wiki links did, or by a wiki link into the list's vault.
        var body = BodyFile(open.Groups["body"].Value, list);
        // The entry's title is PR 초안 열기: and the PR title; its links are for him in the list, and the PR takes their words only.
        // An old entry held the purpose there, with no body file, and that purpose is its title and its body still.
        var purpose = Unlinked(title.StartsWith(Asking, StringComparison.Ordinal) ? title[Asking.Length..] : title).Trim();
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

    [NstAction("review", "ask the reviewer program for a review round of pull request pr of the current folder's repository and read it back: when the reviewer's last round read the PR's head, prints that round's findings with their comment ids and how each was answered; when a round is running, says so; else starts the next round on the head in a tab of its own, an Orca tab when the agents' session runs in Orca (its producer holds the Orca seat, or nst runs in an Orca terminal), in a worktree review-<pr>-<round> of the repository made by Orca and put on the PR's head, fetched from pull/<pr>/head, detached, so the reviewer reads it and moves no checkout, and once the reviewer program there ends the round ends itself, its tab running nst's finish line, which starts a detached nst that closes the tab and removes the worktree, or, when git status shows anything in it or its HEAD holds a commit no origin ref holds, closes the tab alone and keeps the worktree, with why in the round's record, printed by the next review call, and sent once to the tab that started the round, the repository's consumer main, the next review reading the findings from GitHub with no tab left, else a Herdr tab in the agents' session, whose findings the next review call reads from GitHub before it closes the tab and removes that worktree, one holding a file the reviewer wrote kept and named until a later review call finds it clean, at most three rounds per PR, after which a real fix goes through close and a new branch; the reviewer program and the reviewer account's gh config folder are the machine file's CodexProgram and ReviewerGhConfig, each used as it is when given; when one is missing it is looked for on this machine, CodexProgram as codex on PATH run as codex exec --dangerously-bypass-approvals-and-sandbox, ReviewerGhConfig as APPDATA's gh-trigri used only when gh api user under it prints the reviewer account's login, and review says what it found or looked for and prints the line to add for one still missing", 3)]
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
            // The round posted, so the tab it ran in has done its work and closes, with its worktree; the findings are read from GitHub.
            Finish(repo, pr, output);
            PrintRound(output, repo, pr, reviews.Count, reviews[^1]);
            return 0;
        }
        if (Running(repo, pr, reviews.Count) is { } running)
        {
            output.WriteLine($"review round {running.Round} of {Rounds} on {Text(view["url"])} runs since {running.Started} in the {running.Where} tab {running.Label}; call review again once it has posted. Should the reviewer program there have ended without posting, close that tab and call review again to start the round anew");
            return 0;
        }
        if (reviews.Count >= Rounds)
        {
            output.WriteLine($"{Text(view["url"])} has had its {Rounds} review rounds, the last on {Short(Text(reviews[^1]["commit_id"]))}; the head is now {Short(head)}. No round is started: answer the findings, then merge, or, for a real fix, close it and carry the fix on a new branch");
            return 0;
        }
        if (ReviewerSetup(output) is not { } setup) return 1;
        // The last round's tab, posted on an earlier head, has done its work and closes before the next round opens its own; a review
        // worktree kept for its files stays in the record, so a later review clears it.
        var left = Finish(repo, pr, output);
        var round = reviews.Count + 1;
        var brief = Path.Combine(Ledgers(), $"{Slug(repo)}-{pr}-review-{round}.txt");
        File.WriteAllText(brief, Brief(repo, pr, Text(view["headRefName"]), Text(view["baseRefName"]), head, round), new UTF8Encoding(false));
        var label = Label(repo, pr, round);
        var machine = Settings.Machine();
        var session = AgentPanes.SessionName(AgentPanes.Home(machine, Environment.CurrentDirectory));
        var marker = new JsonObject { ["round"] = round, ["session"] = session, ["label"] = label, ["started"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), ["head"] = head };
        string where;
        var inOrca = InOrca(OrcaSeat.Live(session) is not null, OrcaSeat.InOrca);
        // An Orca round ends itself: once the reviewer program ends, its batch runs nst's finish line, so its tab and worktree go then.
        var batch = WriteBatch(brief, setup.Program, setup.Config, inOrca ? FinishLine(repo, pr, round) : null);
        if (inOrca)
        {
            // A session in Orca opens the reviewer's tab in Orca, as its workers' and consumers' are, in a worktree of the PR's head
            // alone, so the reviewer never moves the repository's own checkout.
            var main = OrcaPlaces.Checkout(Environment.CurrentDirectory) ?? throw new InvalidOperationException($"{Environment.CurrentDirectory} is in no git repository");
            var fetched = Git(["-C", main, "fetch", "origin", $"+refs/pull/{pr}/head:refs/remotes/origin/{HeadRef(pr)}"]);
            if (fetched.Code != 0) { output.WriteLine($"nst started no review round: git could not fetch the head of PR {pr}: {ChatWindow.Line(fetched.Text)}"); return 1; }
            var (handle, folder) = OpenInOrca(OrcaCli.Of(machine), main, WorktreeName(pr, round), "origin/" + HeadRef(pr), head, batch, label);
            marker["orca"] = handle;
            // The tab that started the round, whom a kept worktree's note goes to: the repository's consumer main, which hands review.
            marker["parent"] = OrcaChain.MainLabel(main);
            left.Add(folder);
            where = $"the Orca tab {label}, in the worktree {folder} detached at the head";
        }
        else
        {
            new AgentPanes(Herdr.Pinned()).Consumer([batch], session, Environment.CurrentDirectory, label);
            where = $"the Herdr tab {label}";
        }
        if (left.Count > 0) marker["worktrees"] = Folders(left);
        File.WriteAllText(RunningFile(repo, pr), marker.ToJsonString(), new UTF8Encoding(false));
        output.WriteLine($"nst started review round {round} of {Rounds} on {Text(view["url"])} at {Short(head)} in {where} (brief {brief}); call review again once it has posted: that call reads the findings from GitHub and closes the tab{(marker["orca"] is not null ? " and removes the worktree" : "")}");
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

    [NstAction("pr-reopen", "reopen closed pull request pr of the current folder's repository, as when it was closed before he asked for it merged: its state is read first, a merged PR refused in one line, an open one named as open and nothing done, ending 0; a closed one is reopened as the owner's account, as close runs gh, and reason, why, posted on it as a comment; when the reopen fails and the PR's head branch is gone from origin, that branch is made again on origin at the PR's head commit, which the output says, and the reopen tried again, unless that commit is not on origin or the head lies in a fork, said with why; prints the PR's number, title, its state after and the comment's address", 3)]
    public static int PrReopen(TextWriter output, string pr, string reason)
    {
        if (!IsNumber(pr)) { output.WriteLine($"nst: pr is {pr}: give the pull request's number"); return 1; }
        if (reason.Trim().Length == 0) { output.WriteLine("nst: give the reason, which becomes the comment on the reopened PR"); return 1; }
        return Reopen(output, pr, reason.Trim(), Gh);
    }

    /// <summary>pr-reopen's work, with gh given, in order that a check answers for gh: a merged PR is refused and calls nothing
    /// more, an open one is left as it is, a closed one is reopened, its head branch made again on origin at its head commit when
    /// the reopen failed for want of it, and reason posted as a comment once it is open.</summary>
    public static int Reopen(TextWriter output, string pr, string reason, Func<IReadOnlyList<string>, (int Code, string Text)> gh)
    {
        var read = gh(["pr", "view", pr, "--json", "number,title,state,headRefName,headRefOid,isCrossRepository,url"]);
        if (read.Code != 0) { output.WriteLine($"gh could not read PR {pr}: {ChatWindow.Line(read.Text)}"); return 1; }
        if (Parse(read.Text) is not JsonObject view) { output.WriteLine($"gh pr view printed no object for PR {pr}"); return 1; }
        var (title, state) = (Text(view["title"]), Text(view["state"]));
        switch (state)
        {
            case "MERGED": output.WriteLine($"nst: PR {pr} ({title}) is merged already, and a merged PR is not reopened"); return 1;
            case "OPEN": output.WriteLine($"PR {pr} ({title}) is open already: nothing done"); return 0;
            case "CLOSED": break;
            default: output.WriteLine($"nst: PR {pr} ({title}) is {state}: only a closed PR is reopened"); return 1;
        }
        var reopened = gh(["pr", "reopen", pr]);
        if (reopened.Code != 0)
        {
            var failed = ChatWindow.Line(reopened.Text);
            var (branch, head) = (Text(view["headRefName"]), Text(view["headRefOid"]));
            if (view["isCrossRepository"] is JsonValue fork && fork.ToString() == "true")
            { output.WriteLine($"gh did not reopen PR {pr}: {failed}; its head lies in a fork, so nst does not make its branch {branch} again"); return 1; }
            var named = gh(["repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner"]);
            if (named.Code != 0) { output.WriteLine($"gh did not reopen PR {pr}: {failed}; gh could not name the repository: {ChatWindow.Line(named.Text)}"); return 1; }
            var repo = named.Text.Trim();
            if (gh(["api", $"repos/{repo}/git/ref/heads/{branch}"]).Code == 0)
            { output.WriteLine($"gh did not reopen PR {pr}, though its branch {branch} is on origin: {failed}"); return 1; }
            if (head.Length == 0 || gh(["api", $"repos/{repo}/commits/{head}", "--jq", ".sha"]).Code != 0)
            { output.WriteLine($"gh did not reopen PR {pr}: {failed}; its branch {branch} is gone from origin, and its head commit {Short(head)} is not on origin, so nst does not make the branch again"); return 1; }
            var made = gh(["api", "-X", "POST", $"repos/{repo}/git/refs", "-f", $"ref=refs/heads/{branch}", "-f", $"sha={head}"]);
            if (made.Code != 0) { output.WriteLine($"gh did not reopen PR {pr}: {failed}; nor could it make its branch {branch} again at {Short(head)}: {ChatWindow.Line(made.Text)}"); return 1; }
            output.WriteLine($"nst made the PR's branch {branch} again on origin at its head commit {Short(head)}, since it was gone");
            reopened = gh(["pr", "reopen", pr]);
            if (reopened.Code != 0) { output.WriteLine($"gh did not reopen PR {pr} with its branch back: {ChatWindow.Line(reopened.Text)}"); return 1; }
        }
        var comment = gh(["pr", "comment", pr, "--body", reason]);
        var now = gh(["pr", "view", pr, "--json", "state", "--jq", ".state"]);
        output.WriteLine($"PR {pr}: {title}");
        output.WriteLine($"state: {(now.Code == 0 ? now.Text.Trim() : "unread: " + ChatWindow.Line(now.Text))}");
        output.WriteLine(comment.Code == 0 ? $"comment: {comment.Text.Trim()}" : $"comment: gh did not post it: {ChatWindow.Line(comment.Text)}");
        return comment.Code;
    }

    static JsonNode? Parse(string text) { try { return JsonNode.Parse(text); } catch (System.Text.Json.JsonException) { return null; } }

    [NstAction("pr-check", "run the PR check in the current folder's repository and print what it found, one finding a line, exiting 1 when there is any: pr is a pull request's number, or several as 12,13, read from GitHub with its CI; or base...head, two refs, checked without GitHub against body, the PR body's file, skipping CI and comments; judge, as --judge, asks Jev in Blk about each pair of tests where one holds every call and assertion of the other, and drops the pairs it judges to guard different behaviour", 3)]
    public static int PrCheck(TextWriter output, string pr, string judge = "", string body = "")
    {
        if (judge.Length > 0 && judge != "--judge") { output.WriteLine($"nst: judge is {judge}: give --judge or leave it out"); return 1; }
        string[] judged = judge.Length > 0 ? ["--judge"] : [];
        // nst's own check, so nst stands without skim: skim may call nst, never the reverse.
        if (pr.Split(',') is var numbers && numbers.All(IsNumber))
            return Nst.PrCheck.Run(["--repo", Environment.CurrentDirectory, "--pr", pr, .. judged], output);
        if (pr.Split("...") is [{ Length: > 0 } from, { Length: > 0 } to] && !pr.StartsWith('-'))
        {
            if (body.Length == 0 || !File.Exists(Path.GetFullPath(body))) { output.WriteLine($"nst: body is \"{body}\": give the PR body's file to check base...head without GitHub"); return 1; }
            return Nst.PrCheck.Run(["--repo", Environment.CurrentDirectory, "--head", to, "--base", from, "--body-file", Path.GetFullPath(body), .. judged], output);
        }
        output.WriteLine($"nst: pr is {pr}: give the pull request's number, several as 12,13, or base...head with body");
        return 1;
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

    /// <summary>The machine file keys of the reviewer program, its flags after it, and of the gh config folder logged in as the
    /// reviewer account. A key given is used as it is; a key missing is looked for on this machine only, as Found says, in order
    /// that no other program or account is guessed: what is not found makes review name the line to add.</summary>
    public const string CodexKey = "CodexProgram", ReviewerKey = "ReviewerGhConfig";

    /// <summary>The program looked for on PATH when the machine file names none, and the flags it runs a review round with by
    /// itself: exec runs Codex non-interactively and ends with the round, and the bypass flag asks no approval and keeps no
    /// sandbox, since the round's gh calls need the network and the reviewer's config folder outside the checkout; the brief
    /// forbids it to change, commit or push anything.</summary>
    public const string CodexName = "codex";
    public static readonly string[] CodexFlags = ["exec", "--dangerously-bypass-approvals-and-sandbox"];

    /// <summary>The gh config folder looked for under APPDATA when the machine file names none.</summary>
    public const string ReviewerFolderName = "gh-trigri";

    /// <summary>The reviewer setup, decided apart from the machine so a check answers for it: given, a machine file key's values or
    /// null when it is missing; find, the full path of a program on PATH or null; appData, the APPDATA folder or null; exists,
    /// whether a folder is there; login, the login gh prints for a config folder, or null when gh fails. A key given is used as it
    /// is; CodexProgram missing takes codex found on PATH with CodexFlags; ReviewerGhConfig missing takes APPDATA's gh-trigri only
    /// when its login is the reviewer's. Program or Config is null for what was neither given nor found, and Said holds a line for
    /// each thing found or looked for in vain.</summary>
    public static (IReadOnlyList<string>? Program, string? Config, List<string> Said) Choose(Func<string, IReadOnlyList<string>?> given,
        Func<string, string?> find, string? appData, Func<string, bool> exists, Func<string, string?> login)
    {
        var said = new List<string>();
        IReadOnlyList<string>? program = given(CodexKey) is { Count: > 0 } p && p[0].Trim().Length > 0 ? p : null;
        if (program is null)
        {
            if (find(CodexName) is { } found)
            {
                program = [found, .. CodexFlags];
                said.Add($"{CodexKey} is not in this machine's file, so nst runs {found} {string.Join(' ', CodexFlags)}, found on PATH");
            }
            else said.Add($"{CodexKey} is not in this machine's file, and nst found no {CodexName} on PATH (looked for {CodexName} with each PATHEXT ending)");
        }
        string? config = given(ReviewerKey) is { Count: 1 } c && c[0].Trim().Length > 0 ? c[0].Trim() : null;
        if (config is null)
        {
            var folder = appData is { Length: > 0 } ? Path.Combine(appData, ReviewerFolderName) : null;
            if (folder is null) said.Add($"{ReviewerKey} is not in this machine's file, and APPDATA is not set, so nst had no {ReviewerFolderName} folder to look at");
            else if (!exists(folder)) said.Add($"{ReviewerKey} is not in this machine's file, and nst looked for {folder}, which is not a folder");
            else if (login(folder) is var who && who != Reviewer)
                said.Add($"{ReviewerKey} is not in this machine's file, and nst looked at {folder}, whose gh api user --jq .login {(who is null ? "failed" : $"printed {who}")}, not {Reviewer}, so it is not used");
            else { config = folder; said.Add($"{ReviewerKey} is not in this machine's file, so nst uses {folder}, whose gh login is {Reviewer}"); }
        }
        return (program, config, said);
    }

    /// <summary>The login gh prints for the config folder, or null when gh fails.</summary>
    static string? Login(string folder)
    {
        try
        {
            var (code, o, _) = Proc.Run("gh", ["api", "user", "--jq", ".login"], Environment.CurrentDirectory, Settings.Positive("EngineToolTimeoutMs"), new UTF8Encoding(false),
                new Dictionary<string, string?> { ["GH_CONFIG_DIR"] = folder, ["GH_PAGER"] = "", ["NO_COLOR"] = "1" });
            return code == 0 ? o.Trim() : null;
        }
        catch (InvalidOperationException) { return null; }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>The reviewer program and the reviewer account's gh config folder, from the machine file or found on this machine as
    /// Choose finds them, or null after printing what was looked for and the line to add for each one still missing, or why the
    /// folder given is not one.</summary>
    static (IReadOnlyList<string> Program, string Config)? ReviewerSetup(TextWriter output)
    {
        var machine = Settings.Machine();
        var (program, config, said) = Choose(key => machine.TryGetValue(key, out var values) ? values : null, Find,
            Environment.GetEnvironmentVariable("APPDATA"), Directory.Exists, Login);
        var add = new List<string>();
        if (program is null) add.Add($"\"{CodexKey}\": [\"<the reviewer program, such as codex>\", \"<each of its flags, one per element>\"]");
        if (config is null) add.Add($"\"{ReviewerKey}\": [\"<the full path of the gh config folder logged in as {Reviewer}>\"]");
        var file = Settings.Full(Settings.Value("MachineFile"));
        foreach (var line in said) output.WriteLine(line);
        if (add.Count > 0)
        {
            output.WriteLine($"nst started no review round: this machine's file ({file}) lacks {(add.Count == 1 ? "this line" : "these lines")}; add {(add.Count == 1 ? "it" : "them")} and call review again:");
            foreach (var line in add) output.WriteLine("  " + line);
            return null;
        }
        var folder = Settings.Full(Environment.ExpandEnvironmentVariables(config!));
        if (!Directory.Exists(folder)) { output.WriteLine($"nst started no review round: {ReviewerKey} in this machine's file ({file}) names {folder}, which is not a folder"); return null; }
        return (program!, folder);
    }

    /// <summary>The label of the Herdr tab a review round runs in, unique per repository, PR and round within the session.</summary>
    static string Label(string repo, string pr, int round)
    {
        var label = $"review-{repo.Split('/')[^1]}-{pr}-{round}";
        return label.Length <= AgentPanes.LabelMax ? label : $"review-{pr}-{round}";
    }

    /// <summary>Whether a review round opens its tab in Orca: the agents' session's producer holds its Orca seat, as order and worker
    /// read it, or this nst runs in a terminal Orca opened, as a consumer main or worker there does; else in the Herdr session.</summary>
    public static bool InOrca(bool seatLive, bool inOrcaTerminal) => seatLive || inOrcaTerminal;

    /// <summary>The name of the Orca worktree a review round reads the PR's head in: not consumer-worker-, so the sweep never takes it
    /// for a worker's; the review call that reads the round removes it.</summary>
    public static string WorktreeName(string pr, int round) => $"review-{pr}-{round}";

    /// <summary>The origin ref under refs/remotes the PR's head is fetched into, from GitHub's pull/<n>/head.</summary>
    public static string HeadRef(string pr) => $"nst-review/{pr}";

    static JsonArray Folders(IEnumerable<string> folders) => [.. folders.Select(f => (JsonNode?)JsonValue.Create(f))];

    /// <summary>Makes the review worktree name of the repository checked out at main from start, puts it on head detached, its
    /// branch Orca made dropped, and opens in it an Orca tab titled label running batch; returns the tab's handle and the worktree.</summary>
    /// <remarks>The worktree is the reviewer's alone, so it moves no checkout another session works in; a failure after it was made
    /// clears it again.</remarks>
    public static (string Handle, string Folder) OpenInOrca(IOrca orca, string main, string name, string start, string head, string batch, string label)
    {
        var folder = OrcaWorktrees.Make(orca, main, name, start);
        try
        {
            var (_, branch, _) = Proc.Run("git", ["-C", folder, "branch", "--show-current"], folder, 30000);
            var (code, said, error) = Proc.Run("git", ["-C", folder, "switch", "--detach", head], folder, 30000);
            if (code != 0) throw new InvalidOperationException($"git could not put {folder} on {head}: {ChatWindow.Line((said + error).Trim())}");
            if (branch.Trim() is { Length: > 0 } made) Proc.Run("git", ["-C", main, "branch", "-D", made], main, 30000);
            var created = orca.Call("terminal", "create", "--worktree", "path:" + OrcaPlaces.Slash(folder), "--title", label,
                "--command", AgentPanes.Line("powershell", [batch], folder), "--shell", "powershell.exe");
            var handle = created["terminal"] is JsonObject t ? OrcaCli.Text(t, "handle") : "";
            if (handle.Length == 0) throw new InvalidOperationException($"orca terminal create named no terminal for {label}");
            return (handle, folder);
        }
        catch (InvalidOperationException)
        {
            OrcaWorktrees.Leave(orca, folder);
            throw;
        }
    }

    /// <summary>Closes the Orca tab handle when it is given and Orca still lists it, then removes each review worktree in folders
    /// that still stands, saying so; one holding a file of its own is kept and named, and returned for a later review to clear.
    /// Returns null, nothing removed, when the tab could not be closed.</summary>
    public static List<string>? FinishOrca(IOrca orca, string handle, IEnumerable<string> folders, TextWriter output) => FinishRound(orca, handle, folders, output, 1, null);

    /// <summary>How long the round's clean-up waits for the record of a round whose reviewer ended at once, before review wrote it.</summary>
    const int CleanWaitMs = 60000;

    /// <summary>FinishOrca's work: closes the tab handle when given and still listed, a tab already gone being no failure, then removes
    /// each review worktree in folders that still stands unless KeepWhy keeps it, trying the removal tries times a second apart, as a
    /// tab just closed may still hold the folder; each one kept is printed with why and handed to kept. Null when the tab stayed.</summary>
    public static List<string>? FinishRound(IOrca orca, string handle, IEnumerable<string> folders, TextWriter output, int tries, Action<string, string>? kept)
    {
        if (handle.Length > 0)
        {
            try { orca.Call("terminal", "close", "--terminal", handle, "--tab"); }
            catch (InvalidOperationException e)
            {
                if (OrcaCli.Items(orca.Call("terminal", "list"), "terminals").Any(t => OrcaCli.Text(t, "handle") == handle))
                { output.WriteLine($"nst could not close the review tab {handle}: {ChatWindow.Line(e.Message)}; the next review call tries again"); return null; }
            }
        }
        var left = new List<string>();
        foreach (var folder in folders.Where(Directory.Exists))
        {
            var why = KeepWhy(folder);
            for (var i = 0; why is null && i < Math.Max(1, tries); i++)
            {
                if (i > 0) Thread.Sleep(1000);
                why = OrcaWorktrees.Leave(orca, folder);
                if (why is not null && i + 1 < tries && Directory.Exists(folder) && KeepWhy(folder) is null) why = null;
                else break;
            }
            if (why is not null) { left.Add(folder); output.WriteLine($"nst kept the review worktree {folder}: {why}"); kept?.Invoke(folder, why); }
            else output.WriteLine($"nst removed the review worktree {folder}");
        }
        return left;
    }

    /// <summary>Writes beside brief the batch file that starts the reviewer program on it under the reviewer account's gh config,
    /// and returns its path.</summary>
    /// <remarks>The tab runs this batch file, which sets GH_CONFIG_DIR and then starts the program, in order that the reviewer's
    /// config reaches only that program and no brief text passes through a command line. The program is found on PATH as Windows
    /// finds it, a .cmd included, and gets one argument, a sentence pointing at the brief. The review call that reads the posted
    /// round closes the tab.</remarks>
    static string WriteBatch(string brief, IReadOnlyList<string> program, string config, string? finish = null)
    {
        var exe = Find(program[0].Trim()) ?? throw new InvalidOperationException($"the reviewer program {program[0]} that {CodexKey} names is not on PATH");
        var args = program.Skip(1).Append($"Read the review brief in the file {brief} and do exactly what it says.").Select(Quote);
        // In a batch file % expands, so each is doubled; call lets a .cmd program run as one too.
        static string Batch(string text) => text.Replace("%", "%%");
        var batch = Path.ChangeExtension(brief, ".cmd");
        var call = Path.GetExtension(exe).Equals(".cmd", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(exe).Equals(".bat", StringComparison.OrdinalIgnoreCase) ? "call " : "";
        File.WriteAllText(batch, string.Join("\r\n",
            "@echo off",
            "chcp 65001 >nul",
            Batch($"set \"GH_CONFIG_DIR={config}\""),
            Batch($"{call}{Quote(exe)} {string.Join(' ', args)}"),
            finish is null ? "" : Batch(finish),
            ""), new UTF8Encoding(false));
        return batch;
    }

    /// <summary>The hidden first arguments of nst's round clean-up: FinishFlag, run by an Orca round's batch once its reviewer program
    /// ended, starts nst again with CleanFlag, detached and hidden out of the tab, which closes the tab and clears the worktree.</summary>
    public const string FinishFlag = "--review-finish", CleanFlag = "--review-clean";

    /// <summary>The batch line that ends an Orca round: the installed nst, else this one, with FinishFlag, the repository, PR and round.</summary>
    static string FinishLine(string repo, string pr, int round) =>
        $"{Quote(NstInstall.Installed() ?? Environment.ProcessPath ?? "nst")} {FinishFlag} {Quote(repo)} {pr} {round}";

    /// <summary>Program.cs's entry for FinishFlag and CleanFlag. FinishFlag repo pr round starts this nst with CleanFlag and the same
    /// three, through the shell, hidden, in nst's PR records folder, so it outlives the tab it closes and holds no handle of the
    /// worktree; CleanFlag repo pr round runs Clean.</summary>
    public static int Background(string[] args)
    {
        if (args.Length < 4 || !IsNumber(args[2]) || !int.TryParse(args[3], out var round)) { Console.WriteLine($"nst: {args[0]} takes the repository, the PR and the round"); return 2; }
        if (args[0] == FinishFlag)
        {
            var words = new[] { CleanFlag, args[1], args[2], args[3] }.Select(Quote);
            using var started = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, string.Join(' ', words))
            { UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden, CreateNoWindow = true, WorkingDirectory = Ledgers() });
            Console.WriteLine($"review round {round} of PR {args[2]} ended: nst closes this tab and clears its worktree");
            return 0;
        }
        Clean(OrcaCli.Of(Settings.Machine()), args[1], args[2], round, Console.Out, CleanWaitMs);
        return 0;
    }

    /// <summary>Ends round of the PR once its reviewer program ended: waits up to waitMs for the round's record, then closes its Orca
    /// tab and clears the worktrees it names as FinishRound does, trying a removal again while the closed tab's shell still holds the
    /// folder; a worktree kept stays in the record with its why, which the next review call prints as it finishes the round, and the
    /// why goes once to the tab that started the round. Returns the worktrees kept, or null when the record never named the round.</summary>
    public static List<string>? Clean(IOrca orca, string repo, string pr, int round, TextWriter output, int waitMs)
    {
        var file = RunningFile(repo, pr);
        var until = DateTime.Now.AddMilliseconds(waitMs);
        JsonObject? marker = null;
        while (true)
        {
            try { if (File.Exists(file) && Settings.Json(File.ReadAllText(file)) is JsonObject m && Text(m["round"]) == round.ToString(CultureInfo.InvariantCulture)) marker = m; }
            catch (IOException) { }
            if (marker is not null || DateTime.Now >= until) break;
            Thread.Sleep(500);
        }
        if (marker is null) { output.WriteLine($"nst: no record of review round {round} of PR {pr} in {file}, so nothing was cleared"); return null; }
        var folders = (marker["worktrees"] as JsonArray ?? []).Select(Text).Where(f => f.Length > 0).ToList();
        var parent = Text(marker["parent"]) is { Length: > 0 } p ? p : OrcaWorkerRecords.ProducerParent;
        var session = Text(marker["session"]);
        var why = new JsonObject();
        var kept = FinishRound(orca, Text(marker["orca"]), folders, output, 10, (folder, reason) =>
        {
            why[folder] = reason;
            if (session.Length > 0) OrcaWorkerRecords.PostReviewNote(session, folder, parent, $"nst: kept the review worktree {folder} of round {round} of PR {pr} after its reviewer ended: {reason}");
        }) ?? folders;
        marker["worktrees"] = Folders(kept);
        marker["kept"] = why;
        marker["cleaned"] = true;
        File.WriteAllText(file, marker.ToJsonString(), new UTF8Encoding(false));
        return kept;
    }

    /// <summary>Why a review worktree stays, in one line, or null when it may go: git status shows anything in it, or its HEAD is a
    /// commit no origin ref holds, as one the reviewer made.</summary>
    public static string? KeepWhy(string folder)
    {
        var (code, said, error) = Proc.Run("git", ["-C", folder, "status", "--porcelain", "--untracked-files=all"], folder, 30000);
        if (code != 0) return $"git status failed: {ChatWindow.Line((said + error).Trim())}";
        var files = said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (files.Length > 0) return "git status shows " + string.Join(", ", files.Take(5)) + (files.Length > 5 ? $" and {files.Length - 5} more" : "");
        var (ahead, list, aheadError) = Proc.Run("git", ["-C", folder, "rev-list", "HEAD", "--not", "--remotes=origin"], folder, 30000);
        if (ahead != 0) return $"git rev-list failed: {ChatWindow.Line((list + aheadError).Trim())}";
        var unpushed = list.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        return unpushed > 0 ? $"its HEAD holds {unpushed} commits no origin ref holds" : null;
    }

    /// <summary>The tab that started the review round whose worktree is folder, as its record names it, or null.</summary>
    public static string? ReviewParent(string folder) => ReviewParent(folder, null);

    /// <summary>ReviewParent read from the rounds' records in the folder ledgers, as a test's scratch folder, nst's own when null.</summary>
    internal static string? ReviewParent(string folder, string? ledgers)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(ledgers ?? Ledgers(), "*.review.json"))
                if (Settings.Json(File.ReadAllText(f)) is JsonObject m && (m["worktrees"] as JsonArray ?? []).Select(Text).Any(w => OrcaPlaces.Same(w, folder))
                    && Text(m["parent"]) is { Length: > 0 } p) return p;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        return null;
    }

    /// <summary>Closes the tab of the round nst started on the PR, its Orca tab or its Herdr tab, once its review is read, removes
    /// the review worktrees the record names, and forgets the round; returns the review worktrees kept for their files.</summary>
    /// <remarks>A tab that cannot be closed leaves the record, so the next review call tries again; a worktree kept stays in the
    /// record with no round, so each later review call names it and tries again.</remarks>
    static List<string> Finish(string repo, string pr, TextWriter output)
    {
        var file = RunningFile(repo, pr);
        if (!File.Exists(file) || Settings.Json(File.ReadAllText(file)) is not JsonObject marker) { if (File.Exists(file)) File.Delete(file); return []; }
        var folders = (marker["worktrees"] as JsonArray ?? []).Select(Text).Where(f => f.Length > 0).ToList();
        var handle = Text(marker["orca"]);
        if (handle.Length == 0 && Text(marker["session"]) is { Length: > 0 } session)
        {
            var label = Text(marker["label"]);
            try
            {
                var herdr = Herdr.Pinned();
                if (herdr.Running(session) && herdr.Tabs(session).FirstOrDefault(t => t.Label == label) is var tab && tab.Label == label)
                    herdr.CloseTab(new Herdr.Session(session, "", "", tab.Workspace), tab.Tab);
            }
            catch (InvalidOperationException) { return folders; }
        }
        var kept = folders;
        if (handle.Length > 0 || folders.Count > 0)
        {
            if (FinishOrca(OrcaCli.Of(Settings.Machine()), handle, folders, output) is not { } cleared) return folders;
            kept = cleared;
        }
        if (kept.Count == 0) File.Delete(file);
        else File.WriteAllText(file, new JsonObject { ["worktrees"] = Folders(kept) }.ToJsonString(), new UTF8Encoding(false));
        return kept;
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

    /// <summary>The review round nst started on the PR while its Orca or Herdr tab is still open and it has not posted, posted being
    /// the reviewer's reviews of the PR so far, or null.</summary>
    static (int Round, string Label, string Started, string Where)? Running(string repo, string pr, int posted)
    {
        var file = RunningFile(repo, pr);
        if (!File.Exists(file) || Settings.Json(File.ReadAllText(file)) is not JsonObject marker) return null;
        var (session, label, handle) = (Text(marker["session"]), Text(marker["label"]), Text(marker["orca"]));
        // A record from before rounds ran in tabs names no session, so it holds no round that still runs.
        if (session.Length == 0 || !int.TryParse(Text(marker["round"]), out var round) || round <= posted) return null;
        if (handle.Length > 0)
            return OrcaCli.Items(OrcaCli.Of(Settings.Machine()).Call("terminal", "list"), "terminals").Any(t => OrcaCli.Text(t, "handle") == handle)
                ? (round, label, Text(marker["started"]), "Orca") : null;
        var herdr = Herdr.Pinned();
        if (!herdr.Running(session) || herdr.Tabs(session).All(t => t.Label != label)) return null;
        return (round, label, Text(marker["started"]), "Herdr");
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
