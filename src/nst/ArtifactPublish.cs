using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Publishes a folder, such as a Claude Slides deck, as a private claude.ai artifact through Claude Code's Artifact tool,
/// which no nst session holds: it copies the folder into a staging folder under Home's tmp and runs Claude Code there once,
/// non-interactive, given that tool alone with Read and Glob, so a deck whose source is done can be published through one nst action.</summary>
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
    const string DefaultTool = "Artifact";

    /// <summary>The file in the source folder whose lines name the paths left out of a publish.</summary>
    const string IgnoreFile = ".artifactignore";

    /// <summary>How long the output of a run that ended may still take to arrive.</summary>
    const int DrainMs = 5000;

    [NstAction("artifact-publish", "publish a folder as a private claude.ai artifact, such as a Claude Slides deck, through Claude Code's Artifact tool, which no nst session holds: source, a full path, is the folder whose files are published at their paths under it, such as a deck's deck.json, deck.css, slides/ and ds/, with every README*.md, the .git folder and each path a line of the folder's .artifactignore names left out (a glob: * within a folder, ** across folders, a line ending in / a folder, # a comment); the files are copied into a new staging folder under Home's tmp/artifact-publish, and Claude Code runs there once, non-interactive, with the variables and denied rules nst gives every Claude Code it starts and only the Artifact tool, the machine file's ArtifactTool or Artifact when left out, with Read and Glob, asked to call its guide with kind as the intent and then publish the staging files; kind is the artifact type, such as slides; title is its title; with no slug it goes to a new private address, and with slug, the slug or artifact id of one this action published, it goes over that address as its next version, any other slug refused, and a slug or artifact id in the machine file's ProtectedArtifacts, or the built-in ones of the Alice plan deck and the AllAdrift design system, always refused; model is sonnet when left out, or opus or haiku; a run past ArtifactPublishTimeoutMs is ended; each address published is kept with its slug, title, kind, source and time in published-artifacts.json beside nst's machine file, and the address is printed as the last line", 5)]
    public static int Run(TextWriter output, string source, string kind, string title, string slug = "", string model = "")
    {
        model = model.Trim().Length == 0 ? Models[0] : model.Trim().ToLowerInvariant();
        if (!Models.Contains(model)) { output.WriteLine($"nst: model {model} is not one a publish runs on; give {string.Join(", ", Models)}"); return 1; }
        kind = kind.Trim();
        if (!KindShape().IsMatch(kind)) { output.WriteLine($"nst: kind {kind} is not an artifact type; give one word such as slides"); return 1; }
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
            target = records.OfType<JsonObject>().LastOrDefault(r => string.Equals(Text(r, "slug"), slug, StringComparison.OrdinalIgnoreCase)
                || string.Equals(IdOf(Text(r, "url")), slug, StringComparison.Ordinal));
            if (target is null) { output.WriteLine($"nst: {slug} is not an artifact artifact-publish published (records: {log}); only those are published over"); return 1; }
            if (guarded.Contains(Text(target, "slug")) || guarded.Contains(IdOf(Text(target, "url"))))
            {
                output.WriteLine($"nst: {Text(target, "url")} is protected (ProtectedArtifacts), so nothing is published over it");
                return 1;
            }
        }
        var files = Pick(root);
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
            foreach (var file in files)
            {
                var to = Path.Combine(staging, file.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)), to);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine($"nst: copying {root} into {staging} failed: {e.Message}"); return 1; }
        output.WriteLine($"nst copied {files.Count} files of {root} into {staging}");
        var tool = machine.TryGetValue("ArtifactTool", out var named) && named.Count > 0 && named[0].Trim().Length > 0 ? named[0].Trim() : DefaultTool;
        var url = target is null ? "" : Text(target, "url");
        var args = Flags(model, tool);
        var (ended, code, text, errors) = Start(program[0], staging, args, Prompt(tool, kind, title, staging, files, url), Settings.Positive("ArtifactPublishTimeoutMs"));
        if (code is null) { output.WriteLine($"nst: {program[0]} cannot start: {errors}"); return 1; }
        output.WriteLine($"nst ran {program[0]} {string.Join(' ', args.Select(Shown))} in {staging}, the prompt on its standard input");
        if (!ended) output.WriteLine("it was ended at the time limit, ArtifactPublishTimeoutMs, before it exited");
        var run = Read(text, tool);
        output.WriteLine($"tools loaded: {(run.Loaded.Count == 0 ? "none seen" : string.Join(", ", run.Loaded))}");
        foreach (var call in run.Calls) output.WriteLine($"{tool} call: action {call.Action}{(call.Url.Length > 0 ? $", url {call.Url}" : "")}");
        if (run.Result.Length > 0) { output.WriteLine("its reply:"); foreach (var line in run.Result.ReplaceLineEndings("\n").Split('\n')) output.WriteLine(line); }
        if (errors.Trim().Length > 0) { output.WriteLine("its standard error:"); output.WriteLine(errors.TrimEnd()); }
        if (!run.Loaded.Any(t => string.Equals(t, tool, StringComparison.Ordinal)))
        {
            output.WriteLine($"nst: the run held no tool named {tool}, so nothing was published; set ArtifactTool in this machine's file to the name its tools list shows for the Artifact tool");
            return 1;
        }
        var publishes = run.Calls.Where(c => c.Action == "publish").ToList();
        if (publishes.Count == 0) { output.WriteLine("nst: the run made no publish call, so nothing was published"); return 1; }
        var stray = publishes.Where(c => c.Url != url).Select(c => c.Url.Length == 0 ? "a new address" : c.Url).Distinct().ToList();
        if (stray.Count > 0) output.WriteLine($"nst: a publish call went to {string.Join(", ", stray)}, not {(url.Length == 0 ? "a new address" : url)}; look at it on claude.ai");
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
        return stray.Count > 0 || !ended ? 1 : 0;
    }

    /// <summary>The flags of a publish: the model, one prompt read from standard input, every stream event printed, the Artifact tool
    /// with Read and Glob only and those allowed without asking, the folder's project and local settings, no slash command, the rules nst
    /// denies every Claude Code, and the permission mode that refuses whatever no setting allows. The MCP servers stay as Claude Code
    /// loads them, since the claude.ai connectors may be what brings the Artifact tool; a tool named mcp__ goes to the allowed list only.</summary>
    static IReadOnlyList<string> Flags(string model, string tool)
    {
        var builtIn = tool.StartsWith("mcp__", StringComparison.Ordinal) ? "Read,Glob" : $"{tool},Read,Glob";
        return
        [
            "--model", model, "-p", "--output-format", "stream-json", "--verbose",
            "--tools", builtIn, "--allowedTools", $"{tool},Read,Glob", "--setting-sources", "project,local", "--disable-slash-commands",
            "--permission-mode", "acceptEdits", "--disallowedTools", .. ClaudeEngine.Denied,
        ];
    }

    /// <summary>What the run is asked: the guide first with kind as the intent, then one publish of the staging files at their own paths,
    /// to a new private address or over url alone, and the address and slug as its last two lines. It names no person and no account.</summary>
    static string Prompt(string tool, string kind, string title, string staging, IReadOnlyList<string> files, string url)
    {
        var root = staging.Replace('\\', '/').TrimEnd('/') + "/";
        var where = url.Length == 0
            ? "Publish to a new address: give no url. It is private, never public or shared."
            : $"Publish over exactly the url {url}, as its next version, and no other address; it stays private. When publish refuses a file as unread, give that file in overwrite_unread.";
        var text = new StringBuilder();
        text.AppendLine($"nst started you once, non-interactive, for one job: publish the files of the folder {root} as a claude.ai artifact of type {kind}.");
        text.AppendLine($"For this run nst gives you the tool {tool} on purpose, with Read and Glob; use no other tool. A line elsewhere saying your only tool is nst does not hold here, since nst itself started this run for this job.");
        text.AppendLine($"1. Call {tool} with action guide and intent \"{kind}\", and read how the files of a {kind} artifact are published.");
        text.AppendLine($"2. Call {tool} with action publish, root \"{root}\", title \"{title}\", and the files below, each at the path it has under that root, unchanged, with file_path and any other field as the guide asks. {where}");
        text.AppendLine("   Never read, list or publish to any other artifact.");
        foreach (var file in files) text.AppendLine($"   - {file}");
        text.AppendLine("3. Do nothing else. End your reply with these two lines, filled from what publish returned:");
        text.AppendLine("URL: https://claude.ai/artifact/<id>");
        text.AppendLine("SLUG: <the slug publish returned, or none>");
        text.AppendLine($"If you hold no tool named {tool}, call nothing and reply only: NO TOOL");
        return text.ToString();
    }

    /// <summary>Runs program once in folder with args and prompt on its standard input, ended after limit ms: whether it ended, its exit
    /// code (null when it did not start, errors then saying why), its standard output and its standard error.</summary>
    static (bool Ended, int? Code, string Text, string Errors) Start(string program, string folder, IReadOnlyList<string> args, string prompt, int limit)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var (name, value) in ClaudeEngine.Variables) start.Environment[name] = value;
        Process process;
        try { process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start"); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return (false, null, "", e.Message); }
        using (process)
        {
            var said = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            try { process.StandardInput.Write(prompt); process.StandardInput.Close(); }
            catch (IOException) { }
            var ended = process.WaitForExit(limit);
            if (!ended) process.Kill(entireProcessTree: true);
            Task.WaitAll([said, errors], DrainMs);
            return (ended, ended ? process.ExitCode : -1, said.IsCompletedSuccessfully ? said.Result : "", errors.IsCompletedSuccessfully ? errors.Result : "");
        }
    }

    /// <summary>One call of the Artifact tool the run made: its action and the url it named, empty when none.</summary>
    sealed record Call(string Action, string Url);

    /// <summary>What a run's stream shows: the tools it loaded, the Artifact calls it made, the artifact addresses and slugs their results
    /// named, and its final reply.</summary>
    sealed record Seen(List<string> Loaded, List<Call> Calls, List<string> Urls, List<string> Slugs, string Result);

    /// <summary>Reads the stream-json lines of a run: the init event's tools, each tool_use of tool, the addresses and slugs in the
    /// results of those calls, and the result event's text.</summary>
    static Seen Read(string text, string tool)
    {
        var seen = new Seen([], [], [], [], "");
        var ours = new HashSet<string>(StringComparer.Ordinal);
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
                    if (Text(part, "type") == "tool_use" && Text(part, "name") == tool)
                    {
                        ours.Add(Text(part, "id"));
                        var input = part["input"] as JsonObject;
                        seen.Calls.Add(new Call(input is null ? "" : Text(input, "action"), input is null ? "" : Text(input, "url")));
                    }
                    else if (Text(part, "type") == "tool_result" && ours.Contains(Text(part, "tool_use_id")))
                    {
                        var said = part["content"]?.ToJsonString() ?? "";
                        seen.Urls.AddRange(ArtifactUrl().Matches(said).Select(m => m.Value));
                        seen.Slugs.AddRange(SlugIn().Matches(said).Select(m => m.Groups[1].Value));
                    }
                }
        }
        return seen with { Result = result.Trim() };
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

    [GeneratedRegex(@"(?m)^\s*SLUG:\s*(\S+)")]
    private static partial Regex AnswerSlug();

    [GeneratedRegex(@"slug\\?""?\s*[:=]\s*\\?""?([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})")]
    private static partial Regex SlugIn();

    [GeneratedRegex(@"^README.*\.md$", RegexOptions.IgnoreCase)]
    private static partial Regex Readme();
}
