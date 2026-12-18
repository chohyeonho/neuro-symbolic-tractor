using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Nst;

/// <summary>The repository and build actions: each runs git or dotnet in the current folder, the program and its flags fixed here
/// and filled only from the action's own inputs, so the engine never writes a shell line and nothing it writes is refused by shape.</summary>
/// <remarks>An input goes only where git or dotnet reads a value: the message after -m, the branch after HEAD:, a project path made
/// full. No input becomes a flag or a second command, and no shell runs. These actions own running git and dotnet for the engine;
/// the harness reaches them as nst actions like any other.</remarks>
public static class RepoActions
{
    [NstAction("status", "print git status of the current folder's repository: its branch and changed files", 3)]
    public static int Status(TextWriter output) => Program(output, "git", ["status"]);

    [NstAction("diff", "print the uncommitted changes of the current folder's repository, as git diff shows them; from and to, two refs such as a commit and an origin branch, print git diff between them instead; names, as --name-only, prints only the files that differ", 3)]
    public static int Diff(TextWriter output, string from = "", string to = "", string names = "")
    {
        if (from.Length == 0 && to.Length == 0 && names.Length == 0) return Program(output, "git", ["diff"]);
        if (from == "--name-only" && to.Length == 0 && names.Length == 0) return Program(output, "git", ["diff", "--name-only"]);
        if (Refused(output, ("from", from), ("to", to))) return 1;
        if (names.Length > 0 && names != "--name-only") return Fail(output, 1, $"names is {names}: give --name-only or leave it out");
        var (code, text) = Run("git", names.Length > 0 ? ["diff", "--name-only", from, to, "--"] : ["diff", from, to, "--"]);
        return code != 0 ? Fail(output, code, text) : text.Length == 0 ? 0 : Head(output, text.ReplaceLineEndings("\n").Split('\n'));
    }

    [NstAction("build", "run dotnet build on a project or solution file that git tracks in the current folder's repository, and print how it ended: project is the file or its folder, the current folder when left out, whose one project or solution file is built; any other file is refused in one line naming it and why, as are a build while a project, solution, .props, .targets or .rsp file of the repository is uncommitted or untracked, or any file of a project the build loads as an analyzer or a source generator (a ProjectReference with OutputItemType Analyzer or ReferenceOutputAssembly false), named in the refusal, and a Directory.Build file above the repository, so a build runs only the build steps and the compiler code the repository has committed: commit first, then build", 3)]
    public static int Build(TextWriter output, string project = "")
    {
        var target = BuildTarget(project.Length == 0 ? Environment.CurrentDirectory : Path.GetFullPath(project), Environment.CurrentDirectory, out var refusal);
        if (target is null) { output.WriteLine($"build: {refusal}"); return 1; }
        return Program(output, "dotnet", ["build", target]);
    }

    [NstAction("test", "run dotnet test on a test project that git tracks in the current folder's repository, and print how many tests passed, failed and were skipped and each failure's name and message, ending 1 when any fails: project is the project file or its folder, refused as build refuses any other file, and an uncommitted or untracked MSBuild file of the repository or file of an analyzer or source generator project it loads, or a Directory.Build file above it", 3)]
    public static int Test(TextWriter output, string project)
    {
        var target = BuildTarget(Path.GetFullPath(project), Environment.CurrentDirectory, out var refusal);
        if (target is null) { output.WriteLine($"test: {refusal}"); return 1; }
        return Tests(output, Environment.CurrentDirectory, target).Code;
    }

    /// <summary>How a test run ended: its exit code for the action, and its counts for a caller that goes on only when all passed.</summary>
    internal sealed record TestRun(int Code, int Passed, int Failed, int Skipped, IReadOnlyList<(string Name, string Line)> Failures)
    {
        public bool AllPassed => Code == 0 && Failed == 0 && Passed > 0;
        public bool Ran => Passed + Failed > 0;
    }

