using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Keeps a long agent session small: its producer's recall runs in a short nst process of its own, whose memory goes back
/// to the system when it ends, and a session grown past AgentRestartMB restarts itself between turns on the same session.</summary>
/// <remarks>A restarting session ends with RestartCode; the line that started it, as AgentPanes.Line writes it, runs it again while
/// it ends so, and the new process finds the session it goes on with in the restart note this one left.</remarks>
public static class AgentRestart
{
    /// <summary>The exit code of an agent session that ends to start again on the same session.</summary>
    public const int RestartCode = 75;

    /// <summary>The role nst agent takes for the producer's recall of one line, run in a process of its own.</summary>
    public const string RecallRole = "recall-child";

    /// <summary>How long a restart note stays good: the next process starts within a second, so an older note is left from a line
    /// that did not loop and is not read.</summary>
    static readonly TimeSpan NoteLife = TimeSpan.FromMinutes(10);

    /// <summary>This process's private bytes in MB, and whether they are over AgentRestartMB after a full collection.</summary>
    public static bool Over(out long mb, out int cap)
    {
        cap = Settings.Positive("AgentRestartMB");
        mb = Private();
        if (mb <= cap) return false;
        // Managed garbage is not growth: collect it first, so only memory the session still holds counts.
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        mb = Private();
        return mb > cap;
    }

    static long Private()
    {
        using var me = Process.GetCurrentProcess();
        return me.PrivateMemorySize64 / (1024 * 1024);
    }

    /// <summary>The note a restarting session leaves for the process that goes on with it, named by its role and what it was started
    /// on: the chat window, the session it resumed, or its folder.</summary>
    public static string Note(AgentFiles files, string role, string on)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(role + "|" + on.ToLowerInvariant())))[..16];
        return Path.Combine(files.Sessions, $"restart-{key}.json");
    }

    /// <summary>Leaves the note that session id goes on in the next process, and appends why to restarts.log beside it.</summary>
    public static void Leave(AgentFiles files, string role, string on, string id, string why)
    {
        Directory.CreateDirectory(files.Sessions);
        File.WriteAllText(Note(files, role, on), new JsonObject { ["id"] = id, ["at"] = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture), ["why"] = why }.ToJsonString());
        try { File.AppendAllText(Path.Combine(files.Sessions, "restarts.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {role} {id} pid {Environment.ProcessId}: {why}\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The session id a restarted session goes on with, taken from the note its last process left, which is removed; null
    /// when no fresh note is there.</summary>
    public static string? Take(AgentFiles files, string role, string on)
    {
        var file = Note(files, role, on);
        try
        {
            if (!File.Exists(file)) return null;
            var o = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
            File.Delete(file);
            if (o?["at"]?.GetValue<string>() is not { } at || DateTimeOffset.Now - DateTimeOffset.Parse(at, CultureInfo.InvariantCulture) > NoteLife) return null;
            return o["id"]?.GetValue<string>();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException or InvalidOperationException) { return null; }
    }

    /// <summary>Runs kind of the producer's recall for one line in an nst process of its own and returns what it hands the engine;
    /// the model, the episodes and the index it loads end with that process, so the session never keeps them.</summary>
    /// <remarks>kind is handed (the episodes), grounds (the theory lines) or draft (the first pass of an episode). A recall that
    /// cannot run says why, as Recall.Handed does, so the turn still goes on; a draft that cannot run hands nothing.</remarks>
    public static string Recall(string kind, string line, string act = "", DateTime? at = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "nst-recall");
        Directory.CreateDirectory(folder);
        var request = Path.Combine(folder, $"{Environment.ProcessId}-{Guid.NewGuid():N}.json");
        var answer = request + ".out";
        try
        {
            File.WriteAllText(request, new JsonObject { ["kind"] = kind, ["line"] = line, ["act"] = act, ["at"] = (at ?? DateTime.Now).ToString("O", CultureInfo.InvariantCulture), ["out"] = answer }.ToJsonString(), new UTF8Encoding(false));
            var program = AgentPanes.NstProgram("agent", RecallRole, request);
            var start = new ProcessStartInfo(program[0]) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, UseShellExecute = false };
            foreach (var a in program.Skip(1)) start.ArgumentList.Add(a);
            using var child = Process.Start(start) ?? throw new InvalidOperationException("nst did not start");
            var said = child.StandardOutput.ReadToEndAsync();
            var errors = child.StandardError.ReadToEndAsync();
            if (!child.WaitForExit(Settings.Positive("RecallChildTimeoutMs")))
            {
                child.Kill(entireProcessTree: true);
                return kind == "draft" ? "" : $"nst could not recall for this line: its recall ran past {Settings.Positive("RecallChildTimeoutMs")} ms and was ended.";
            }
            if (File.Exists(answer)) return File.ReadAllText(answer);
            var why = (said.Result + errors.Result).Trim();
            return kind == "draft" ? "" : $"nst could not recall for this line: its recall ended {child.ExitCode} with {(why.Length > 0 ? why[..Math.Min(400, why.Length)] : "no output")}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return kind == "draft" ? "" : $"nst could not recall for this line: {e.Message}";
        }
        finally
        {
            foreach (var f in new[] { request, answer }) try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The recall child's side: reads the request file, runs that recall in this process and writes what it hands into the
    /// request's out file.</summary>
    public static int Child(TextWriter output, string request)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(request)) is not JsonObject o) { output.WriteLine($"{request} holds no recall request"); return 1; }
            var line = o["line"]?.GetValue<string>() ?? "";
            var act = o["act"]?.GetValue<string>() ?? "";
            var at = DateTime.Parse(o["at"]?.GetValue<string>() ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            var text = o["kind"]?.GetValue<string>() switch
            {
                "handed" => Nst.Recall.Handed(line, act, Feeling.None, new EpisodeStore()),
                "grounds" => Nst.Recall.Grounds(line),
                "draft" => new EpisodeStore().FirstPass(line, act, at),
                var k => throw new InvalidOperationException($"no recall of kind {k}"),
            };
            var answer = o["out"]!.GetValue<string>();
            File.WriteAllText(answer + ".partial", text, new UTF8Encoding(false));
            File.Move(answer + ".partial", answer, overwrite: true);
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException or InvalidOperationException or NullReferenceException)
        {
            output.WriteLine(e.Message);
            return 1;
        }
    }
}
