using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The packages of the commit a check worktree has out: when its Packages/manifest.json or Packages/packages-lock.json is not the
/// one of the commit checked before, the check editor's Package Manager resolves them again before the compile and the tests, since an
/// editor already open does not resolve a manifest a checkout changed on disk, and a git package then stays missing from the compile.</summary>
/// <remarks>The hashes of the two files the check editor last resolved are kept under nst's state beside the check queue, one file per
/// check project. The resolve goes through the pipeline server's script eval, which runs a C# method body in the editor:
/// UnityEditor.PackageManager.Client.Resolve(), then, once every package the manifest names is registered and the editor is idle,
/// UnityEditor.AssetDatabase.Refresh(), so the domain reloads with them; the compile that follows is the call's own.</remarks>
public static partial class UnityActions
{
    /// <summary>How long a resolve may take before it counts as failed: a git package's first fetch measured about two and a half minutes.</summary>
    static readonly TimeSpan PackageResolveLimit = TimeSpan.FromMinutes(15);

    /// <summary>Asks the Package Manager to resolve the project's packages on the editor's next update, so the eval answers before the
    /// resolve holds the main thread.</summary>
    const string ResolveCode = "UnityEditor.EditorApplication.delayCall += () => UnityEditor.PackageManager.Client.Resolve(); return \"resolving\";";

    /// <summary>Asks the editor to import what changed on disk on its next update, which reloads the domain with the packages resolved.</summary>
    const string RefreshCode = "UnityEditor.EditorApplication.delayCall += () => UnityEditor.AssetDatabase.Refresh(); return \"refreshing\";";

    /// <summary>Prints busy or idle on its first line, then a line per registered package: its name, version, package id and source, tab apart.</summary>
    const string PackageStateCode =
        "var said = new System.Text.StringBuilder(); " +
        "said.Append(UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating ? \"busy\" : \"idle\").Append('\\n'); " +
        "foreach (var p in UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()) said.Append(p.name).Append('\\t').Append(p.version).Append('\\t').Append(p.packageId).Append('\\t').Append(p.source.ToString()).Append('\\n'); " +
        "return said.ToString();";

    /// <summary>The SessionState key the Client.List request of a failed resolve writes its answer under, which a domain reload keeps.</summary>
    const string ListKey = "nst.packages.list";

    /// <summary>Starts UnityEditor.PackageManager.Client.List of the project's own packages, offline, and once it completes writes into
    /// SessionState either error, its errorCode and message, or ok and a line per package error, name, errorCode and message, tab apart.</summary>
    const string ListCode =
        "var r = UnityEditor.PackageManager.Client.List(true, false); " +
        "UnityEditor.SessionState.SetString(\"" + ListKey + "\", \"pending\"); " +
        "UnityEditor.EditorApplication.CallbackFunction f = null; " +
        "f = () => { if (!r.IsCompleted) return; UnityEditor.EditorApplication.update -= f; var s = new System.Text.StringBuilder(); " +
        "if (r.Status == UnityEditor.PackageManager.StatusCode.Failure) s.Append(\"error\\t\").Append(r.Error == null ? \"\\t\" : r.Error.errorCode.ToString() + \"\\t\" + (r.Error.message ?? \"\").Replace(\"\\r\", \" \").Replace(\"\\n\", \" \")); " +
        "else { s.Append(\"ok\"); foreach (var p in r.Result) if (p.errors != null) foreach (var e in p.errors) s.Append('\\n').Append(p.name).Append('\\t').Append(e.errorCode.ToString()).Append('\\t').Append((e.message ?? \"\").Replace(\"\\r\", \" \").Replace(\"\\n\", \" \")); } " +
        "UnityEditor.SessionState.SetString(\"" + ListKey + "\", s.ToString()); }; " +
        "UnityEditor.EditorApplication.update += f; return \"listing\";";

    /// <summary>Reads what the Client.List request of ListCode wrote, pending while it runs.</summary>
    const string ListReadCode = "return UnityEditor.SessionState.GetString(\"" + ListKey + "\", \"pending\");";

    /// <summary>The file keeping the editor log's length and the time when this project's resolve was asked, so a later call of the same
    /// resolve reads only the log written since.</summary>
    static string ResolveMark(string project) => Path.Combine(StateDir(), "unity-check", Key(project) + ".resolve");

