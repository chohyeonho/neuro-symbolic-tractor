using System.Text.Json.Nodes;

namespace Nst;

/// <summary>One test run on an editor, tied to the call that started it: the editor keeps one status file per project,
/// Temp/pipeline_test_status.json, which names no commit and may name no mode, filter or kind, so a finished status is read as a
/// call's result only when it was written after that call's run was asked for.</summary>
/// <remarks>Nothing here leans on what the pipeline package does with the status file when it takes a run, since its copies differ
/// and not every one can be read: one may delete the file at once, another may leave the earlier run's file as it is until the new
/// run ends. A 'test run' the editor answered with success is taken as started; the earlier run's status is passed over by its write
/// time alone, however long it stays, and the call waits for a status written after the request as it waits on a running test. nst
/// keeps the run it started in Temp/nst_test_run.json, its key (mode, filter, kind, commit), its start and the status file's write
/// time from before it, so a later call of the same key resumes it and no other call does; a run the editor took that wrote no
/// result by the resume limit is said so in one line and the call ends 1.</remarks>
public static partial class UnityActions
{
    /// <summary>How long after its start a run is still resumed by the next call of its key: one that ended unread is read within
    /// it, and one the editor took that wrote no result is waited on until it.</summary>
    static readonly TimeSpan ResumeWithin = TimeSpan.FromMinutes(30);

    /// <summary>A run nst started: its key, when it was asked for, and when the status file from before it was written, null when
    /// there was none.</summary>
    sealed record TestRunRecord(string Key, DateTime Started, DateTime? Before);

    static string RunFile(string project) => Path.Combine(project, "Temp", "nst_test_run.json");

    static string StatusFile(string project) => Path.Combine(project, "Temp", "pipeline_test_status.json");

    static string RunKey(string testMode, string filter, string filterType, string commit) => $"{testMode}|{filter}|{(filter.Length == 0 ? "" : filterType)}|{commit}".ToLowerInvariant();

    static string CommitName(string commit) => commit.Length == 0 ? "no commit" : Seven(commit);

