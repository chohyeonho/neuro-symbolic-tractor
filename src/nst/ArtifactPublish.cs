using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Publishes a folder, such as a Claude Slides deck, as a private claude.ai artifact through Claude Code's Artifact tool,
/// which no nst session holds and a non-interactive claude -p lacks: it copies the folder into a staging folder under Home's tmp and runs
/// an interactive Claude Code there in an Orca tab, that tool allowed with Read and Glob, so a deck whose source is done can be published
/// through one nst action.</summary>
/// <remarks>An address is published over only when this action published it, by its record in published-artifacts.json beside nst's
/// machine file, and never when its slug or artifact id is protected, so no one else's artifact is overwritten. The run is started as
/// engine-check starts one, with the variables and the denied rules every Claude Code nst starts gets.</remarks>
public static partial class ArtifactPublish
{
    /// <summary>The models a publish may run on, the one taken when none is given first.</summary>
    static readonly string[] Models = ["sonnet", "opus", "haiku"];

    /// <summary>The slugs and artifact ids always refused, whatever the machine file says: the Alice plan deck and the AllAdrift design system.</summary>
    static readonly string[] BuiltInProtected = ["5d09b3fd-a134-42d6-b43a-f7c8ff7164f3", "HZZ7yrE1VMFr2QYPsDJAgZ"];

    /// <summary>The name of the tool that publishes, as Claude Code's REPL calls it, when the machine file names no ArtifactTool.</summary>
    const string DefaultTool = "mcp__claude-artifacts";

    /// <summary>The tools of an MCP server tool the run may call without asking: the guide, the type tools that make a new artifact from
    /// the account's type of kind (a Slides deck's index.html and artifact-type files come from its type), the two publishes, the reads
    /// of the artifact it made, the list that finds one of the same title already there, and upload_asset, which uploads a picture a
    /// page's src="asset:<path>" names and returns the /_blob/ id put in its place; never delete.</summary>
    static readonly string[] ServerTools = ["guide", "list_types", "describe_type", "create_from_type", "publish_version", "publish_files", "list_files", "read_file", "get_artifact", "list_artifacts", "upload_asset"];

    /// <summary>The kind of an HTML page with no artifact type, such as a store page: index.html and its pictures.</summary>
    const string Pages = "pages";

    /// <summary>The other word taken for the same kind.</summary>
    const string OnePage = "page";

    /// <summary>Whether kind is published with no artifact type, so no type tool is allowed or named for it.</summary>
    static bool Untyped(string kind) => kind == Pages;

    /// <summary>The tools of an MCP server tool a run of kind pages may call without asking: no type tool at all, since the account holds
    /// no type for an HTML page and an artifact made from a type takes no index.html, so create_from_type would only leave an empty artifact
    /// of a wrong type; the publishes, which make the untyped artifact when given no url, and the reads. No upload_asset and no capability
    /// tool: a page's pictures are published as files at their relative paths beside index.html, the way known to work.
    /// Never a delete, a pin, a copy, a comment, a database or a sharing tool.</summary>
    static readonly string[] PageTools = ["guide", "publish_version", "publish_files", "list_files", "read_file", "get_artifact", "list_artifacts"];

    /// <summary>The server tools a run of kind may call: a page's own list, else the typed one.</summary>
    static string[] ToolsOf(string kind) => Untyped(kind) || kind == OnePage ? PageTools : ServerTools;

    /// <summary>The action that uploads a picture and returns its /_blob/ id.</summary>
    const string Upload = "upload_asset";