    /// <summary>The file keeping the package hashes of the commit the check editor on project last resolved.</summary>
    static string PackagesState(string project) => Path.Combine(StateDir(), "unity-check", Key(project) + ".packages");

    /// <summary>The git blob ids of Packages/manifest.json and Packages/packages-lock.json in the commit project has out, its HEAD, a file
    /// the commit does not hold counted as missing. The blob and not the file on disk, since the Package Manager's resolve rewrites
    /// packages-lock.json in the check worktree, and the same commit must give the same hashes every time it is checked out.</summary>
    public static (string Manifest, string Lock) PackagesHash(string project)
    {
        string Of(string path)
        {
            var (code, said, _) = Proc.Run("git", ["rev-parse", "--verify", "--quiet", $"HEAD:./Packages/{path}"], project, RepoActions.TimeoutMs, new UTF8Encoding(false));
            var id = said.Trim();
            return code == 0 && id.Length > 0 ? id : "missing";
        }
        return (Of("manifest.json"), Of("packages-lock.json"));
    }

    /// <summary>Why the packages of project must be resolved again against the hashes state keeps, or null when both files are the same.</summary>
    public static string? PackagesChange(string project, string state) => PackagesChange(PackagesHash(project), state);

    /// <summary>Why packages with hashes must be resolved again against the hashes state keeps, or null when both are the same.</summary>
    static string? PackagesChange((string Manifest, string Lock) hashes, string state)
    {
        var (manifest, lockFile) = hashes;
        var kept = File.Exists(state) ? File.ReadAllLines(state) : [];
        string Kept(string name) => kept.FirstOrDefault(l => l.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..].Trim() ?? "";
        var (before, beforeLock) = (Kept("manifest"), Kept("lock"));
        if (before.Length == 0 && beforeLock.Length == 0) return "no checked commit's packages were kept yet";
        if (!string.Equals(before, manifest, StringComparison.OrdinalIgnoreCase)) return "manifest changed since the last checked commit";
        if (!string.Equals(beforeLock, lockFile, StringComparison.OrdinalIgnoreCase)) return "packages-lock.json changed since the last checked commit";
        return null;
    }

    /// <summary>Keeps hashes, the package blobs of the commit taken before its resolve, in state, as the ones the check editor resolved.</summary>
    static void PackagesKept((string Manifest, string Lock) hashes, string state)
    {
        var (manifest, lockFile) = hashes;
        Directory.CreateDirectory(Path.GetDirectoryName(state)!);
        File.WriteAllLines(state, [$"manifest={manifest}", $"lock={lockFile}"]);
    }

    /// <summary>The package step of a checked-out commit: when its package files differ from the ones state keeps, resolve resolves them,
    /// asking first when ask is true, and the hashes are kept once it succeeds; prints one packages line either way. Returns 0 when the
    /// packages are the same or were resolved, 1 when the resolve failed, and Going when it still runs past the deadline.</summary>
    public static int Packages(TextWriter output, string project, string state, bool ask, DateTime started, DateTime deadline,
        Func<TextWriter, string, bool, DateTime, DateTime, int> resolve)
    {
        var hashes = PackagesHash(project);
        if (PackagesChange(hashes, state) is not { } why)
        {
            output.WriteLine("packages: manifest.json and packages-lock.json are the same as the last checked commit's, so they were not resolved again");
            return 0;
        }
        if (ask) output.WriteLine($"packages: {why}, so the check editor's Package Manager resolves them before the compile");
        var code = resolve(output, project, ask, started, deadline);
        if (code == Going) return Going;
        var took = Math.Max(0, (int)(DateTime.UtcNow - started).TotalSeconds);
        if (code == 0)
        {
            PackagesKept(hashes, state);
            output.WriteLine($"packages: {why}, resolved in {took}s");
            return 0;
        }
        output.WriteLine($"packages: {why}; the resolve failed after {took}s, so the compile still runs once and its result is shown apart from the resolve");
        return 1;
    }