    static string Local(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    static DateTime? WrittenAt(string file)
    {
        try { return File.Exists(file) ? File.GetLastWriteTimeUtc(file) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static void Drop(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Whether the status file was written after the run was asked for, and so is not an earlier run's: after the time kept
    /// just before 'test run', and after the write time of the status file that was there then.</summary>
    static bool Fresh(string project, TestRunRecord run) => WrittenAt(StatusFile(project)) is { } written && written > run.Started && (run.Before is null || written > run.Before);

    /// <summary>Whether the editor's request file, which it keeps while a run goes, names this mode, filter and kind: null when there is none.</summary>
    static bool? RequestIs(string project, string testMode, string filter, string filterType)
    {
        JsonNode? request;
        try
        {
            var file = Path.Combine(project, "Temp", "pipeline_test_request.json");
            if (!File.Exists(file)) return null;
            request = JsonNode.Parse(ReadShared(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
        if (request is null) return null;
        if (Text(request["mode"]) != testMode || Text(request["filter"]) != filter || request["allModes"]?.GetValue<bool>() == true) return false;
        return filter.Length == 0 || string.Equals(Text(request["filterType"]), filterType, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a status carries mode, filter or kind fields that are another run's: a field it does not carry tells nothing.</summary>
    static bool NamesAnother(JsonObject status, string testMode, string serverMode, string filter, string filterType)
    {
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        if (status["mode"] is JsonValue mode && Text(mode) is var m && !Same(m, testMode) && !Same(m, serverMode)) return true;
        if (status["filter"] is JsonValue named && Text(named) != filter) return true;
        if (filter.Length == 0) return false;
        foreach (var field in (string[])["filterType", "filter-type", "kind"])
            if (status[field] is JsonValue kind && !Same(Text(kind), filterType)) return true;
        return false;
    }

    /// <summary>The run an earlier call started under this key, mode, filter, kind and commit, that is still going, ended unread or
    /// has written no result yet, so it is read and not started again; null when there is none, as for another filter, kind or
    /// commit, when the editor's request file names another run, or when its unread result is older than within.</summary>
    static TestRunRecord? Resumed(string project, string key, string testMode, string filter, string filterType, TimeSpan within, Func<string, JsonObject, JsonNode?> exec)
    {
        const System.Globalization.DateTimeStyles Round = System.Globalization.DateTimeStyles.RoundtripKind;
        if (ReadObject(RunFile(project)) is not { } kept || Text(kept["key"]) != key) return null;
        if (!DateTime.TryParse(Text(kept["started"]), null, Round, out var started)) return null;
        DateTime? before = DateTime.TryParse(Text(kept["before"]), null, Round, out var b) ? b.ToUniversalTime() : null;
        var run = new TestRunRecord(key, started.ToUniversalTime(), before);
        if (RequestIs(project, testMode, filter, filterType) == false) return null;
        if (DateTime.UtcNow - run.Started < within) return run;
        if (Text(exec("test status", new JsonObject { ["detail"] = "summary" })?["result"]?["status"]) == "running") return run;
        // Past the limit: a result left unread that long is run again, and a run that wrote none is said so by AwaitRun.
        return Fresh(project, run) ? null : run;
    }

    /// <summary>Runs the tests of testMode that filter of filterType names, on the editor exec talks to, whose project holds commit:
    /// starts the run, or resumes the one an earlier call started under the same mode, filter, kind and commit, and prints the
    /// result of that run alone. A 'test run' the editor answered with success is taken as started, whatever the editor does with
    /// its status file then; an editor that gave no answer or answered success false is said so in one line and the call ends 1 at
    /// once, an earlier run's counts never printed. exec sends one server command and returns its reply, null when none came;
    /// resumeWithin is how long after its start the run is waited on and resumed, ResumeWithin when left out.</summary>
    public static int TestRun(TextWriter output, string project, string testMode, string serverMode, string filter, string filterType, string commit, DateTime deadline,
        Func<string, JsonObject, JsonNode?> exec, TimeSpan? resumeWithin = null, Action<int>? sleep = null)
    {
        var what = filter.Length == 0 ? $"every {testMode} test" : $"the {testMode} tests whose {filterType} names {filter}";
        var within = resumeWithin ?? ResumeWithin;
        sleep ??= Thread.Sleep;
        var key = RunKey(testMode, filter, filterType, commit);
        TestRunRecord run;
        if (Resumed(project, key, testMode, filter, filterType, within, exec) is { } going)
        {
            run = going;
            output.WriteLine($"the run of {what} on {CommitName(commit)} that an earlier call started at {Local(run.Started)} is read, not started again");
        }
        else
        {
            // An earlier run's record is no longer of use: the editor cancels that run when it takes this one.
            Drop(RunFile(project));
            run = new(key, DateTime.UtcNow, WrittenAt(StatusFile(project)));
            var parameters = new JsonObject { ["mode"] = serverMode, ["async-tests"] = true };
            if (filter.Length > 0) { parameters["filter"] = filter; parameters["filter-type"] = filterType; }
            var reply = exec("test run", parameters);
            if (reply is null)
            {
                output.WriteLine($"the editor gave no answer to 'test run', so no run of {what} on {CommitName(commit)} is taken as started; no result is read, since it would be an earlier run's");
                return 1;
            }
            if (reply["success"]?.GetValue<bool>() != true)
            {
                output.WriteLine($"the editor did not start the run of {what}: {Said(reply)}");
                return 1;
            }
            // The editor answered success, so the run is taken as started: nothing is asked of its status file here.
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RunFile(project))!);
                File.WriteAllText(RunFile(project), new JsonObject { ["key"] = key, ["mode"] = testMode, ["filter"] = filter, ["kind"] = filterType, ["commit"] = commit,
                    ["started"] = run.Started.ToString("o"), ["before"] = run.Before?.ToString("o") }.ToJsonString());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            output.WriteLine($"started the run of {what} on {CommitName(commit)} in {project} at {Local(run.Started)}");
        }
        return AwaitRun(output, project, testMode, serverMode, filter, filterType, commit, what, run, within, sleep, deadline, exec);
    }

    /// <summary>What the editor's status file holds, for the line that says a run wrote no result.</summary>
    static string Earlier(string project, TestRunRecord run)
    {
        if (WrittenAt(StatusFile(project)) is not { } written) return $"there is no {StatusFile(project)}";
        return Fresh(project, run) ? $"{StatusFile(project)}, written {Local(written)}, names another run" : $"{StatusFile(project)} is still the earlier run's, written {Local(written)}";
    }

    /// <summary>Polls the status of the run this call started or resumed until it ends or the deadline comes, then prints its counts
    /// and each failed test. A finished status is this run's only when it was written after the request and neither it nor the
    /// request file names another mode, filter or kind; any other is passed over and the call goes on waiting, as on a running
    /// test, and at the deadline says the run goes on. Once within has passed since the run's start and the editor answers with no
    /// running test and no such status, the call ends 1 with one line: the editor took the run and wrote no result.</summary>
    static int AwaitRun(TextWriter output, string project, string testMode, string serverMode, string filter, string filterType, string commit, string what, TestRunRecord run,
        TimeSpan within, Action<int> sleep, DateTime deadline, Func<string, JsonObject, JsonNode?> exec)
    {
        while (true)
        {
            // No answer, as while a PlayMode run reloads the domain, tells nothing: only an answer without a running test counts as idle.
            var idle = false;
            if (exec("test status", new JsonObject { ["detail"] = "failures" })?["result"] is JsonObject status)
            {
                var state = Text(status["status"]);
                if (state.Length > 0 && !NotEnded.Contains(state) && Fresh(project, run) && !NamesAnother(status, testMode, serverMode, filter, filterType)
                    && RequestIs(project, testMode, filter, filterType) != false)
                {
                    Drop(RunFile(project));
                    return Report(output, project, testMode, filter, filterType, commit, run.Started, state, status);
                }
                idle = state != "running";
            }
            if (idle && DateTime.UtcNow - run.Started > within)
            {
                Drop(RunFile(project));
                output.WriteLine($"the editor took the run of {what} on {CommitName(commit)} at {Local(run.Started)} and wrote no result within {WaitSpan(within)}: {Earlier(project, run)}; no result is read, since it would be an earlier run's");
                return 1;
            }
            if (DateTime.UtcNow > deadline)
            {
                output.WriteLine(idle
                    ? $"the editor took the run of {what} on {CommitName(commit)} at {Local(run.Started)} and has written no result of it yet, so the run goes on; call unity-test again with the same checkout, mode, filter and kind to go on waiting for it, until {Local(run.Started + within)}"
                    : $"the {testMode} run is still going in the editor; call unity-test again with the same checkout, mode, filter and kind to read it");
                return Going;
            }
            sleep(3000);
        }
    }

    static string WaitSpan(TimeSpan span) => span.TotalMinutes >= 1 ? $"{span.TotalMinutes:0} min" : $"{span.TotalSeconds:0.###} s";

    /// <summary>Prints an ended run: its commit, its start, the tests run under its filter and kind with their counts, and each failed
    /// test's name and message, or why it ended without counts.</summary>
    static int Report(TextWriter output, string project, string testMode, string filter, string filterType, string commit, DateTime started, string state, JsonObject status)
    {
        var under = filter.Length == 0 ? "no filter" : $"{filterType} {filter}";
        if (status["summary"] is not JsonObject summary)
        {
            output.WriteLine($"the {testMode} run on {CommitName(commit)}, started {Local(started)} under {under}, ended {state} with no counts: {Text(status["message"])}");
            return 1;
        }
        int total = Int(summary["total"]), passed = Int(summary["passed"]), failed = Int(summary["failed"]), skipped = Int(summary["skipped"]), inconclusive = Int(summary["inconclusive"]);
        output.WriteLine($"result file: {StatusFile(project)}");
        output.WriteLine($"{testMode} on {project} at {CommitName(commit)}, run started {Local(started)}: {total} tests run under {under}, {passed} passed, {failed} failed, {skipped} skipped, {inconclusive} inconclusive ({state})");
        if (status["results"] is JsonArray results)
            foreach (var result in results.OfType<JsonObject>().Where(r => Text(r["status"]) == "Failed"))
            {
                output.WriteLine($"failed: {Text(result["fullName"])}");
                var message = string.Join(" ", Text(result["message"]).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                if (message.Length > 400) message = message[..400] + " ...";
                if (message.Length > 0) output.WriteLine($"  {message}");
            }
        if (Text(status["message"]) is { Length: > 0 } said && failed == 0 && total == 0) output.WriteLine(said);
        return total > 0 && failed == 0 && state == "completed" ? 0 : 1;
    }
}