    /// <summary>The placeholder a page writes for a picture of the source folder, src="asset:<path under the source>", replaced in the
    /// staging copy alone by the /_blob/ id upload_asset returns for that file, as the ALL ADRIFT deck's pages wrote src="/_blob/<id>".</summary>
    [GeneratedRegex("src=\"asset:([^\"]*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex AssetRef();

    /// <summary>An uploaded picture's id as a page names it, /_blob/ and 32 hex digits.</summary>
    [GeneratedRegex("/_blob/([0-9a-f]{32})", RegexOptions.CultureInvariant)]
    private static partial Regex BlobRef();

    /// <summary>A bare id of 32 lowercase hex digits, as an upload's result may give it without /_blob/.</summary>
    [GeneratedRegex("(?<![0-9a-f])[0-9a-f]{32}(?![0-9a-f])", RegexOptions.CultureInvariant)]
    private static partial Regex BlobBare();

    /// <summary>The pages whose asset placeholders are replaced: the HTML files of a publish.</summary>
    static bool Page(string path) => path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);

    /// <summary>The calls whose results name the artifact this run made or published, so an address read from them is its own.</summary>
    static readonly string[] OwnResults = ["create_from_type", "publish_version", "publish_files", "publish"];

    /// <summary>Whether tool names an MCP server, whose tools are mcp__server__name, rather than one tool with actions.</summary>
    static bool Server(string tool) => tool.StartsWith("mcp__", StringComparison.Ordinal) && !tool[5..].Contains("__", StringComparison.Ordinal);

    /// <summary>The action a call of name is of tool: its name's tail for a server's tool, empty for tool itself, null when it is another tool.</summary>
    static string? Of(string name, string tool) =>
        tool.Length == 0 ? null : name == tool ? "" : Server(tool) && name.StartsWith(tool + "__", StringComparison.Ordinal) ? name[(tool.Length + 2)..] : null;

    /// <summary>The file in the source folder whose lines name the paths left out of a publish.</summary>
    const string IgnoreFile = ".artifactignore";

    /// <summary>The brief the run reads first, written in the staging folder and never published.</summary>
    const string PromptFile = "_nst_brief.md";

    /// <summary>The line a run's reply ends with, so nst knows its turn ended.</summary>
    const string Done = "NST-DONE";

    /// <summary>The title of the Orca tab a run works in.</summary>
    const string TabTitle = "artifact-publish";

    /// <summary>How often the tab's transcript and screen are looked at.</summary>
    const int PollMs = 2000;

    [NstAction("artifact-tools", "show which tool an interactive Claude Code holds for claude.ai artifacts, publishing nothing: Claude Code starts as artifact-publish starts it, interactive in a new Orca tab in an empty folder under Home's tmp/artifact-publish, with the variables and denied rules nst gives every Claude Code it starts, only Read and Glob allowed and every other tool asking, so a call of the Artifact tool stops at its question and the run fails; it is asked to name that tool and its actions without calling it, and its reply is printed, the tab then closed; set ArtifactTool in the machine file to the name it shows when it is not Artifact; model is sonnet when left out, or opus or haiku", 1)]
    public static int Tools(TextWriter output, string model = "")
    {
        model = model.Trim().Length == 0 ? Models[0] : model.Trim().ToLowerInvariant();
        if (!Models.Contains(model)) { output.WriteLine($"nst: model {model} is not one a run takes; give {string.Join(", ", Models)}"); return 1; }
        var machine = Settings.Machine();
        if (MachineSetup.Engine(machine, sonnet: false) is not { Count: > 0 } program) { output.WriteLine($"nst needs AgentProgram in this machine's file ({Settings.Value("MachineFile")})"); return 1; }
        var folder = Path.Combine(AgentPanes.Home(machine, Environment.CurrentDirectory), "tmp", "artifact-publish", "tools_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        var brief = Path.Combine(folder, PromptFile);
        File.WriteAllText(brief, string.Join('\n',
            "nst started you in an Orca tab it watches, only to see which tools you hold. Call no tool at all after reading this file, and publish nothing.",
            "1. If you hold a tool for claude.ai artifacts, by itself or reachable inside another tool (such as tools.Artifact inside REPL), write its exact name as your tool list gives it, how it is reached, and the list of its actions word for word as its description gives them.",
            "2. Write the names of every tool you hold, on one line, apart by commas.",
            "3. If you hold no such tool, write NO ARTIFACT TOOL.",
            $"End your reply with the line {Done}.") + "\n", new UTF8Encoding(false));
        var (failed, text, _) = Converse(output, program[0], folder, Interactive(model, "Read,Glob"), First(brief), Settings.Positive("ArtifactPublishTimeoutMs"), Ended);
        var run = Read(text, "");
        if (run.Result.Length > 0) { output.WriteLine("its reply:"); foreach (var line in run.Result.ReplaceLineEndings("\n").Split('\n')) output.WriteLine(line); }
        if (failed is not null) { output.WriteLine($"nst: {failed}"); return 1; }
        return 0;
    }

    [NstAction("artifact-publish", "publish a folder as a private claude.ai artifact, such as a Claude Slides deck, through Claude Code's Artifact tool, which no nst session holds: source, a full path, is the folder whose files are published at their paths under it, such as a deck's deck.json, deck.css, slides/ and ds/, with every README*.md, the .git folder and each path a line of the folder's .artifactignore names left out (a glob: * within a folder, ** across folders, a line ending in / a folder, # a comment); a picture a page of it names as src=\"asset:<path under source>\" is uploaded once with upload_asset and left out of the files, and that src is replaced in the staging copy alone, by the run with Edit allowed only under the staging folder, with src=\"/_blob/<id>\", the id the upload returned, the source keeping its placeholders: one naming no file under source is refused before anything starts, and an asset: left in the staging pages fails the run; the files are copied into a new staging folder under Home's tmp/artifact-publish, and Claude Code runs there interactive, in a new Orca tab nst closes when the run ends, its first input a brief nst writes there, its transcript read for the calls and the address, with the variables and denied rules nst gives every Claude Code it starts and only the artifact tools allowed, the machine file's ArtifactTool or mcp__claude-artifacts when left out, an MCP server whose guide, list_types, describe_type, create_from_type, publish_version, publish_files, list_files, read_file, get_artifact, list_artifacts and upload_asset alone are allowed (or one tool with actions, named whole), with Read and Glob, every other tool asking, so a run that stops at a question fails and the question is printed; it is asked to call its guide with kind as the intent, and for a new address to look with list_artifacts for one of kind titled title already there, naming it and stopping when there is, else to make a new private artifact from the account's type of kind with create_from_type, its type's own files such as index.html kept, and publish the staging files onto it at their paths, the id create_from_type returned being the one address its publish may go to; kind pages, or page, is an HTML page with no artifact type, such as a store page's index.html and its pictures: pages publishes pictures as files at their relative paths, so nst itself turns each src=\"asset:<path>\" of the staging pages into the picture's relative path before the run starts, the pictures are among the files published, and its run holds no upload_asset, no capability tool, no create_from_type, list_types or describe_type and no Edit: it reads the guide with the intent pages, looks with list_artifacts for one of that title, and makes the new private artifact by one publish_files with no url holding every file, index.html and the pictures, at its path, and over a slug it reads the address's current version with get_artifact and publishes the same files to that same address with publish_files, giving the address and the base_version the guide asks for; kind is the artifact type, such as slides, or pages; title is its title; with no slug it goes to a new private address, and with slug, the slug or artifact id of one this action published or artifact-adopt recorded, it goes over that address as its next version, any other slug refused, and a slug or artifact id in the machine file's ProtectedArtifacts, or the built-in ones of the Alice plan deck and the AllAdrift design system, always refused; model is sonnet when left out, or opus or haiku; a run past ArtifactPublishTimeoutMs is ended; each address published is kept with its slug, title, kind, source and time in published-artifacts.json beside nst's machine file, and the address is printed as the last line", 5)]
    public static int Run(TextWriter output, string source, string kind, string title, string slug = "", string model = "")
    {
        model = model.Trim().Length == 0 ? Models[0] : model.Trim().ToLowerInvariant();
        if (!Models.Contains(model)) { output.WriteLine($"nst: model {model} is not one a publish runs on; give {string.Join(", ", Models)}"); return 1; }
        kind = kind.Trim();
        if (!KindShape().IsMatch(kind)) { output.WriteLine($"nst: kind {kind} is not an artifact type; give one word such as slides"); return 1; }
        if (kind == OnePage) kind = Pages;
        title = title.Trim();
        if (title.Length == 0 || title.Contains('\n') || title.Contains('\r') || title.Contains('"')) { output.WriteLine("nst: give the title on one line, with no double quote"); return 1; }
        if (!Path.IsPathFullyQualified(source.Trim())) { output.WriteLine($"nst: source {source} is not a full path"); return 1; }
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Trim()));
        if (!Directory.Exists(root)) { output.WriteLine($"nst: {root} is not a folder"); return 1; }
        var machine = Settings.Machine();
        var guarded = Protected(machine);
        var log = RecordFile();
        if (Records(log) is not { } records) { output.WriteLine($"nst: {log} is not a JSON array of published artifacts; fix it first"); return 1; }
        slug = slug.Trim();
        JsonObject? target = null;
        if (slug.Length > 0)
        {
            if (guarded.Contains(slug)) { output.WriteLine($"nst: {slug} is protected (ProtectedArtifacts), so nothing is published over it"); return 1; }
            target = Target(records, slug);
            if (target is null) { output.WriteLine($"nst: {slug} is not an artifact artifact-publish published or artifact-adopt recorded (records: {log}); only those are published over"); return 1; }
            if (guarded.Contains(Text(target, "slug")) || guarded.Contains(IdOf(Text(target, "url"))))
            {
                output.WriteLine($"nst: {Text(target, "url")} is protected (ProtectedArtifacts), so nothing is published over it");
                return 1;
            }
        }
        var picked = Pick(root);
        // Each page's src="asset:<path>": the file it names must be under the source, else nothing starts; it is uploaded, not published.
        var assets = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var page in picked.Where(Page))
        {
            string body;
            try { body = File.ReadAllText(Path.Combine(root, page.Replace('/', Path.DirectorySeparatorChar))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"nst: {page} could not be read: {e.Message}"); return 1; }
            foreach (Match m in AssetRef().Matches(body))
            {
                var full = Path.GetFullPath(Path.Combine(root, m.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar)));
                var under = Path.GetRelativePath(root, full).Replace('\\', '/');
                if (m.Groups[1].Value.Length == 0 || under.StartsWith("../", StringComparison.Ordinal) || under == ".." || Path.IsPathRooted(under) || !File.Exists(full))
                {
                    output.WriteLine($"nst: {page} names src=\"asset:{m.Groups[1].Value}\", which is no file under {root}; nothing is published");
                    return 1;
                }
                if (!assets.TryGetValue(under, out var pages)) assets[under] = pages = [];
                if (!pages.Contains(page)) pages.Add(page);
            }
        }
        // A page's pictures are published as files at their relative paths: none is uploaded, and nst turns the placeholders itself.
        var flat = Untyped(kind);
        var files = picked.Where(f => flat || !assets.ContainsKey(f)).ToList();
        var inline = flat ? assets.Keys.ToList() : new List<string>();
        if (flat) assets.Clear();
        if (files.Count == 0) { output.WriteLine($"nst: {root} holds no file to publish once README*.md and {IgnoreFile} are left out"); return 1; }
        if (MachineSetup.Engine(machine, sonnet: false) is not { Count: > 0 } program)
        {
            output.WriteLine($"nst needs AgentProgram, claude and any model flags, in this machine's file ({Settings.Value("MachineFile")})");
            return 1;
        }
        var home = AgentPanes.Home(machine, Environment.CurrentDirectory);
        var staging = Path.Combine(home, "tmp", "artifact-publish", DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture));
        try
        {
            foreach (var file in files.Concat(assets.Keys))
            {
                var to = Path.Combine(staging, file.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)), to);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"nst: copying {root} into {staging} failed: {e.Message}"); return 1; }
        output.WriteLine($"nst copied {files.Count} files of {root} into {staging}");
        if (assets.Count > 0) output.WriteLine($"{assets.Count} pictures named by src=\"asset:<path>\" copied there too, to upload with {Upload} and not publish: {string.Join(", ", assets.Keys)}");
        if (flat)
        {
            try
            {
                var turned = Inline(staging, files);
                if (inline.Count > 0 || turned > 0) output.WriteLine($"nst turned {turned} src=\"asset:<path>\" places of the staging pages into relative paths; the {inline.Count} pictures are among the files published: {string.Join(", ", inline)}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"nst: the staging pages' asset: places could not be turned into relative paths: {e.Message}"); return 1; }
        }
        var tool = machine.TryGetValue("ArtifactTool", out var named) && named.Count > 0 && named[0].Trim().Length > 0 ? named[0].Trim() : DefaultTool;
        var url = target is null ? "" : Text(target, "url");
        var aim = target is null ? "" : Text(target, "slug");
        var args = FlagsOf(model, tool, assets.Count > 0, kind);
        var brief = Path.Combine(staging, PromptFile);
        try { File.WriteAllText(brief, Brief(tool, kind, title, staging, files, url, aim, assets), new UTF8Encoding(false)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"nst: {brief} could not be written: {e.Message}"); return 1; }
        var (failed, text, ended) = Converse(output, program[0], staging, args, First(brief), Settings.Positive("ArtifactPublishTimeoutMs"), Ended,
            assets.Count > 0 ? s => Approvable(s, staging, tool) : null);
        var run = Read(text, tool);
        foreach (var call in run.Calls) output.WriteLine($"{tool} call: action {call.Action}{(call.Url.Length > 0 ? $", url {call.Url}" : "")}");
        if (run.Result.Length > 0) { output.WriteLine("its reply:"); foreach (var line in run.Result.ReplaceLineEndings("\n").Split('\n')) output.WriteLine(line); }
        // The staging pages once the run ended: no asset: may stay, and each /_blob/ id put in a placeholder's place came from upload_asset.
        var left = 0;
        foreach (var page in files.Where(Page))
        {
            string[] lines;
            try { lines = File.ReadAllLines(Path.Combine(staging, page.Replace('/', Path.DirectorySeparatorChar))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"nst: staging {page} could not be read: {e.Message}"); left++; continue; }
            for (var i = 0; i < lines.Length; i++)
            {
                var shown = lines[i].Trim().Length > 240 ? lines[i].Trim()[..240] + "..." : lines[i].Trim();
                if (lines[i].Contains("asset:", StringComparison.Ordinal)) { output.WriteLine($"nst: staging {page}:{i + 1} still holds asset: {shown}"); left++; }
                else if (assets.Values.Any(p => p.Contains(page)) && BlobRef().Matches(lines[i]) is { Count: > 0 } blobs)
                {
                    output.WriteLine($"staging {page}:{i + 1}: {shown}");
                    foreach (var id in blobs.Select(b => b.Groups[1].Value).Where(id => !run.Blobs.Contains(id)).Distinct())
                        if (run.Calls.Any(c => c.Action == Upload)) { output.WriteLine($"nst: /_blob/{id} in staging {page}:{i + 1} is no id an {Upload} call returned"); left++; }
                }
            }
        }
        if (assets.Count > 0) output.WriteLine($"{Upload} calls: {run.Calls.Count(c => c.Action == Upload)} for {assets.Count} pictures; ids returned: {(run.Blobs.Count > 0 ? string.Join(", ", run.Blobs) : "none read")}");
        foreach (var line in Refusals(run.Refused, assets.Keys)) output.WriteLine(line);
        if (left > 0) output.WriteLine($"nst: {left} asset placeholders were not replaced by an uploaded /_blob/ id in the staging pages, so this publish counts as failed");
        if (failed is not null) { output.WriteLine($"nst: {failed}"); if (run.Calls.Any(c => c.Action == "publish")) output.WriteLine("a publish call was made before it stopped; look at it on claude.ai"); return 1; }
        if (run.Calls.Count == 0)
        {
            output.WriteLine($"nst: the run made no call of a tool named {tool}, so nothing was published; set ArtifactTool in this machine's file to the name nst artifact-tools shows");
            return 1;
        }
        var publishes = run.Calls.Where(c => c.Action.StartsWith("publish", StringComparison.Ordinal)).ToList();
        if (publishes.Count == 0)
        {
            // A deck of the same title found by list_artifacts is named and nothing made, so the same deck is never published twice.
            if (url.Length == 0 && run.Calls.Any(c => c.Action == "list_artifacts") && !run.Calls.Any(c => c.Action == "create_from_type")
                && Match(AnswerUrl(), run.Result) is { Length: > 0 } there && !guarded.Contains(IdOf(there)))
            {
                output.WriteLine($"nst: an artifact titled {title} is there already, so nothing was made or published; it is not recorded again");
                output.WriteLine(there);
                return 0;
            }
            output.WriteLine("nst: the run made no publish call, so nothing was published");
            return 1;
        }
        // The address a publish is told to go to: over url its id; to a new address, the id create_from_type returned for this run.
        var made = run.Created.Where(id => !guarded.Contains(id)).ToList();
        if (url.Length == 0 && run.Calls.Any(c => c.Action == "create_from_type")) output.WriteLine($"create_from_type made: {(made.Count > 0 ? string.Join(", ", made) : "no id read from its result")}");
        // A page has no create_from_type: its first publish, with no url, makes the artifact, and each later one must name what that result gave.
        var untyped = url.Length == 0 && Server(tool) && Untyped(kind);
        var own = (run.Own ?? []).Where(id => !guarded.Contains(id)).ToList();
        var opening = publishes.FirstOrDefault(c => c.Url.Length == 0);
        if (untyped) output.WriteLine($"the first publish made: {(own.Count > 0 ? string.Join(", ", own) : "no id read from its result")}");
        bool Aimed(Call c) => url.Length > 0
            ? c.Url == url || c.Input.Contains(IdOf(url), StringComparison.Ordinal) || aim.Length > 0 && c.Input.Contains(aim, StringComparison.OrdinalIgnoreCase)
            : untyped ? !guarded.Any(g => c.Input.Contains(g, StringComparison.OrdinalIgnoreCase)) && (ReferenceEquals(c, opening) || own.Any(id => c.Input.Contains(id, StringComparison.Ordinal)))
            : made.Count > 0 ? made.Any(id => c.Input.Contains(id, StringComparison.Ordinal)) && !guarded.Any(g => c.Input.Contains(g, StringComparison.OrdinalIgnoreCase)) : c.Url.Length == 0;
        var stray = publishes.Where(c => !Aimed(c)).Select(c => c.Url.Length == 0 ? "an address not the one asked for" : c.Url).Distinct().ToList();
        var sent = files.Where(f => publishes.Any(c => c.Input.Contains(f, StringComparison.Ordinal) || c.Input.Contains(JsonValue.Create(f).ToJsonString().Trim('"'), StringComparison.Ordinal))).ToList();
        output.WriteLine($"files named in the publish calls: {sent.Count} of {files.Count}");
        foreach (var missing in files.Except(sent)) output.WriteLine($"  not named in any publish call: {missing}");
        if (flat && url.Length > 0 && !publishes.Any(c => c.Input.Contains("base_version", StringComparison.Ordinal))) output.WriteLine("nst: no publish call gave base_version; look at the version on claude.ai");
        if (stray.Count > 0)
        {
            output.WriteLine($"nst: a publish call went to {string.Join(", ", stray)}, not {(url.Length == 0 ? "a new address" : url)}; look at it on claude.ai");
            static string Head(string s) => s.Length > 400 ? s[..400] + "..." : s;
            foreach (var c in publishes.Where(c => !Aimed(c))) output.WriteLine($"  its input: {Head(c.Input)}");
            if (run.Made.Length > 0) output.WriteLine($"  create_from_type's result: {Head(run.Made)}");
        }
        var address = Match(AnswerUrl(), run.Result) is { Length: > 0 } said ? said : run.Urls.LastOrDefault() ?? url;
        if (IdOf(address).Length == 0) { output.WriteLine("nst: the run named no https://claude.ai/artifact/ address, so none is recorded"); return 1; }
        if (guarded.Contains(IdOf(address))) { output.WriteLine($"nst: the run named {address}, a protected artifact; it is not recorded, look at it on claude.ai"); return 1; }
        var named2 = Match(AnswerSlug(), run.Result);
        var found = named2.Length > 0 && !named2.Equals("none", StringComparison.OrdinalIgnoreCase) ? named2 : run.Slugs.LastOrDefault() ?? "";
        var at = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var entry = target ?? new JsonObject();
        if (target is null) records.Add(entry);
        if (found.Length > 0 || target is null) entry["slug"] = found;
        entry["url"] = address;
        entry["title"] = title;
        entry["kind"] = kind;
        entry["source"] = root;
        entry["staging"] = staging;
        entry["at"] = at;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.WriteAllText(log, records.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine, new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"nst: {log} could not be written: {e.Message}"); }
        output.WriteLine($"recorded in {log}: slug {(Text(entry, "slug").Length > 0 ? Text(entry, "slug") : "none returned")}, title {title}, at {at}");
        output.WriteLine(address);
        return stray.Count > 0 || !ended || left > 0 ? 1 : 0;
    }

    /// <summary>The flags of a publish: the model, one prompt read from standard input, every stream event printed, the Artifact tool
    /// with Read and Glob only and those allowed without asking, the folder's project and local settings, no slash command, the rules nst
    /// denies every Claude Code, and the permission mode that refuses whatever no setting allows. The MCP servers stay as Claude Code
    /// loads them, since the claude.ai connectors may be what brings the Artifact tool; a tool named mcp__ goes to the allowed list only.</summary>
    /// <remarks>With pictures to upload, Edit is allowed too, only on paths under the current folder, the staging folder, so the run puts each
    /// /_blob/ id in its page's staging copy and an edit anywhere else stops at a question; the source folder keeps its placeholders.</remarks>
    internal static IReadOnlyList<string> Flags(string model, string tool, bool assets = false) => FlagsOf(model, tool, assets, "");

    /// <summary>The flags of a publish of kind: as Flags, with the server tools that kind may call, a page's holding no type tool.</summary>
    internal static IReadOnlyList<string> FlagsOf(string model, string tool, bool assets, string kind) =>
        Interactive(model, (Server(tool) ? string.Join(',', ToolsOf(kind).Select(t => $"{tool}__{t}")) + ",Read,Glob" : $"{tool},Read,Glob") + (assets && !Untyped(kind) && kind != OnePage ? ",Edit(./**)" : ""));

    /// <summary>The flags of an interactive run: the model, the tools allowed without asking, the folder's project and local settings, no
    /// slash command, the permission mode that asks for any other tool, so a run that reaches for one stops at a question nst sees, and
    /// the rules nst denies every Claude Code, last, since that list takes every argument after it. No --tools: an interactive Claude Code
    /// brings the Artifact tool only with its own tool set, and the asking mode keeps every tool not allowed from running.</summary>
    static IReadOnlyList<string> Interactive(string model, string allowed) =>
    [
        "--model", model, "--allowedTools", allowed, "--setting-sources", "project,local", "--disable-slash-commands",
        "--permission-mode", "default", "--disallowedTools", .. ClaudeEngine.Denied,
    ];

    /// <summary>What the run is asked: the guide first with kind as the intent, then one publish of the staging files at their own paths,
    /// to a new private address or over url alone, and the address and slug as its last two lines. It names no person and no account.</summary>
    internal static string Prompt(string tool, string kind, string title, string staging, IReadOnlyList<string> files, string url, IReadOnlyDictionary<string, List<string>>? assets = null) =>
        Brief(tool, kind, title, staging, files, url, "", assets);

    /// <summary>The brief as Prompt gives it, with slug, the slug of the address at url when its record holds one, named beside the url
    /// for a page's next version. A page's brief names no upload and no Edit: its files, the pictures among them, go out with publish_files.</summary>
    internal static string Brief(string tool, string kind, string title, string staging, IReadOnlyList<string> files, string url, string slug, IReadOnlyDictionary<string, List<string>>? assets = null)
    {
        if (kind == OnePage) kind = Pages;
        if (Untyped(kind)) assets = null;
        var root = staging.Replace('\\', '/').TrimEnd('/') + "/";
        var upload = Server(tool) ? $"{tool}__{Upload}" : $"{tool} with action {Upload}";
        var pictures = new StringBuilder();
        if (assets is { Count: > 0 })
        {
            pictures.AppendLine($"   Before you publish: some pages write a picture as src=\"asset:<path>\", a placeholder that the published page cannot show. For each picture below call {upload} on the artifact you publish to, one call per picture, its files holding that one file {root}<path> alone as its schema asks, never two pictures in one call and never the same picture twice, even when several pages name it, one call after another, and read the /_blob/<32 hex digits> id its result gives.");
            pictures.AppendLine($"   Then, with Edit, in each page listed under that picture, in this folder {root} alone, replace every src=\"asset:<path>\" with src=\"/_blob/<that id>\", nothing else changed. Edit no other file and nothing outside this folder. When an upload fails, such as for a size or count limit, still upload each other picture and replace its placeholders, leave the failed picture's src=\"asset:<path>\" as it is, publish nothing, and say which picture failed with its error word for word. Publish only once no page holds asset:, the pages as you edited them; the pictures themselves are not among the files to publish.");
            foreach (var (path, pages) in assets) pictures.AppendLine($"   - {path}, in {string.Join(", ", pages)}");
        }
        var where = url.Length == 0
            ? "Publish to a new address: give no url. It is private, never public or shared."
            : $"Publish over exactly the url {url}, as its next version, and no other address; it stays private. When publish refuses a file as unread, give that file in overwrite_unread.";
        var text = new StringBuilder();
        text.AppendLine($"nst started you once, in an Orca tab it watches and closes, for one job: publish the files of the folder {root} as a claude.ai artifact of type {kind}. This brief, {PromptFile}, is not one of them.");
        text.AppendLine($"For this run nst gives you the tool {tool} on purpose, with Read and Glob{(assets is { Count: > 0 } ? ", and Edit only on the pages of this folder" : "")}; use no other tool. A line elsewhere saying your only tool is nst does not hold here, since nst itself started this run for this job.");
        var page = Server(tool) && url.Length == 0 && Untyped(kind);
        var again = Server(tool) && url.Length > 0 && Untyped(kind);
        // How a picture goes out with the other files: from disk by its path, as the schema takes a file, never pasted.
        var binary = $"The pictures (png, jpg, gif, webp, svg) are files like the others, published at their own paths, such as img/<name>.png, so the page's relative src finds them: give each the way {tool}__publish_files's own schema and the guide take a file from disk, as its own entry with the path it is published at and its absolute path on disk, its bytes unchanged; read that schema before the call, and never paste a picture's content as text, never leave a picture out and never call any upload tool.";
        // How a page's file is given to publish_files: one entry a file, the path it is published at and its absolute path on disk.
        var entries = $"each given to {tool}__publish_files as its own entry: the path it is published at (the schema's 'as', the file's path under the staging folder {root}) and its absolute path on disk (the staging folder joined with that path), both as the list below prints them for each file, the exact field names read from the tool's schema";
        if (again)
        {
            var named = slug.Length > 0 ? $"{url} (slug {slug})" : url;
            text.AppendLine($"Fill every tool's inputs by their right names as the guide and that tool's own schema give them. The tools of {tool} you may call: {string.Join(", ", PageTools)}; any other one stops this run. A page has no artifact type: never call create_from_type, list_types or describe_type.");
            text.AppendLine($"1. Call {tool}__guide with the intent \"{kind}\" and read how the next version of an HTML page with no artifact type is published to an address that exists, and which base_version it asks for.");
            text.AppendLine($"2. Call {tool}__get_artifact on {named} and read its current version, the one the guide's base_version means.");
            text.AppendLine($"3. Call {tool}__publish_files once, to that same address {named} and no other, as its next version: give the address by its slug or url as the schema asks, base_version the version step 2 read, title \"{title}\", and every file below, index.html and the pictures, unchanged, {entries}, every other field as its schema and the guide ask. Never call it with no address, which would make a new artifact. It stays private, never public or shared.");
            text.AppendLine($"   {binary}");
            text.AppendLine($"   The only artifact you may change is {named}. Read it with list_files, read_file or get_artifact when you need to; never change or publish to any other artifact.");
        }
        else if (page)
        {
            text.AppendLine($"Fill every tool's inputs by their right names as the guide and that tool's own schema give them. The tools of {tool} you may call: {string.Join(", ", PageTools)}; any other one stops this run. A page has no artifact type: never call create_from_type, list_types or describe_type, which would only make an empty artifact of a wrong type.");
            text.AppendLine($"1. Call {tool}__guide with the intent \"{kind}\" and read how an HTML page with no artifact type is published to a new address with its files.");
            text.AppendLine($"2. Call {tool}__list_artifacts. If an artifact titled \"{title}\" is already there, make nothing and publish nothing: reply only the URL: line of its address, the SLUG: line and {Done}, and stop, so the same page is never published twice.");
            text.AppendLine($"3. Make one new private artifact with no type: call {tool}__publish_files once, with no url and no artifact id: title \"{title}\", and every file below, index.html and the pictures, unchanged, {entries}, every other field as its schema and the guide ask. It is private, never public or shared. Read the address and the id its result gives: that artifact alone is the one this run may change.");
            text.AppendLine($"   {binary}");
            text.AppendLine($"   The only artifact you may change is the one step 3 made. Read it with list_files, read_file or get_artifact when you need to; never change or publish to any other artifact.");
        }
        else if (Server(tool) && url.Length == 0)
        {
            text.AppendLine($"Fill every tool's inputs by their right names as the guide and that tool's own schema give them. The tools of {tool} you may call: {string.Join(", ", ServerTools)}; any other one stops this run.");
            text.AppendLine($"1. Call {tool}__guide with the intent \"{kind}\" and read how a {kind} artifact is made and its files published.");
            text.AppendLine($"2. Call {tool}__list_artifacts. If an artifact of type {kind} titled \"{title}\" is already there, make nothing and publish nothing: reply only the URL: line of its address, the SLUG: line and {Done}, and stop, so the same deck is never published twice.");
            text.AppendLine($"3. Call {tool}__list_types and find the account's type for {kind} (such as Slides); call {tool}__describe_type on it when the guide asks.");
            text.AppendLine($"4. Call {tool}__create_from_type once with that type, to make one new private artifact titled \"{title}\", never public or shared. The type gives its own files, such as artifact-type/*, index.html and SKILL.md.");
            text.Append(pictures);
            text.AppendLine($"5. Publish to that new artifact, by the id create_from_type returned, with {tool}__publish_version or {tool}__publish_files as the guide says: root \"{root}\" and the files below, each at the path it has under that root, unchanged, on top of the type's files. Delete or replace none of the type's files.");
            text.AppendLine($"   The only artifact you may change is the one this run made with create_from_type. Read it with list_files, read_file or get_artifact when you need to; never change or publish to any other artifact.");
        }
        else if (Server(tool))
        {
            text.AppendLine($"1. Call {tool}__guide for the artifact type \"{kind}\", its fields as its schema asks, and read how the files of a {kind} artifact are published.");
            text.Append(pictures);
            text.AppendLine($"2. Publish with {tool}__publish_version, or {tool}__publish_files when the guide says so, once: root \"{root}\", title \"{title}\", and the files below, each at the path it has under that root, unchanged, every other field as its schema and the guide ask. {where} Delete or replace none of the files already there that are not below. The only artifact you may change is that url's.");
        }
        else
        {
            text.AppendLine($"1. Call {tool} with action guide and intent \"{kind}\", and read how the files of a {kind} artifact are published.");
            text.Append(pictures);
            text.AppendLine($"2. Call {tool} with action publish, root \"{root}\", title \"{title}\", and the files below, each at the path it has under that root, unchanged, with file_path and any other field as the guide asks. {where}");
        }
        text.AppendLine(Server(tool) && url.Length == 0 ? "   Never read or publish to any other artifact; list_artifacts is only for step 2. The files:" : "   Never read, list or publish to any other artifact. The files:");
        // A page's list gives both paths of each file for the run to copy; every other kind's list stays the path alone.
        foreach (var file in files) text.AppendLine(page || again ? $"   - publish at: {file.Replace('\\', '/')} | on disk: {root}{file.Replace('\\', '/')}" : $"   - {file}");
        text.AppendLine($"{(page || again ? 4 : Server(tool) && url.Length == 0 ? 6 : 3)}. Do nothing else. In your reply list every path you published, one a line, then end it with these two lines, filled from what {(page || again ? "" : "create_from_type and ")}publish returned:");
        text.AppendLine("URL: https://claude.ai/artifact/<id>");
        text.AppendLine("SLUG: <the slug publish returned, or none>");
        text.AppendLine(Done);
        text.AppendLine($"If you hold no tool named {tool}, call nothing and reply only these two lines: NO TOOL, then {Done}");
        return text.ToString();
    }

    /// <summary>Runs program once in folder with args and prompt on its standard input, ended after limit ms: whether it ended, its exit
    /// code (null when it did not start, errors then saying why), its standard output and its standard error.</summary>
    static (string? Failed, string Transcript, bool Ended) Converse(TextWriter output, string program, string folder, IReadOnlyList<string> flags, string first, int limit, Func<string, bool> done, Func<string, string?>? approve = null)
    {
        var answered = "";
        var orca = OrcaCli.Of(Settings.Machine());
        var id = Guid.NewGuid().ToString();
        string place, line;
        try
        {
            place = OrcaPlaces.Of(orca, folder);
            var env = string.Concat(ClaudeEngine.Variables.Select(v => $"$env:{v.Key}='{v.Value.Replace("'", "''", StringComparison.Ordinal)}'; "));
            // The first input goes first: --disallowedTools, last among the flags, takes every argument after it.
            line = env + AgentPanes.Line("powershell", [program, first, "--session-id", id, .. flags], folder);
        }
        catch (InvalidOperationException e) { return ($"no tab opened: {e.Message}", "", false); }
        string handle;
        try
        {
            var created = orca.Call("terminal", "create", "--worktree", "path:" + OrcaPlaces.Slash(place), "--title", TabTitle, "--command", line, "--shell", "powershell.exe");
            handle = created["terminal"] is JsonObject t ? OrcaCli.Text(t, "handle") : "";
        }
        catch (InvalidOperationException e) { return ($"no tab opened: {e.Message}", "", false); }
        if (handle.Length == 0) return ("no tab opened: orca terminal create named no terminal", "", false);
        output.WriteLine($"nst opened Orca tab {TabTitle} ({handle}) in {place}, running {program} interactive in {folder} on session {id}, with {string.Join(' ', flags.Select(Shown))}");
        output.WriteLine($"its first input: {first}");
        var text = "";
        var screen = "";
        var watch = Stopwatch.StartNew();
        try
        {
            while (watch.ElapsedMilliseconds < limit)
            {
                Thread.Sleep(PollMs);
                if (TranscriptOf(id) is { } file) { text = Shared(file); if (done(text)) { output.WriteLine($"its transcript: {file}"); return (null, text, true); } }
                string status;
                try
                {
                    var read = orca.Call("terminal", "read", "--terminal", handle, "--screen");
                    var shown = read["terminal"] as JsonObject ?? [];
                    status = OrcaCli.Text(shown, "status");
                    screen = string.Join('\n', (shown["tail"] as JsonArray ?? []).Select(l => l is JsonValue v && v.TryGetValue<string>(out var s) ? s.TrimEnd() : "")).Trim();
                }
                catch (InvalidOperationException e) { return ($"the tab could not be read: {e.Message}", text, false); }
                if (Asking().IsMatch(screen) && approve?.Invoke(screen) is { Length: > 0 } pending)
                {
                    // A question nst itself may answer, read from the screen: the transcript holds no tool_use while the question stands.
                    if (pending != answered)
                    {
                        try { orca.Call("terminal", "send", "--terminal", handle, "--text", "1"); }
                        catch (InvalidOperationException e) { return ($"the question of {pending} could not be answered: {e.Message}", text, false); }
                        output.WriteLine($"nst answered Yes to the question on the screen, {pending}, an upload of a picture of {folder} alone");
                        answered = pending;
                    }
                    continue;
                }
                if (Asking().IsMatch(screen)) return ($"claude stopped at a question, so nothing more runs; the tab shows:\n{screen}", text, false);
                if (status == "exited") return ($"the tab's terminal exited before the turn ended; it showed:\n{screen}", text, false);
            }
            return ($"the turn did not end within {limit} ms (ArtifactPublishTimeoutMs); the tab shows:\n{screen}", text, false);
        }
        finally
        {
            try { orca.Call("terminal", "close", "--terminal", handle, "--tab"); output.WriteLine($"nst closed the tab {handle}"); }
            catch (InvalidOperationException e) { output.WriteLine($"nst could not close the tab {handle}: {e.Message}"); }
        }
    }

    /// <summary>The extensions of the pictures an upload nst answers Yes to may name.</summary>
    static readonly string[] Pictures = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg"];

    /// <summary>The question Claude Code's screen shows, as one line, when it is one nst answers Yes to by itself: a call of the server
    /// tool's upload_asset, which Claude Code asks about though it is allowed, whose every path value, its wrapped lines joined, is a
    /// picture file under folder; null for any other question, so it still stops the run.</summary>
    /// <remarks>Claude Code v2.1 asks before this tool whatever --allowedTools says, offering only Yes and No, so no allow rule ends the
    /// question. The screen is read, as the question is drawn: the last Tool use line before the last Do you want to proceed line, then
    /// the call's header, the tool's title (Claude Artifacts — Upload files to this artifact Tool: (MCP)) or its name upload_asset, which
    /// must name the server and (MCP), then its inputs up to the About the line. Each input line is taken without the box's edges and its
    /// spaces at either end, dashed rules dropped, and the lines are joined with nothing between them, as a long path is wrapped
    /// mid-word.</remarks>
    internal static string? Approvable(string screen, string folder, string tool)
    {
        if (!Server(tool)) return null;
        var server = tool[5..];
        var lines = screen.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim().Trim('│', '|', '╭', '╮', '╰', '╯').Trim()).ToList();
        var ask = lines.FindLastIndex(l => l.Contains("Do you want to proceed", StringComparison.OrdinalIgnoreCase));
        if (ask < 2) return null;
        // Claude Code draws the question as a Tool use line, the call's header (the tool's title, such as Claude Artifacts — Upload files
        // to this artifact Tool: (MCP), or server - upload_asset(...)), its inputs between dashed rules, then About the ... and its description.
        // A question taller than the screen has its top scrolled off, the Tool use line first, as six pictures in one call did (order
        // 248): then the header is the last line before the question that names the upload's title with Tool, and the inputs after it
        // are all on the screen still; with no such line nothing is answered.
        var use = lines.FindLastIndex(ask - 1, l => l == "Tool use");
        var head = use < 0 ? -1 : lines.FindIndex(use + 1, l => l.Length > 0);
        if (use >= 0 && (head < 0 || head >= ask || !Header(lines[head], server))) return null;
        // Another question's own header on the screen, such as Bash command, means it is not the upload's, so no title line stands in.
        if (use < 0 && !lines.Take(ask).Any(l => OtherHeads.Contains(l))) head = lines.FindLastIndex(ask - 1, l => TitleLine().IsMatch(l));
        if (head >= 0 && !lines[head].Contains("(MCP)", StringComparison.Ordinal) && !(head + 1 < ask && lines[head + 1].StartsWith("(MCP)", StringComparison.Ordinal))) head = -1;
        if (head < 0) return null;
        var header = lines[head];
        var about = lines.FindIndex(head + 1, ask - head - 1, l => l.StartsWith("About the", StringComparison.Ordinal));
        var end = about < 0 ? ask : about;
        var call = string.Concat(lines.Skip(head + 1).Take(end - head - 1).Where(l => !DashLine().IsMatch(l)));
        // Another tool's name among the inputs means the question is not the upload's alone.
        if (OtherTool().IsMatch(call)) return null;
        var paths = ScreenPath().Matches(call).Select(m => m.Groups[1].Value.Replace("\\\\", "\\", StringComparison.Ordinal).Replace("\\\"", "\"", StringComparison.Ordinal)).ToList();
        if (paths.Count == 0) return null;
        var inside = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        foreach (var path in paths)
        {
            string full;
            try { full = Path.GetFullPath(Path.IsPathFullyQualified(path) ? path : Path.Combine(folder, path)); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
            if (!full.StartsWith(inside, StringComparison.OrdinalIgnoreCase) || !File.Exists(full) || !Pictures.Contains(Path.GetExtension(full).ToLowerInvariant())) return null;
        }
        return header + " " + call;
    }

    /// <summary>The headers Claude Code draws over the questions of its own tools, which an upload's question never shows.</summary>
    static readonly string[] OtherHeads = ["Bash command", "Edit file", "Create file", "Write file", "Read file", "Fetch", "Web Search", "Notebook edit"];

    /// <summary>Whether line is the header of an upload's question: it names the server, the upload by its name or title, and (MCP).</summary>
    static bool Header(string line, string server) =>
        (line.Contains(server, StringComparison.OrdinalIgnoreCase) || line.Contains(server.Replace('-', ' '), StringComparison.OrdinalIgnoreCase))
        && (line.Contains(Upload, StringComparison.Ordinal) || UploadTitle().IsMatch(line)) && line.Contains("(MCP)", StringComparison.Ordinal);

    /// <summary>The title Claude Code shows for the claude-artifacts upload tool in its question, Upload files to this artifact.</summary>
    [GeneratedRegex(@"\bUpload files to this artifact\b", RegexOptions.CultureInvariant)]
    private static partial Regex UploadTitle();

    /// <summary>The header line of the upload's question with its start cut or wrapped away, as ... Upload files to this artifact Tool: (MCP):
    /// the title, then Tool, and no other text after it but (MCP).</summary>
    [GeneratedRegex(@"\bUpload files to this artifact\s+Tool:?\s*(?:\(MCP\))?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TitleLine();

    /// <summary>A line of a question that is only a rule, dashes of any kind.</summary>
    [GeneratedRegex(@"^[\s─━╌╍┄┅┈┉\-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex DashLine();

    /// <summary>A path value in the call a question shows, path: "..." or "path": "...", file_path and local_path too.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:file_path|local_path|path)""?\s*[:=]\s*""((?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant)]
    private static partial Regex ScreenPath();

    /// <summary>The name of a tool other than an upload, as a question's block would show one: Bash, Edit, Write, Read or another call.</summary>
    [GeneratedRegex(@"\b(?:Bash|Edit|Write|Read|WebFetch|NotebookEdit|delete_\w+|publish_\w+|db_\w+)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex OtherTool();

    /// <summary>One line per refused upload: the picture its input named, of pictures, and the limit its error states, a size or a count,
    /// or the error's words whole when they state no number of one; its placeholder stays, so the publish counts as failed.</summary>
    internal static IEnumerable<string> Refusals(IEnumerable<(string Input, string Error)> refused, IEnumerable<string> pictures)
    {
        foreach (var (input, error) in refused)
        {
            static string Json(string s) => JsonValue.Create(s).ToJsonString().Trim('"');
            var picture = pictures.FirstOrDefault(p => input.Contains(p, StringComparison.Ordinal) || input.Contains(Json(p), StringComparison.Ordinal))
                ?? pictures.FirstOrDefault(p => input.Contains(Json(Path.GetFileName(p)), StringComparison.Ordinal) || input.Contains(Path.GetFileName(p), StringComparison.Ordinal))
                ?? (input.Length > 200 ? input[..200] + "..." : input);
            var limits = LimitIn().Matches(error).Select(m => m.Value.Trim()).Distinct().ToList();
            var words = error.ReplaceLineEndings(" ").Trim();
            yield return limits.Count > 0
                ? $"nst: {Upload} refused {picture}: limit {string.Join(", ", limits)}; its placeholder stays, so this publish fails"
                : $"nst: {Upload} refused {picture}: {(words.Length > 0 ? words : "no error text")}; its placeholder stays, so this publish fails";
        }
    }

    /// <summary>A limit an upload's error states: a size such as 2 MB or 5242880 bytes, or a count such as 4 files.</summary>
    [GeneratedRegex(@"\b\d+(?:[.,]\d+)?\s*(?:[KMGT]i?B|bytes?|files?|images?|assets?|pictures?)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LimitIn();

    /// <summary>The text of a tool result's content, a string or text parts, on one line.</summary>
    static string ResultText(JsonNode? content) =>
        content is JsonValue v && v.TryGetValue<string>(out var s) ? s
        : content is JsonArray parts ? string.Join(' ', parts.OfType<JsonObject>().Select(p => Text(p, "text")).Where(t => t.Length > 0))
        : content?.ToJsonString() ?? "";

    /// <summary>The one line typed first: read the brief at file and do it, with no double quote, which the shell line refuses.</summary>
    static string First(string file) => $"Read the file {file.Replace('\\', '/')} and do exactly what it says.";

    /// <summary>Whether a transcript holds the end of the run's turn: an assistant reply with the line Done, or one that ended the turn.</summary>
    static bool Ended(string transcript)
    {
        foreach (var line in transcript.ReplaceLineEndings("\n").Split('\n'))
        {
            JsonNode? node;
            try { node = line.Trim().Length == 0 ? null : JsonNode.Parse(line); }
            catch (JsonException) { continue; }
            if (node is not JsonObject item || Text(item, "type") != "assistant" || item["message"] is not JsonObject message) continue;
            if (Text(message, "stop_reason") == "end_turn") return true;
            if (message["content"] is JsonArray content && content.OfType<JsonObject>().Any(p => Text(p, "type") == "text" && DoneLine().IsMatch(Text(p, "text")))) return true;
        }
        return false;
    }

    /// <summary>The transcript Claude Code writes for session id, under its config folder's projects, or null while there is none.</summary>
    static string? TranscriptOf(string id)
    {
        var config = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } given ? given
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        var projects = Path.Combine(config, "projects");
        if (!Directory.Exists(projects)) return null;
        try { return Directory.EnumerateFiles(projects, id + ".jsonl", SearchOption.AllDirectories).FirstOrDefault(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A file's text while another process still writes it, or empty when it cannot be read.</summary>
    static string Shared(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>One call of the Artifact tool the run made: its action and the url it named, empty when none.</summary>
    sealed record Call(string Action, string Url, string Input);

    /// <summary>What a run's stream shows: the tools it loaded, the Artifact calls it made, the artifact addresses and slugs their results
    /// named, and its final reply.</summary>
    sealed record Seen(List<string> Loaded, List<Call> Calls, List<string> Urls, List<string> Slugs, List<string> Created, List<string> Blobs, List<(string Input, string Error)> Refused, string Result, string Made = "", List<string>? Own = null);

    /// <summary>Reads the stream-json lines of a run: the init event's tools, each tool_use of tool, the addresses and slugs in the
    /// results of those calls, and the result event's text.</summary>
    static Seen Read(string text, string tool)
    {
        var seen = new Seen([], [], [], [], [], [], [], "");
        var ours = new Dictionary<string, string>(StringComparer.Ordinal);
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        var own = new List<string>();
        var result = "";
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            JsonNode? node;
            try { node = line.Trim().Length == 0 ? null : JsonNode.Parse(line); }
            catch (JsonException) { continue; }
            if (node is not JsonObject item) continue;
            var type = Text(item, "type");
            if (type == "system" && Text(item, "subtype") == "init" && item["tools"] is JsonArray tools)
                seen.Loaded.AddRange(tools.Select(t => t?.GetValueKind() == JsonValueKind.String ? t.GetValue<string>() : "").Where(t => t.Length > 0));
            else if (type == "result") result = Text(item, "result");
            else if (item["message"]?["content"] is JsonArray content)
                foreach (var part in content.OfType<JsonObject>())
                {
                    // An interactive transcript has no result event: the reply is the last text the assistant wrote.
                    if (type == "assistant" && Text(part, "type") == "text" && Text(part, "text").Trim().Length > 0) result = Text(part, "text");
                    else if (Text(part, "type") == "tool_use" && Of(Text(part, "name"), tool) is { } action)
                    {
                        var input = part["input"] as JsonObject;
                        var given = input?.ToJsonString() ?? "";
                        var named = input is not null && Text(input, "url") is { Length: > 0 } u ? u : ArtifactUrl().Match(given).Value;
                        var called = action.Length > 0 ? action : input is null ? "" : Text(input, "action");
                        ours[Text(part, "id")] = called;
                        inputs[Text(part, "id")] = given;
                        seen.Calls.Add(new Call(called, named, given));
                    }
                    else if (Text(part, "type") == "tool_result" && ours.TryGetValue(Text(part, "tool_use_id"), out var of))
                    {
                        // An upload's result names the /_blob/ id of the picture it uploaded, as /_blob/<id> or the bare 32 hex digits.
                        if (of == Upload)
                        {
                            var got = part["content"]?.ToJsonString() ?? "";
                            var ids = BlobRef().Matches(got).Select(m => m.Groups[1].Value).Concat(BlobBare().Matches(got).Select(m => m.Value));
                            var any = false;
                            foreach (var blob in ids) { any = true; if (!seen.Blobs.Contains(blob)) seen.Blobs.Add(blob); }
                            // A refused upload, such as one over a size or count limit, is kept with its input and its error's words.
                            if (!any || part["is_error"] is JsonValue e && e.TryGetValue<bool>(out var bad) && bad)
                                seen.Refused.Add((inputs.GetValueOrDefault(Text(part, "tool_use_id"), ""), ResultText(part["content"])));
                            continue;
                        }
                        // Only the results of the calls that make or publish name this run's own artifact; a list names others too.
                        if (!OwnResults.Contains(of)) continue;
                        var said = part["content"]?.ToJsonString() ?? "";
                        seen.Urls.AddRange(ArtifactUrl().Matches(said).Select(m => m.Value));
                        seen.Slugs.AddRange(SlugIn().Matches(said).Select(m => m.Groups[1].Value));
                        // What a publish's result names its artifact by: its address's id and its slug, which a page's next publish goes to.
                        if (of.StartsWith("publish", StringComparison.Ordinal))
                            own.AddRange(ArtifactUrl().Matches(said).Select(m => m.Groups[1].Value).Concat(Uuid().Matches(said).Select(m => m.Value)).Where(id => !own.Contains(id)).Distinct().ToList());
                        if (of == "create_from_type")
                            seen.Created.AddRange(ArtifactUrl().Matches(said).Select(m => m.Groups[1].Value)
                                .Concat(IdIn().Matches(said).Select(m => m.Groups[1].Value))
                                // A publish may name the artifact it made by the slug create_from_type returned, as upload_asset does.
                                .Concat(SlugIn().Matches(said).Select(m => m.Groups[1].Value))
                                .Concat(Uuid().Matches(said).Select(m => m.Value)).Distinct());
                        if (of == "create_from_type") seen = seen with { Made = seen.Made + said };
                    }
                }
        }
        return seen with { Result = result.Trim(), Own = own };
    }

    /// <summary>The files of root to publish, as paths under it with / between folders: every file but the .git folder's, the ignore
    /// file itself, each README*.md and each path a line of the ignore file names.</summary>
    static List<string> Pick(string root)
    {
        var ignore = Path.Combine(root, IgnoreFile);
        var rules = (File.Exists(ignore) ? File.ReadAllLines(ignore) : Array.Empty<string>())
            .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(Rule).ToList();
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(p => !p.StartsWith(".git/", StringComparison.Ordinal) && p != IgnoreFile && !Readme().IsMatch(p.Split('/')[^1]))
            .Where(p => !rules.Any(r => r(p)))
            .Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>A line of the ignore file as a test of a path: one with no / names a file or folder name anywhere, one with a / a path
    /// from the root, one ending in / a folder and everything under it; * matches within a name, ** across folders, ? one character.</summary>
    static Func<string, bool> Rule(string line)
    {
        var folder = line.EndsWith('/');
        var body = line.Trim('/');
        var anywhere = !body.Contains('/');
        var pattern = new StringBuilder(anywhere ? "(^|/)" : "^");
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] == '*' && i + 1 < body.Length && body[i + 1] == '*') { pattern.Append(".*"); i++; }
            else if (body[i] == '*') pattern.Append("[^/]*");
            else if (body[i] == '?') pattern.Append("[^/]");
            else pattern.Append(Regex.Escape(body[i].ToString()));
        }
        pattern.Append(folder ? "/" : "($|/)");
        var regex = new Regex(pattern.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return regex.IsMatch;
    }

    /// <summary>Turns each src="asset:<path>" of the pages among files, in the staging folder alone, into src="<the picture's path
    /// relative to that page>", so a page shows a picture published as a file beside it; how many places it turned.</summary>
    internal static int Inline(string staging, IEnumerable<string> files)
    {
        var turned = 0;
        foreach (var page in files.Where(Page))
        {
            var file = Path.Combine(staging, page.Replace('/', Path.DirectorySeparatorChar));
            var bytes = File.ReadAllBytes(file);
            var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            var body = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            var from = Path.GetDirectoryName(Path.GetFullPath(file))!;
            var count = 0;
            var next = AssetRef().Replace(body, m =>
            {
                count++;
                var full = Path.GetFullPath(Path.Combine(staging, m.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar)));
                return "src=\"" + Path.GetRelativePath(from, full).Replace('\\', '/') + "\"";
            });
            if (count == 0) continue;
            File.WriteAllText(file, next, new UTF8Encoding(bom));
            turned += count;
        }
        return turned;
    }

    /// <summary>The record of the address slug names, by its slug or its artifact id, the last one when several, or null.</summary>
    static JsonObject? Target(JsonArray records, string slug) =>
        records.OfType<JsonObject>().LastOrDefault(r => string.Equals(Text(r, "slug"), slug, StringComparison.OrdinalIgnoreCase)
            || string.Equals(IdOf(Text(r, "url")), slug, StringComparison.Ordinal));

    /// <summary>Whether the record file log holds an address slug names, so artifact-publish takes it for a next version.</summary>
    internal static bool Takes(string log, string slug) => Records(log) is { } records && Target(records, slug.Trim()) is not null;

    [NstAction("artifact-adopt", "record in published-artifacts.json, beside nst's machine file, an address published outside artifact-publish, such as by skim, so artifact-publish takes its slug for a next version: an adopted address is one the owner's side published and asked nst to carry on; it publishes and reads nothing on claude.ai; slug is the artifact's slug, a UUID; url is its address, https://claude.ai/artifact/<id> and nothing more; title is its title, on one line; kind is its artifact type, such as pages or slides; source, a full path, is the folder it was published from; by is who published it, such as skim; the record keeps them with the time and that it was adopted; refused for a slug or artifact id in the machine file's ProtectedArtifacts or the built-in ones of the Alice plan deck and the AllAdrift design system, and for a url of any other shape; a slug or address already recorded is said so and nothing written, ending 0", 6)]
    public static int Adopt(TextWriter output, string slug, string url, string title, string kind, string source, string by) =>
        Keep(output, RecordFile(), Protected(Settings.Machine()), slug, url, title, kind, source, by);

    /// <summary>Adopt on the record file log with guarded, the protected slugs and ids beside the built-in ones.</summary>
    internal static int Keep(TextWriter output, string log, IEnumerable<string> guarded, string slug, string url, string title, string kind, string source, string by)
    {
        var set = new HashSet<string>(BuiltInProtected.Concat(guarded), StringComparer.OrdinalIgnoreCase);
        slug = slug.Trim(); url = url.Trim(); title = title.Trim(); kind = kind.Trim(); by = by.Trim();
        if (!AdoptUrl().IsMatch(url)) { output.WriteLine($"nst: url {url} is not https://claude.ai/artifact/<id>; nothing is recorded"); return 1; }
        if (!WholeUuid().IsMatch(slug)) { output.WriteLine($"nst: slug {slug} is not an artifact's slug, a UUID; nothing is recorded"); return 1; }
        if (set.Contains(slug) || set.Contains(IdOf(url))) { output.WriteLine($"nst: {(set.Contains(slug) ? slug : url)} is protected (ProtectedArtifacts), so it is not adopted and nothing is published over it"); return 1; }
        if (title.Length == 0 || title.Contains('\n') || title.Contains('\r') || title.Contains('"')) { output.WriteLine("nst: give the title on one line, with no double quote"); return 1; }
        if (!KindShape().IsMatch(kind)) { output.WriteLine($"nst: kind {kind} is not an artifact type; give one word such as pages or slides"); return 1; }
        if (kind == OnePage) kind = Pages;
        if (!Path.IsPathFullyQualified(source.Trim())) { output.WriteLine($"nst: source {source} is not a full path"); return 1; }
        if (by.Length == 0 || by.Contains('\n') || by.Contains('\r')) { output.WriteLine("nst: give by, who published it, on one line"); return 1; }
        if (Records(log) is not { } records) { output.WriteLine($"nst: {log} is not a JSON array of published artifacts; fix it first"); return 1; }
        if ((Target(records, slug) ?? Target(records, IdOf(url))) is { } there)
        {
            output.WriteLine($"nst: {slug} is recorded already in {log}, as {Text(there, "url")} titled {Text(there, "title")}; nothing is written");
            return 0;
        }
        var at = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        records.Add(new JsonObject
        {
            ["slug"] = slug, ["url"] = url, ["title"] = title, ["kind"] = kind,
            ["source"] = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Trim())), ["at"] = at, ["by"] = by, ["adopted"] = at,
        });
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.WriteAllText(log, records.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine, new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"nst: {log} could not be written: {e.Message}"); return 1; }
        output.WriteLine($"adopted in {log}: slug {slug}, title {title}, kind {kind}, published by {by}, at {at}; artifact-publish now takes this slug for a next version");
        output.WriteLine(url);
        return 0;
    }

    /// <summary>An artifact's address and nothing more.</summary>
    [GeneratedRegex(@"^https://claude\.ai/artifact/[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AdoptUrl();

    /// <summary>A text that is one UUID whole.</summary>
    [GeneratedRegex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex WholeUuid();

    /// <summary>The slugs and artifact ids never published over: the built-in ones and the machine file's ProtectedArtifacts.</summary>
    static HashSet<string> Protected(IReadOnlyDictionary<string, IReadOnlyList<string>> machine)
    {
        var set = new HashSet<string>(BuiltInProtected, StringComparer.OrdinalIgnoreCase);
        if (machine.TryGetValue("ProtectedArtifacts", out var listed))
            foreach (var one in listed.Select(l => l.Trim()).Where(l => l.Length > 0)) set.Add(IdOf(one) is { Length: > 0 } id ? id : one);
        return set;
    }

    /// <summary>The record of the addresses this action published, beside nst's machine file.</summary>
    static string RecordFile() => Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "published-artifacts.json");

    /// <summary>The records in file, empty when it is missing, or null when it holds something other than a JSON array.</summary>
    static JsonArray? Records(string file)
    {
        if (!File.Exists(file)) return new JsonArray();
        try { return JsonNode.Parse(File.ReadAllText(file)) as JsonArray; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The artifact id of a claude.ai artifact address, or empty when text is none.</summary>
    static string IdOf(string text) => ArtifactUrl().Match(text) is { Success: true } m ? m.Groups[1].Value : "";

    /// <summary>The first group of pattern in text, or empty.</summary>
    static string Match(Regex pattern, string text) => pattern.Matches(text).LastOrDefault() is { } m ? m.Groups[1].Value.Trim() : "";

    /// <summary>The string at key of item, or empty when it is missing or not a string.</summary>
    static string Text(JsonObject item, string key) =>
        item[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : "";

    /// <summary>An argument as the run's line shows it, quoted when it holds a space or is empty.</summary>
    static string Shown(string arg) => arg.Length == 0 || arg.Any(char.IsWhiteSpace) ? $"\"{arg}\"" : arg;

    [GeneratedRegex("^[a-z][a-z0-9-]{0,39}$")]
    private static partial Regex KindShape();

    [GeneratedRegex(@"https://claude\.ai/artifact/([A-Za-z0-9_-]+)")]
    private static partial Regex ArtifactUrl();

    [GeneratedRegex(@"(?m)^\s*URL:\s*(https://claude\.ai/artifact/[A-Za-z0-9_-]+)")]
    private static partial Regex AnswerUrl();

    [GeneratedRegex(@"""(?:artifact_?[iI]d|id)\\?""\s*:\s*\\?""([A-Za-z0-9_-]{8,})")]
    private static partial Regex IdIn();

    [GeneratedRegex(@"(?m)^\s*SLUG:\s*(\S+)")]
    private static partial Regex AnswerSlug();

    [GeneratedRegex(@"slug\\?""?\s*[:=]\s*\\?""?([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})")]
    private static partial Regex SlugIn();

    /// <summary>A UUID, the shape of an artifact's slug.</summary>
    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.CultureInvariant)]
    private static partial Regex Uuid();

    [GeneratedRegex(@"(?m)^\s*NST-DONE\s*$")]
    private static partial Regex DoneLine();

    /// <summary>What Claude Code's screen shows when it waits on a person: a permission question, the folder trust question, or a choice.</summary>
    [GeneratedRegex(@"Do you want to|Do you trust|Would you like to|don't ask again|Esc to cancel", RegexOptions.IgnoreCase)]
    private static partial Regex Asking();

    [GeneratedRegex(@"^README.*\.md$", RegexOptions.IgnoreCase)]
    private static partial Regex Readme();
}