    /// <summary>The packages the manifest of project names, each with the version, URL or path it gives.</summary>
    public static Dictionary<string, string> ManifestDependencies(string project)
    {
        var file = Path.Combine(project, "Packages", "manifest.json");
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file))?["dependencies"] is JsonObject dependencies)
                foreach (var (name, value) in dependencies) wanted[name] = Text(value);
        }
        catch (System.Text.Json.JsonException) { }
        return wanted;
    }

    /// <summary>The packages of wanted that registered does not hold as the manifest names them: one missing by name, or one whose
    /// manifest version is a plain version that the registered one is not; a module comes with the editor and is not looked at, and a
    /// git URL or a path counts by its name, since the registered version is the package's own.</summary>
    public static List<string> Unresolved(IReadOnlyDictionary<string, string> wanted, IEnumerable<(string Name, string Version, string Id)> registered)
    {
        var have = registered.GroupBy(r => r.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var (name, value) in wanted)
        {
            if (name.StartsWith("com.unity.modules.", StringComparison.Ordinal)) continue;
            if (!have.TryGetValue(name, out var got)) { missing.Add($"{name} {value} (not registered)"); continue; }
            if (value.Length > 0 && char.IsDigit(value[0]) && got.Version != value && got.Id != $"{name}@{value}")
                missing.Add($"{name} {value} (registered {got.Version})");
        }
        return missing;
    }

    /// <summary>Resolves project's packages on its editor through the pipeline server: asks Client.Resolve when ask is true, waits until
    /// every package the manifest names is registered and the editor is idle twice in a row, then asks AssetDatabase.Refresh and waits
    /// the same way. Prints 'package resolve failed: ...' and returns 1 when the editor does not take a call or the resolve outlasts
    /// PackageResolveLimit since started; returns Going at the deadline, and the same call again goes on waiting without asking again.</summary>
    static int ResolveOn(TextWriter output, string project, bool ask, DateTime started, DateTime deadline)
    {
        using var http = new HttpClient { Timeout = RequestTimeout };
        if (Open(output, http, project, "unity-recompile", deadline) is not { } server)
        {
            if (Held(project) || Up(project) is not null) return Going;
            output.WriteLine($"package resolve failed: no pipeline server of an editor on {project} is up to take UnityEditor.PackageManager.Client.Resolve()");
            return 1;
        }
        if (ask)
        {
            var reply = Exec(http, server, "script eval", new JsonObject { ["code"] = ResolveCode, ["timeout"] = 30 });
            if (reply is null || reply["success"]?.GetValue<bool>() != true)
            {
                output.WriteLine($"package resolve failed: the editor did not take UnityEditor.PackageManager.Client.Resolve(): {(reply is null ? "no answer" : Said(reply))}");
                return 1;
            }
            output.WriteLine($"asked the editor on {project} to resolve its packages with UnityEditor.PackageManager.Client.Resolve()");
            var log = LogFile(project);
            Directory.CreateDirectory(Path.GetDirectoryName(ResolveMark(project))!);
            File.WriteAllText(ResolveMark(project), $"{(File.Exists(log) ? new FileInfo(log).Length : 0)}\n");
            if (OlderThanNst(server.Pid) is { } older) output.WriteLine(older);
        }
        var wanted = ManifestDependencies(project);
        var refreshed = false;
        var quiet = 0;
        List<string> missing = [];
        List<(string Name, string Version, string Id, string Source)> registered = [];
        while (true)
        {
            // Client.Resolve and Refresh hold the editor's main thread, and a changed package reloads the domain, so an eval meanwhile
            // gets no answer and the port file names the server again after the reload.
            Thread.Sleep(3000);
            if (Up(project) is { } now && PackageState(http, now) is { } state)
            {
                missing = Unresolved(wanted, state.Registered.Select(r => (r.Name, r.Version, r.Id)));
                registered = state.Registered;
                quiet = !state.Busy && missing.Count == 0 ? quiet + 1 : 0;
                if (quiet >= 2)
                {
                    if (refreshed) return 0;
                    var reply = Exec(http, now, "script eval", new JsonObject { ["code"] = RefreshCode, ["timeout"] = 30 });
                    if (reply is null || reply["success"]?.GetValue<bool>() != true)
                    {
                        output.WriteLine($"package resolve failed: the editor did not take UnityEditor.AssetDatabase.Refresh() after the resolve: {(reply is null ? "no answer" : Said(reply))}");
                        Diagnose(output, http, project, wanted, registered, started);
                        return 1;
                    }
                    output.WriteLine("every package the manifest names is registered; asked UnityEditor.AssetDatabase.Refresh(), so the domain reloads with them before the compile");
                    refreshed = true;
                    quiet = 0;
                }
            }
            if (DateTime.UtcNow - started > PackageResolveLimit)
            {
                output.WriteLine($"package resolve failed: not done within {PackageResolveLimit.TotalMinutes:0} minutes{(missing.Count > 0 ? $"; not registered as the manifest names them: {string.Join(", ", missing.Take(10))}" : "; the editor stayed busy")}");
                Diagnose(output, http, project, wanted, registered, started);
                return 1;
            }
            if (DateTime.UtcNow > deadline)
            {
                output.WriteLine($"the package resolve on {project} is still going in the editor; call again with the same checkout to read it");
                return Going;
            }
        }
    }

    /// <summary>Whether the editor is busy and the packages it has registered, read by script eval, or null when it gives no answer.</summary>
    static (bool Busy, List<(string Name, string Version, string Id, string Source)> Registered)? PackageState(HttpClient http, Server server)
    {
        var reply = Exec(http, server, "script eval", new JsonObject { ["code"] = PackageStateCode, ["timeout"] = 20 });
        if (reply is null || reply["success"]?.GetValue<bool>() != true) return null;
        return ParsePackageState(EvalText(reply));
    }

    /// <summary>Reads PackageStateCode's text: busy or idle, then name, version, package id and source per line, the source empty when
    /// the line has none; null when the first line is neither busy nor idle.</summary>
    public static (bool Busy, List<(string Name, string Version, string Id, string Source)> Registered)? ParsePackageState(string text)
    {
        var said = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (said.Count == 0 || said[0] is not ("busy" or "idle")) return null;
        var registered = said.Skip(1).Select(l => l.Split('\t')).Where(p => p.Length >= 3).Select(p => (p[0], p[1], p[2], p.Length >= 4 ? p[3] : "")).ToList();
        return (said[0] == "busy", registered);
    }

    /// <summary>A line saying the editor pid keeps the environment it started with, when it started before this nst was installed, so
    /// git on PATH, GIT_TERMINAL_PROMPT=0 and GCM_INTERACTIVE=never reach it only once it starts again; null when it started after.</summary>
    static string? OlderThanNst(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            var installed = Environment.ProcessPath is { } exe ? File.GetLastWriteTime(exe) : DateTime.MinValue;
            return process.StartTime < installed
                ? $"the editor (pid {pid}) started {process.StartTime:yyyy-MM-dd HH:mm:ss}, before this nst was installed at {installed:yyyy-MM-dd HH:mm:ss}, so it keeps the environment it started with; git on PATH, GIT_TERMINAL_PROMPT=0 and GCM_INTERACTIVE=never reach it from its next start, and nst does not close it for that"
                : null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>After a failed resolve, prints what Unity said: Client.List's error, waited on for at most half a minute, the Package
    /// Manager and git lines its log gained since the resolve was asked, and how the manifest's packages stand registered.</summary>
    static void Diagnose(TextWriter output, HttpClient http, string project, IReadOnlyDictionary<string, string> wanted,
        IReadOnlyList<(string Name, string Version, string Id, string Source)> registered, DateTime started)
    {
        string? list = null;
        if (Up(project) is { } server && Exec(http, server, "script eval", new JsonObject { ["code"] = ListCode, ["timeout"] = 20 }) is { } asked
            && asked["success"]?.GetValue<bool>() == true)
            for (var i = 0; i < 10; i++)
            {
                Thread.Sleep(3000);
                if (Up(project) is { } now && Exec(http, now, "script eval", new JsonObject { ["code"] = ListReadCode, ["timeout"] = 20 }) is { } read
                    && read["success"]?.GetValue<bool>() == true && EvalText(read) is { } text && text != "pending") { list = text; break; }
            }
        var mark = ResolveMark(project);
        long offset = File.Exists(mark) && long.TryParse(File.ReadLines(mark).FirstOrDefault()?.Trim(), out var o) ? o : 0;
        var log = LogFile(project);
        IEnumerable<string> since = File.Exists(log) ? LogSince(log, offset) : [];
        foreach (var line in Diagnosis(wanted, registered, list, since, DateTime.UtcNow - started, log))
            output.WriteLine(line);
    }

    /// <summary>The diagnosis lines of a failed resolve: how long it took, Client.List's answer (list, null when it gave none), each manifest
    /// package that is a git URL, a path or not registered with how it stands registered, and the Package Manager and git lines of since,
    /// the editor log written since the resolve was asked, the last 40 of them.</summary>
    public static List<string> Diagnosis(IReadOnlyDictionary<string, string> wanted, IEnumerable<(string Name, string Version, string Id, string Source)> registered,
        string? list, IEnumerable<string> since, TimeSpan took, string log)
    {
        var lines = new List<string> { $"package resolve diagnosis, {Math.Max(0, (int)took.TotalSeconds)}s after the resolve was asked:" };
        var said = list?.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (said is null || said.Count == 0) lines.Add("  UnityEditor.PackageManager.Client.List gave no answer within half a minute");
        else if (said[0].StartsWith("error", StringComparison.Ordinal) && said[0].Split('\t') is var e)
            lines.Add($"  UnityEditor.PackageManager.Client.List failed: errorCode {(e.Length > 1 && e[1].Length > 0 ? e[1] : "(none)")}, message {(e.Length > 2 && e[2].Length > 0 ? e[2] : "(none)")}");
        else
        {
            var errors = said.Skip(1).Select(l => l.Split('\t')).Where(p => p.Length >= 3).ToList();
            lines.Add(errors.Count == 0 ? "  UnityEditor.PackageManager.Client.List succeeded with no package error" : "  UnityEditor.PackageManager.Client.List succeeded with package errors:");
            lines.AddRange(errors.Select(p => $"    {p[0]}: errorCode {p[1]}, message {p[2]}"));
        }
        var have = registered.GroupBy(r => r.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var (name, value) in wanted)
        {
            if (name.StartsWith("com.unity.modules.", StringComparison.Ordinal)) continue;
            var plain = value.Length > 0 && char.IsDigit(value[0]);
            if (have.TryGetValue(name, out var got))
            {
                if (!plain) lines.Add($"  {name} (manifest {value}): registered as packageId {got.Id}, source {(got.Source.Length > 0 ? got.Source : "(not given)")}, version {got.Version}");
            }
            else lines.Add($"  {name} (manifest {value}): no registered package has this name");
        }
        var pm = since.Select(l => l.TrimEnd('\r')).Where(PackageLogLine).ToList();
        if (pm.Count == 0) lines.Add($"  the editor log {log} gained no Package Manager or git line since the resolve was asked");
        else
        {
            lines.Add($"  the Package Manager and git lines the editor log {log} gained since the resolve was asked{(pm.Count > 40 ? $", the last 40 of {pm.Count}" : "")}:");
            lines.AddRange(pm.TakeLast(40).Select(l => "    " + l.Trim()));
        }
        return lines;
    }

    /// <summary>Whether an editor log line is the Package Manager's or a git error's: one naming [Package Manager], the resolve error, or
    /// git with an error, fatal, failed, not found or credential word.</summary>
    public static bool PackageLogLine(string line) =>
        line.Contains("[Package Manager]", StringComparison.OrdinalIgnoreCase)
        || line.Contains("An error occurred while resolving packages", StringComparison.OrdinalIgnoreCase)
        || line.Contains("git", StringComparison.OrdinalIgnoreCase)
            && new[] { "error", "fatal", "failed", "not found", "credential", "executable" }.Any(w => line.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>The text an eval returned: the result itself when it is a string, else its value, result or output field.</summary>
    static string EvalText(JsonNode reply) => reply["result"] switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonObject result => new[] { "value", "result", "output", "returnValue" }.Select(k => result[k]).OfType<JsonValue>()
            .Select(v => v.TryGetValue<string>(out var t) ? t : null).FirstOrDefault(t => t is not null) ?? "",
        _ => "",
    };
}