    /// <summary>Runs dotnet test on file from folder, asking it for TRX result files in a folder of its own, and prints the counts and
    /// each failure's name and message read from them, so the reader learns how it ended without reading dotnet's log. A run that wrote
    /// no result, as when the build failed, prints dotnet's last lines instead.</summary>
    internal static TestRun Tests(TextWriter output, string folder, string file, int listed = 20, IReadOnlyCollection<string>? only = null)
    {
        var results = Path.Combine(Path.GetTempPath(), "nst-test-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(results);
        try
        {
            var platform = UsesTestingPlatform(folder);
            var methods = (only ?? []).Select(n => n.Split('(')[0].Trim()).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            List<string> args = platform
                ? ["test", "--project", file, "--results-directory", results, "--report-trx", .. methods.SelectMany(m => (string[])["--filter-method", m])]
                : ["test", file, "--results-directory", results, "--logger", "trx"];
            if (!platform && methods.Count > 0) args.AddRange(["--filter", string.Join("|", methods.Select(m => "FullyQualifiedName=" + Escaped(m)))]);
            var (code, text) = Run("dotnet", args, folder);
            var trx = Directory.GetFiles(results, "*.trx", SearchOption.AllDirectories);
            if (trx.Length == 0)
            {
                output.WriteLine($"test: dotnet test on {file} ended {code} and wrote no test result, so no test was counted; its last lines:");
                Print(output, text);
                return new(code == 0 ? 1 : code, 0, 0, 0, []);
            }
            var (passed, failed, skipped, failures) = (0, 0, 0, new List<(string Name, string Line)>());
            XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
            foreach (var result in trx.SelectMany(f => XDocument.Load(f).Descendants(ns + "UnitTestResult")).Where(r => r.Parent?.Name == ns + "Results"))
                switch ((string?)result.Attribute("outcome"))
                {
                    case "Passed": passed++; break;
                    case "Failed" or "Error" or "Timeout" or "Aborted":
                        failed++;
                        var message = result.Descendants(ns + "Message").FirstOrDefault()?.Value ?? "";
                        var name = (string?)result.Attribute("testName") ?? "";
                        failures.Add((name, $"failed: {name}: {OneLine(message)}"));
                        break;
                    default: skipped++; break;
                }
            output.WriteLine($"test: {file}: {passed} passed, {failed} failed, {skipped} skipped, of {passed + failed + skipped}");
            foreach (var (_, line) in failures.Take(listed)) output.WriteLine(line);
            if (listed > 0 && failures.Count > listed) output.WriteLine($"... and {failures.Count - listed} more failures");
            if (passed + failed + skipped == 0) output.WriteLine("test: no test ran, so this is not a test project or its tests were all filtered out");
            var run = new TestRun(code, passed, failed, skipped, failures);
            return run with { Code = run.AllPassed ? 0 : code == 0 ? 1 : code };
        }
        finally
        {
            try { Directory.Delete(results, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Whether dotnet test runs on Microsoft.Testing.Platform from folder: the nearest global.json at or above it names it as
    /// test.runner, which changes the flags dotnet test takes for the project and the TRX result.</summary>
    static bool UsesTestingPlatform(string folder)
    {
        for (var at = new DirectoryInfo(folder); at is not null; at = at.Parent)
        {
            var file = Path.Combine(at.FullName, "global.json");
            if (!File.Exists(file)) continue;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                return json.RootElement.TryGetProperty("test", out var test) && test.ValueKind == JsonValueKind.Object
                    && test.TryGetProperty("runner", out var runner) && runner.ValueKind == JsonValueKind.String
                    && string.Equals(runner.GetString(), "Microsoft.Testing.Platform", StringComparison.OrdinalIgnoreCase);
            }
            catch (JsonException) { return false; }
        }
        return false;
    }

    /// <summary>A test's name as a value of VSTest's --filter, its operator characters escaped as VSTest reads them.</summary>
    static string Escaped(string name) => string.Concat(name.Select(c => c is '\\' or '(' or ')' or '&' or '|' or '=' or '!' or '~' ? "\\" + c : c.ToString()));

    /// <summary>A failure's message on one line, cut to what a reader takes in at a glance.</summary>
    static string OneLine(string text)
    {
        var line = string.Join(" ", text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        return line.Length > 300 ? line[..300] + "..." : line;
    }

    /// <summary>The project or solution file build may hand dotnet, or null with the one-line reason it is refused. A consumer can do
    /// only what nst's actions allow, and MSBuild runs whatever a project file or a file it imports says, such as an Exec task, so build
    /// takes only a file git tracks, and only while every file MSBuild could read from the repository is as committed: a tracked
    /// project, solution, .props, .targets or .rsp file with an uncommitted change, an untracked .props, .targets or .rsp file anywhere
    /// in it, ignored folders such as obj/ included, except NuGet's own generated obj/*.nuget.g.props and .targets, which restore
    /// writes again, or a Directory.Build or Directory.Packages file in a folder above it refuses the build. So does any uncommitted
    /// or untracked file, outside bin/ and obj/, of a project the build runs inside the compiler as an analyzer or a source generator,
    /// such as src/Nst.Generators, whose code runs in every build of nst: a consumer that changes one commits first and then builds.</summary>
    internal static string? BuildTarget(string path, string folder, out string refusal)
    {
        refusal = "";
        string file;
        if (Directory.Exists(path))
        {
            var found = Directory.GetFiles(path).Where(IsProjectOrSolution).ToArray();
            if (found.Length != 1)
            {
                refusal = found.Length == 0 ? $"refused {path}: it holds no project or solution file"
                    : $"refused {path}: it holds {found.Length} project or solution files ({string.Join(", ", found.Select(Path.GetFileName))}); name one";
                return null;
            }
            file = found[0];
        }
        else if (File.Exists(path)) file = path;
        else { refusal = $"refused {path}: there is no such file or folder"; return null; }
        if (!IsProjectOrSolution(file)) { refusal = $"refused {file}: it is not a project or solution file"; return null; }
        var (top, root) = Run("git", ["rev-parse", "--show-toplevel"], folder);
        if (top != 0) { refusal = $"refused {file}: the folder {folder} is not in a git repository"; return null; }
        var repo = Path.GetFullPath(root.Trim());
        if (Run("git", ["-C", repo, "ls-files", "--error-unmatch", "--", file]).Code != 0)
        { refusal = $"refused {file}: git does not track it in {repo}, and nst builds and tests only the repository's own projects and solutions"; return null; }
        var (_, changed) = Run("git", ["-C", repo, "status", "--porcelain", "--untracked-files=no", "--", "*.sln", "*.slnx", "*.slnf", "*proj", "*.props", "*.targets", "*.rsp"]);
        if (changed.Length > 0) { refusal = $"refused {file}: MSBuild files of {repo} have uncommitted changes, so commit them first: {Few(changed)}"; return null; }
        var (_, others) = Run("git", ["-C", repo, "ls-files", "--others", "--", "*.props", "*.targets", "*.rsp"]);
        var loose = others.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(f => !IsNuGetGenerated(f)).ToArray();
        if (loose.Length > 0) { refusal = $"refused {file}: {repo} holds MSBuild files git does not track, which a build may import: {Few(string.Join('\n', loose))}"; return null; }
        var analyzers = AnalyzerProjects(repo, out var unresolved);
        if (unresolved.Length > 0) { refusal = $"refused {file}: {unresolved}"; return null; }
        foreach (var folderOf in analyzers)
        {
            var (_, edited) = Run("git", ["-C", repo, "status", "--porcelain", "--untracked-files=no", "--", folderOf]);
            var (_, added) = Run("git", ["-C", repo, "ls-files", "--others", "--", folderOf]);
            var unsaved = edited.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim())
                .Concat(added.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(f => !IsBuildOutput(f, folderOf)).Select(f => "?? " + f))
                .ToArray();
            if (unsaved.Length > 0)
            { refusal = $"refused {file}: {folderOf} is a project a build runs inside the compiler as an analyzer or a source generator, and its files are uncommitted or untracked, so commit them first: {Few(string.Join('\n', unsaved))}"; return null; }
        }
        for (var above = Directory.GetParent(repo); above is not null; above = above.Parent)
            foreach (var name in (string[])["Directory.Build.props", "Directory.Build.targets", "Directory.Build.rsp", "Directory.Packages.props"])
                if (File.Exists(Path.Combine(above.FullName, name)))
                { refusal = $"refused {file}: {Path.Combine(above.FullName, name)}, above the repository, would be imported into the build"; return null; }
        return file;
    }

    static bool IsProjectOrSolution(string file)
    {
        var extension = Path.GetExtension(file).ToLowerInvariant();
        return extension is ".sln" or ".slnx" or ".slnf" || (extension.Length >= 5 && extension.EndsWith("proj", StringComparison.Ordinal));
    }

    /// <summary>NuGet's restore writes obj/*.nuget.g.props and obj/*.nuget.g.targets itself, again whenever they differ from what it
    /// would write, so they are the build's own and refuse nothing.</summary>
    static bool IsNuGetGenerated(string file) =>
        (file.StartsWith("obj/", StringComparison.Ordinal) || file.Contains("/obj/", StringComparison.Ordinal))
        && (file.EndsWith(".nuget.g.props", StringComparison.Ordinal) || file.EndsWith(".nuget.g.targets", StringComparison.Ordinal));

    /// <summary>The folders, relative to repo, of every project a build runs inside the compiler: one that a tracked project of repo
    /// references as an analyzer or a source generator (a ProjectReference whose OutputItemType names Analyzer, or whose
    /// ReferenceOutputAssembly is false), and every project such a one references in turn. Their code runs in the build, so build
    /// refuses while any of their files is uncommitted, as with project files. A reference whose path MSBuild works out only at build
    /// time, or a project outside repo, cannot be checked against git, so it sets unresolved, the reason build is refused.</summary>
    internal static IReadOnlyList<string> AnalyzerProjects(string repo, out string unresolved)
    {
        unresolved = "";
        var (_, listed) = Run("git", ["-C", repo, "ls-files", "--", "*proj"]);
        var queue = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tracked in listed.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var project = Path.GetFullPath(Path.Combine(repo, tracked.Trim()));
            if (!IsProjectOrSolution(project) || !File.Exists(project)) continue;
            foreach (var (include, analyzer) in References(project))
                if (analyzer && !Resolve(project, include, ref unresolved, queue, seen)) return [];
        }
        var folders = new List<string>();
        while (queue.Count > 0)
        {
            var project = queue.Dequeue();
            var relative = Path.GetRelativePath(repo, Path.GetDirectoryName(project)!).Replace('\\', '/');
            if (relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            { unresolved = $"{project} runs in the build as an analyzer or a source generator but lies outside {repo}, so git cannot show it is committed"; return []; }
            folders.Add(relative == "." ? "." : relative);
            if (!File.Exists(project)) continue;
            foreach (var (include, _) in References(project))
                if (!Resolve(project, include, ref unresolved, queue, seen)) return [];
        }
        return folders;
    }

    /// <summary>Each ProjectReference of a project file, with whether it loads the project as an analyzer or a source generator; an
    /// attribute or a child element of that name both count, as MSBuild reads either.</summary>
    static IEnumerable<(string Include, bool Analyzer)> References(string project)
    {
        XDocument? document;
        try { document = XDocument.Load(project); }
        catch (Exception e) when (e is System.Xml.XmlException or IOException or UnauthorizedAccessException) { document = null; }
        if (document is null) yield break;
        foreach (var reference in document.Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
        {
            string Value(string name) => (string?)reference.Attribute(name) ?? reference.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? "";
            var include = Value("Include");
            if (include.Length == 0) continue;
            var analyzer = Value("OutputItemType").Contains("Analyzer", StringComparison.OrdinalIgnoreCase)
                || Value("ReferenceOutputAssembly").Trim().Equals("false", StringComparison.OrdinalIgnoreCase);
            foreach (var one in include.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) yield return (one, analyzer);
        }
    }

    /// <summary>Queues the project include names from the project file that names it, once; false, with the reason in unresolved,
    /// when MSBuild works its path out only at build time, from a property, an item, a metadata or a wildcard.</summary>
    static bool Resolve(string project, string include, ref string unresolved, Queue<string> queue, HashSet<string> seen)
    {
        if (include.IndexOfAny(['$', '@', '%', '*', '?']) >= 0)
        { unresolved = $"{project} references {include}, whose path MSBuild works out only at build time, so build cannot check that a project it runs inside the compiler is committed"; return false; }
        var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, include.Replace('\\', Path.DirectorySeparatorChar)));
        if (seen.Add(full)) queue.Enqueue(full);
        return true;
    }

    /// <summary>Whether an untracked file under an analyzer project's folder is the build's own output, under a bin/ or obj/ folder,
    /// which the compiler leaves out of the project's sources.</summary>
    static bool IsBuildOutput(string file, string folder)
    {
        var rest = folder == "." ? file : file.StartsWith(folder + "/", StringComparison.Ordinal) ? file[(folder.Length + 1)..] : file;
        return rest.Split('/').SkipLast(1).Any(part => part is "bin" or "obj");
    }

    /// <summary>The first three lines of a git listing on one line, and how many more, so a refusal stays one line.</summary>
    static string Few(string listing)
    {
        var lines = listing.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToArray();
        return string.Join(", ", lines.Take(3)) + (lines.Length > 3 ? $" and {lines.Length - 3} more" : "");
    }

    [NstAction("install-build", "install the nst built from the current folder, a checkout of nst: first it fetches origin and merges the origin branch this one follows (its upstream, else the origin branch of its name, else origin's InstallBranch, as for a detached HEAD), so an install never drops work another session pushed; a merge that conflicts is undone, its files are named and nothing is installed; then dotnet run --project src/nst -c Release -- install", 3)]
    public static int InstallBuild(TextWriter output)
    {
        if (!File.Exists(Path.Combine(Environment.CurrentDirectory, "src", "nst", "nst.csproj"))) { output.WriteLine($"{Environment.CurrentDirectory} is not a checkout of nst: it has no src/nst/nst.csproj"); return 1; }
        if (MergeOrigin(output) is not 0) return 1;
        return Program(output, "dotnet", ["run", "--project", "src/nst", "-c", "Release", "--", "install"]);
    }

    /// <summary>Fetches origin and merges the origin branch the current branch follows into it, before an install, so two sessions
    /// that install from their own branches never drop each other's pushed work (03:19, order 2123). 0 when merged or already in;
    /// else it prints why, leaves the checkout as it was and returns 1.</summary>
    static int MergeOrigin(TextWriter output)
    {
        var (fetched, fetchText) = Run("git", ["fetch", "origin"]);
        if (fetched != 0) { output.WriteLine("install-build: git fetch origin failed, so nothing was installed:"); Print(output, fetchText); return 1; }
        var (changed, dirty) = Run("git", ["status", "--porcelain", "--untracked-files=no"]);
        if (changed != 0 || dirty.Length > 0) { output.WriteLine("install-build: the checkout has uncommitted changes; commit them first, so the merge of origin cannot mix with them; nothing was installed"); Print(output, dirty); return 1; }
        var target = Follows();
        if (target is null) { output.WriteLine($"install-build: no origin branch to merge: not the upstream, not origin/<this branch>, not origin/{Settings.Value("InstallBranch")}; nothing was installed"); return 1; }
        var (merged, mergeText) = Run("git", ["merge", "--no-edit", target]);
        if (merged == 0) { output.WriteLine($"install-build: merged {target}: {mergeText.ReplaceLineEndings("\n").Split('\n')[0]}"); return 0; }
        var (_, conflicted) = Run("git", ["diff", "--name-only", "--diff-filter=U"]);
        Run("git", ["merge", "--abort"]);
        output.WriteLine($"install-build: merging {target} conflicts, so the merge was undone and nothing was installed; merge it by hand, settle these files, commit, and install again:");
        Print(output, conflicted.Length > 0 ? conflicted : mergeText);
        return 1;
    }

    /// <summary>The origin branch the current branch follows: its upstream, else origin/ and its name, else origin's InstallBranch;
    /// null when none of them is on origin.</summary>
    static string? Follows()
    {
        bool Exists(string reference) => Run("git", ["rev-parse", "--verify", "--quiet", reference + "^{commit}"]).Code == 0;
        if (Run("git", ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}"]) is (0, { Length: > 0 } upstream) && Exists(upstream)) return upstream;
        if (Run("git", ["symbolic-ref", "--quiet", "--short", "HEAD"]) is (0, { Length: > 0 } branch) && Exists("origin/" + branch)) return "origin/" + branch;
        var install = "origin/" + Settings.Value("InstallBranch");
        return Exists(install) ? install : null;
    }

    /// <remarks>With paths, only they are staged and committed, and every other change stays as it was, staged or not, in order that a
    /// session commits only the files its work changed in a repository that also holds the owner's own uncommitted files (15:08,
    /// order 2151). A path is read literally, as git's :(literal), so no character in it is a pattern; one with no change refuses the
    /// whole commit, so a mistyped path never commits less than was meant.</remarks>
    [NstAction("commit","commit the changes of the current folder's repository, new files too, with message as the whole commit message, stored as written: paths, any number after the message, each a file or folder relative to the current folder, commits only those and leaves every other change as it is, staged or not, and a path with no change is named and refuses the commit; with no path, every change is committed", 3)]
    public static int Commit(TextWriter output, string message, params string[] paths)
    {
        var given = paths.Where(p => p.Length > 0).ToArray();
        if (given.Length == 0)
        {
            var (code, text) = Run("git", ["add", "-A"]);
            if (code != 0) { Print(output, text); return code; }
            return Program(output, "git", ["commit", "-m", message]);
        }
        string[] specs = [.. given.Select(p => ":(literal)" + p)];
        var unchanged = given.Where((_, i) => Run("git", ["status", "--porcelain", "--untracked-files=all", "--", specs[i]]) is not (0, { Length: > 0 })).ToArray();
        if (unchanged.Length > 0) return Fail(output, 1, $"commit refused: no change to commit in {string.Join(", ", unchanged)}; nothing was committed");
        var (added, addText) = Run("git", ["add", "-A", "--", .. specs]);
        if (added != 0) { Print(output, addText); return added; }
        return Program(output, "git", ["commit", "-m", message, "--only", "--", .. specs]);
    }

    [NstAction("push", "push the current commit of the current folder's repository to origin as branch, a branch name", 3)]
    /// <remarks>The branch is named in full, refs/heads/, so a push from a detached HEAD, as in a worktree, still makes the branch.</remarks>
    public static int Push(TextWriter output, string branch) => Program(output, "git", ["push", "origin", "HEAD:refs/heads/" + branch]);

    [NstAction("log", "list the commits of the current folder's repository that are in to and not in from, oldest first, one line each: short id, parent ids (two for a merge), date, subject; first, a number from 1, starts the list at that commit when it is longer than one call prints", 3)]
    public static int Log(TextWriter output, string from, string to, string first = "1")
    {
        if (Refused(output, ("from", from), ("to", to))) return 1;
        if (!int.TryParse(first, out var start) || start < 1) { output.WriteLine($"first is {first}: give a number from 1"); return 1; }
        var (code, text) = Run("git", ["log", "--reverse", "--date=format:%Y-%m-%d %H:%M", "--format=%h %p %ad %s", $"{from}..{to}", "--"]);
        if (code != 0) { Print(output, text); return code; }
        string[] lines = text.Length == 0 ? [] : text.ReplaceLineEndings("\n").Split('\n');
        output.WriteLine($"{lines.Length} commits in {to} and not in {from}, oldest first; from commit {start}:");
        return Head(output, [.. lines.Skip(start - 1).Select((l, i) => $"{start + i}. {l}")]);
    }

    [NstAction("show", "show one commit of the current folder's repository: without path, its full id, author, date, whole message and the files it changed with their counts; with path, its change to that file as a patch", 3)]
    public static int Show(TextWriter output, string commit, string path = "")
    {
        if (Refused(output, ("commit", commit))) return 1;
        var (code, text) = path.Length == 0
            ? Run("git", ["show", "--stat=200", "--format=%H%nparents %P%n%an %ad%n%n%B", commit, "--"])
            : Run("git", ["show", "--format=%H %s", commit, "--", path]);
        return code != 0 ? Fail(output, code, text) : Head(output, text.ReplaceLineEndings("\n").Split('\n'));
    }

    [NstAction("fetch", "fetch every branch of origin into the current folder's repository, so its origin/ branches are as origin holds them now", 3)]
    public static int Fetch(TextWriter output) => Program(output, "git", ["fetch", "origin"]);

    [NstAction("branch", "make branch name in the current folder's repository from the commit or branch from, such as origin/develop, and switch the current folder to it; refused when the folder holds an uncommitted change", 3)]
    public static int Branch(TextWriter output, string name, string from) =>
        Refused(output, ("name", name), ("from", from)) ? 1 : Program(output, "git", ["switch", "-c", name, from]);

    [NstAction("switch", "switch the current folder to branch, a branch of its repository that exists, such as one branch made earlier", 3)]
    public static int Switch(TextWriter output, string branch) =>
        Refused(output, ("branch", branch)) ? 1 : Program(output, "git", ["switch", branch]);

    [NstAction("cherry-pick", "apply commit onto the current branch of the current folder as a new commit with its message; for a merge commit, parent names which parent's side it is applied against, 1 for the branch it was merged into; on a conflict the files show it: fix them and commit, which ends the pick, or cherry-pick-abort", 3)]
    public static int CherryPick(TextWriter output, string commit, string parent = "")
    {
        if (Refused(output, ("commit", commit))) return 1;
        if (parent.Length == 0) return Program(output, "git", ["cherry-pick", commit]);
        return parent.All(char.IsAsciiDigit) && parent != "0" ? Program(output, "git", ["cherry-pick", "-m", parent, commit])
            : Fail(output, 1, $"parent is {parent}: give the parent's number, such as 1");
    }

    [NstAction("cherry-pick-abort", "give up the cherry-pick under way in the current folder, putting the branch back as it was before it", 3)]
    public static int CherryPickAbort(TextWriter output) => Program(output, "git", ["cherry-pick", "--abort"]);

    [NstAction("merge-ref", "merge one or more refs, such as origin branches, into the current branch of the current folder with a merge commit and git's own message, one commit whose parents are the branch and every ref; on a conflict the files show it: fix them and commit, which ends the merge, or merge-abort", 3)]
    public static int MergeRef(TextWriter output, params string[] refs)
    {
        var given = refs.Where(r => r.Length > 0).ToArray();
        if (given.Length == 0) return Fail(output, 1, "give one or more refs to merge, such as origin/develop");
        if (Refused(output, [.. given.Select(r => ("ref", r))])) return 1;
        return Program(output, "git", ["merge", "--no-ff", "--no-edit", .. given]);
    }

    [NstAction("merge-abort", "give up the merge under way in the current folder, putting the branch back as it was before it", 3)]
    public static int MergeAbort(TextWriter output) => Program(output, "git", ["merge", "--abort"]);

    [NstAction("stash", "set aside the uncommitted changes to tracked files of the current folder's repository as a stash with message, as git stash push -m does, untracked files left where they are: prints the stash's ref, its commit and the files it holds; with no change to a tracked file it says so in one line and stashes nothing", 3)]
    public static int Stash(TextWriter output, string message)
    {
        if (message.Trim().Length == 0) return Fail(output, 1, "message is empty: give the stash a message saying what it holds");
        if (Run("git", ["status", "--porcelain", "--untracked-files=no"]) is (0, { Length: 0 }))
            return Fail(output, 0, "stash: no change to a tracked file; nothing was stashed");
        var (code, text) = Run("git", ["stash", "push", "-m", message]);
        if (code != 0) return Fail(output, code, text);
        var commit = Run("git", ["rev-parse", "--short", "stash@{0}"]).Text;
        var (_, files) = Run("git", ["stash", "show", "--name-only", "stash@{0}"]);
        output.WriteLine($"stashed as stash@{{0}} ({commit}): {message}");
        return Head(output, files.Length == 0 ? [] : files.ReplaceLineEndings("\n").Split('\n'));
    }

    [NstAction("stash-pop", "put back the newest stash of the current folder's repository onto its files and drop it, as git stash pop does; refused when that stash was not made on the current branch, since every worktree of a repository shares its stashes; on a conflict the stash stays in git stash list, the conflicted files are printed, and it ends 1: fix them and commit, or leave them as they are with the stash still kept", 3)]
    public static int StashPop(TextWriter output)
    {
        var (listed, top) = Run("git", ["stash", "list", "-1", "--format=%gs"]);
        if (listed != 0) return Fail(output, listed, top);
        if (top.Length == 0) return Fail(output, 1, "stash-pop: there is no stash; nothing was changed");
        var branch = Run("git", ["branch", "--show-current"]).Text;
        var made = branch.Length == 0 ? "(no branch)" : branch;
        if (!top.StartsWith($"On {made}: ") && !top.StartsWith($"WIP on {made}: "))
            return Fail(output, 1, $"stash-pop refused: the newest stash, stash@{{0}} {top}, was not made on {made}, and every worktree shares the stashes; nothing was changed");
        var (code, text) = Run("git", ["stash", "pop"]);
        if (code == 0) return Fail(output, 0, text);
        var (_, conflicted) = Run("git", ["diff", "--name-only", "--diff-filter=U"]);
        if (conflicted.Length == 0) return Fail(output, code, text);
        var files = conflicted.ReplaceLineEndings("\n").Split('\n');
        output.WriteLine($"stash-pop: {files.Length} files conflict; the stash stays in git stash list as stash@{{0}} {top}:");
        foreach (var file in files) output.WriteLine(file);
        output.WriteLine("fix each file and commit, or leave them as they are: the stash stays in git stash list either way");
        return 1;
    }

    static string[] Lines(string text) => text.Length == 0 ? [] : text.ReplaceLineEndings("\n").Split('\n');

    static string[] Conflicted(params string[] paths) =>
        Lines(Run("git", ["ls-files", "-u", "--full-name", "--", .. paths]).Text)
            .Select(l => l[(l.IndexOf('\t') + 1)..]).Distinct().ToArray();

    [NstAction("resolve", "settle a conflicted file of the current folder's repository, as a stash-pop, merge or cherry-pick left it, by taking it as the working folder holds it, its content never touched: path, relative to the current folder, is one file git lists as unmerged; a file there is staged as git add does, one missing there, as the side that deleted it left it, has its removal staged as git rm --cached does; refused, nothing changed, for a path that is not in conflict or names more than one conflicted file; prints what it staged and the conflicted files still left", 3)]
    public static int Resolve(TextWriter output, string path)
    {
        if (path.Trim().Length == 0) return Fail(output, 1, "resolve refused: path is empty; give the conflicted file");
        var mine = Conflicted(path);
        if (mine.Length == 0) return Fail(output, 1, $"resolve refused: {path} is not in conflict; nothing was changed");
        if (mine.Length > 1) return Fail(output, 1, $"resolve refused: {path} names {mine.Length} conflicted files, {string.Join(", ", mine)}; give one file; nothing was changed");
        var kept = File.Exists(path);
        var (code, text) = kept ? Run("git", ["add", "--", path]) : Run("git", ["rm", "--cached", "--quiet", "--", path]);
        if (code != 0) return Fail(output, code, text);
        output.WriteLine(kept
            ? $"resolve: {mine[0]} taken as the working folder holds it, staged as git add does"
            : $"resolve: {mine[0]} is not in the working folder, so its removal is staged as git rm --cached does");
        var left = Conflicted(":/");
        output.WriteLine($"{left.Length} conflicted files left{(left.Length == 0 ? "" : ":")}");
        foreach (var file in left) output.WriteLine(file);
        return 0;
    }

    [NstAction("unstage", "take files of the current folder's repository out of the index back to HEAD, as git restore --staged does, their content in the working folder left as it is, so each shows as changed or untracked: paths, any number, each a file or folder relative to the current folder, unstage only those, and with no path every staged file is unstaged; with nothing staged it says so in one line and changes nothing; refused, nothing changed, while a file under them is in conflict, those files printed, since only resolve settles one; prints the files it unstaged", 3)]
    public static int Unstage(TextWriter output, params string[] paths)
    {
        string[] specs = paths.Length == 0 ? [":/"] : paths;
        var conflicted = Conflicted(specs);
        if (conflicted.Length > 0)
        {
            output.WriteLine($"unstage refused: {conflicted.Length} files are in conflict; settle each with resolve first; nothing was changed:");
            foreach (var file in conflicted) output.WriteLine(file);
            return 1;
        }
        var (listed, names) = Run("git", ["diff", "--cached", "--name-only", "--", .. specs]);
        if (listed != 0) return Fail(output, listed, names);
        var staged = Lines(names);
        if (staged.Length == 0) return Fail(output, 0, "unstage: nothing is staged there; nothing was changed");
        var (code, text) = Run("git", ["restore", "--staged", "--", .. specs]);
        if (code != 0) return Fail(output, code, text);
        output.WriteLine($"unstage: {staged.Length} files unstaged, the working folder left as it is:");
        foreach (var file in staged) output.WriteLine(file);
        return 0;
    }

    [NstAction("stash-drop", "drop one stash of the current folder's repository, as git stash drop does: stash is stash@{n}, as git stash list names it; refused, nothing changed, for any other form, a stash that is not there, or one not made on the current branch, since every worktree of a repository shares its stashes; prints its message and the full id of its commit, which brings it back while git still keeps it", 3)]
    public static int StashDrop(TextWriter output, string stash)
    {
        var number = stash.StartsWith("stash@{") && stash.EndsWith('}') ? stash[7..^1] : "";
        if (number.Length == 0 || !number.All(char.IsAsciiDigit) || !int.TryParse(number, out var n))
            return Fail(output, 1, $"stash-drop refused: {stash} is not of the form stash@{{n}}; nothing was changed");
        var (listed, list) = Run("git", ["stash", "list", "--format=%H%x09%gs"]);
        if (listed != 0) return Fail(output, listed, list);
        var stashes = Lines(list);
        if (n >= stashes.Length) return Fail(output, 1, $"stash-drop refused: there is no {stash}, git stash list holds {stashes.Length}; nothing was changed");
        var tab = stashes[n].IndexOf('\t');
        var (hash, message) = (stashes[n][..tab], stashes[n][(tab + 1)..]);
        var branch = Run("git", ["branch", "--show-current"]).Text;
        var made = branch.Length == 0 ? "(no branch)" : branch;
        if (!message.StartsWith($"On {made}: ") && !message.StartsWith($"WIP on {made}: "))
            return Fail(output, 1, $"stash-drop refused: {stash} {message} was not made on {made}, and every worktree shares the stashes; nothing was changed");
        var (code, text) = Run("git", ["stash", "drop", stash]);
        if (code != 0) return Fail(output, code, text);
        output.WriteLine($"stash-drop: dropped {stash} {message}; its commit was {hash}");
        return 0;
    }

    [NstAction("pull-ff", "fetch origin and move the current branch of the current folder forward to its upstream, else origin/<branch>, as git merge --ff-only does, with no merge commit: refused, nothing changed, when the branch and that ref have diverged, or when an untracked or changed file would be overwritten by it, those files printed", 3)]
    public static int PullFf(TextWriter output)
    {
        var (fetched, fetchText) = Run("git", ["fetch", "origin"]);
        if (fetched != 0) return Fail(output, fetched, fetchText);
        var branch = Run("git", ["branch", "--show-current"]).Text;
        if (branch.Length == 0) return Fail(output, 1, "pull-ff refused: HEAD is on no branch; nothing was changed");
        var (hasUp, up) = Run("git", ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"]);
        if (hasUp != 0 || up.Length == 0) up = "origin/" + branch;
        if (Run("git", ["rev-parse", "--verify", "--quiet", up + "^{commit}"]).Code != 0)
            return Fail(output, 1, $"pull-ff refused: {up} does not exist; nothing was changed");
        var old = Run("git", ["rev-parse", "--short", "HEAD"]).Text;
        if (Run("git", ["merge-base", "--is-ancestor", up, "HEAD"]).Code == 0)
            return Fail(output, 0, $"pull-ff: {branch} at {old} already holds {up}; nothing was changed");
        if (Run("git", ["merge-base", "--is-ancestor", "HEAD", up]).Code != 0)
        {
            var counts = Run("git", ["rev-list", "--left-right", "--count", $"HEAD...{up}"]).Text.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            var (mine, theirs) = counts.Length == 2 ? (counts[0], counts[1]) : ("?", "?");
            return Fail(output, 1, $"pull-ff refused: {branch} and {up} have diverged, {mine} commits only on {branch} and {theirs} only on {up}, so it is no fast-forward; nothing was changed");
        }
        var (code, text) = Run("git", ["merge", "--ff-only", up]);
        if (code != 0)
        {
            var blocked = text.ReplaceLineEndings("\n").Split('\n').Where(l => l.StartsWith('\t')).Select(l => l.Trim()).ToArray();
            if (blocked.Length == 0) return Fail(output, code, text + "\npull-ff refused; nothing was changed");
            var untracked = text.Contains("untracked working tree files");
            output.WriteLine($"pull-ff refused: {blocked.Length} {(untracked ? "untracked" : "changed")} files would be overwritten by {up}; nothing was changed:");
            foreach (var file in blocked) output.WriteLine(file);
            return 1;
        }
        output.WriteLine($"pull-ff: {branch} moved from {old} to {Run("git", ["rev-parse", "--short", "HEAD"]).Text}, as {up}");
        Print(output, text, 1);
        return 0;
    }

    [NstAction("pr-view", "print pull request pr of the current folder's repository: its title, state, branches, body and comments", 3)]
    public static int PrView(TextWriter output, string pr)
    {
        if (!IsNumber(pr)) return Fail(output, 1, $"pr is {pr}: give the pull request's number");
        // gh pr view --comments prints only the comments when its output is not a terminal, as here, so a PR with none printed
        // nothing and exited 0; the fields are read as JSON instead and written out by PrLines, so every part is there.
        var (code, text) = Run("gh", ["pr", "view", pr, "--json", PrFields]);
        if (code != 0)
        {
            output.WriteLine($"nst: gh could not read PR {pr}: {(text.Trim().Length > 0 ? OneLine(text) : $"it ended with exit {code} and said nothing")}");
            return 1;
        }
        if (PrLines(text, out var reason) is not { } lines) { output.WriteLine($"nst: gh read PR {pr} but {reason}"); return 1; }
        return Head(output, lines);
    }

    /// <summary>The fields of a pull request pr-view reads from gh.</summary>
    const string PrFields = "number,title,state,isDraft,author,headRefName,baseRefName,url,body,comments";

    /// <summary>The lines pr-view prints for the JSON gh pr view --json prints with PrFields: the title, the state, the author, the
    /// branches and the address, then the body and each comment with its author and time; null, with the reason, when the JSON is
    /// not a pull request, so pr-view never ends 0 having printed nothing.</summary>
    static IReadOnlyList<string>? PrLines(string json, out string reason)
    {
        reason = "";
        JsonElement view;
        try { using var document = JsonDocument.Parse(json); view = document.RootElement.Clone(); }
        catch (JsonException e) { reason = $"what it printed is not JSON: {OneLine(e.Message)}"; return null; }
        if (view.ValueKind != JsonValueKind.Object || !view.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String)
        { reason = $"what it printed holds no title: {OneLine(json)}"; return null; }
        var draft = view.TryGetProperty("isDraft", out var isDraft) && isDraft.ValueKind == JsonValueKind.True;
        var lines = new List<string>
        {
            $"title:\t{title.GetString()}",
            $"state:\t{Str(view, "state")}{(draft ? " (draft)" : "")}",
            $"author:\t{Login(view)}",
            $"branches:\t{Str(view, "headRefName")} into {Str(view, "baseRefName")}",
            $"number:\t{(view.TryGetProperty("number", out var number) ? number.ToString() : "")}",
            $"url:\t{Str(view, "url")}",
            "--",
        };
        var body = Str(view, "body").ReplaceLineEndings("\n").TrimEnd('\n');
        lines.AddRange(body.Length > 0 ? body.Split('\n') : ["(no body)"]);
        List<JsonElement> comments = view.TryGetProperty("comments", out var list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray()] : [];
        lines.Add($"-- comments: {comments.Count}");
        foreach (var comment in comments)
        {
            lines.Add($"-- {Login(comment)} at {Str(comment, "createdAt")}");
            var said = Str(comment, "body").ReplaceLineEndings("\n").TrimEnd('\n');
            lines.AddRange(said.Length > 0 ? said.Split('\n') : ["(empty)"]);
        }
        return lines;
    }

    /// <summary>The string a JSON object holds under name, or empty when it holds none.</summary>
    static string Str(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() ?? "" : "";

    /// <summary>The login of the author a pull request or a comment names, or empty when it names none.</summary>
    static string Login(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty("author", out var author) ? Str(author, "login") : "";

    [NstAction("pr-diff", "print the change pull request pr of the current folder's repository makes, as a patch; names, as --name-only, prints only the files it changes", 3)]
    public static int PrDiff(TextWriter output, string pr, string names = "")
    {
        if (!IsNumber(pr)) return Fail(output, 1, $"pr is {pr}: give the pull request's number");
        if (names.Length > 0 && names != "--name-only") return Fail(output, 1, $"names is {names}: give --name-only or leave it out");
        var (code, text) = Run("gh", names.Length > 0 ? ["pr", "diff", pr, "--name-only"] : ["pr", "diff", pr]);
        return code != 0 ? Fail(output, code, text) : Head(output, text.ReplaceLineEndings("\n").Split('\n'));
    }

    static bool IsNumber(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);

    /// <summary>Whether an input that git reads as a name is refused, saying why: an empty one, or one starting with a dash, which git
    /// would read as a flag.</summary>
    internal static bool Refused(TextWriter output, params (string Name, string Value)[] inputs)
    {
        foreach (var (name, value) in inputs)
        {
            if (value.Trim().Length == 0) { output.WriteLine($"{name} is empty: give a branch, commit or ref"); return true; }
            if (value.StartsWith('-')) { output.WriteLine($"{name} is {value}: a name starting with a dash is read by git as a flag"); return true; }
        }
        return false;
    }

    static int Fail(TextWriter output, int code, string text) { Print(output, text); return code; }

    /// <summary>Prints the first lines that fit the output caps, since a list or a patch is read from its start, and says how many
    /// were left out.</summary>
    static int Head(TextWriter output, IReadOnlyList<string> lines)
    {
        var (room, chars) = (Actions.MaxOutputLines - Actions.ReasonLines - 2, Actions.MaxOutputChars - Actions.ReasonChars - 200);
        var (kept, used) = (0, 0);
        while (kept < lines.Count && kept < room && used + lines[kept].Length + 1 <= chars) used += lines[kept++].Length + 1;
        foreach (var line in lines.Take(kept)) output.WriteLine(line);
        if (kept < lines.Count) output.WriteLine($"... {lines.Count - kept} more lines left out");
        return 0;
    }

    static int Program(TextWriter output, string program, IReadOnlyList<string> args)
    {
        var (code, text) = Run(program, args);
        Print(output, text);
        return code;
    }

    /// <summary>Runs program with args in the current folder, with no shell, and returns its exit code and all it printed.</summary>
    static (int Code, string Text) Run(string program, IReadOnlyList<string> args) => Run(program, args, Environment.CurrentDirectory);

    /// <summary>How long one program Run starts may take: one tool call's cap, unless a process that is no tool call, such as
    /// skim-deploy's run in the background, sets its own for every program it runs.</summary>
    internal static int TimeoutMs { get; set; } = Settings.Positive("EngineToolTimeoutMs");

    /// <summary>Runs program with args in folder, with no shell, and returns its exit code and all it printed.</summary>
    internal static (int Code, string Text) Run(string program, IReadOnlyList<string> args, string folder)
    {
        var (code, said, error) = Proc.Run(program, args, folder, TimeoutMs, new UTF8Encoding(false));
        return (code, (said + error).TrimEnd());
    }

    /// <summary>Prints the last lines of text that fit the output caps, since a build or a push says how it ended last; reserve
    /// keeps that many lines free for what the caller prints around them.</summary>
    internal static void Print(TextWriter output, string text, int reserve = 0)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var (room, chars) = (Actions.MaxOutputLines - Actions.ReasonLines - 1 - reserve, Actions.MaxOutputChars - Actions.ReasonChars - 100 - reserve * 200);
        var kept = new List<string>();
        var used = 0;
        for (var i = lines.Length - 1; i >= 0 && kept.Count < room && used + lines[i].Length + 1 <= chars; i--)
        {
            kept.Add(lines[i]);
            used += lines[i].Length + 1;
        }
        kept.Reverse();
        if (kept.Count < lines.Length) output.WriteLine($"... {lines.Length - kept.Count} earlier lines left out");
        foreach (var line in kept) output.WriteLine(line);
    }
}
