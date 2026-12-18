using System.Text.Json.Nodes;

namespace Nst;

/// <summary>One test run on an editor, tied to the call that started it: the editor keeps one status file per project,
/// Temp/pipeline_test_status.json, which names no mode, filter, kind or commit, so a finished status is read as a call's result only
/// when it was written after that call's run was asked for.</summary>
/// <remarks>The pipeline package deletes the status file when it takes an asynchronous 'test run' and writes it again when the run
/// ends, so a status file that is still the one from before the request is an earlier run's: the editor did not take the request, or
/// took it and began no run. nst keeps the run it started in Temp/nst_test_run.json, its key (mode, filter, kind, commit), its start
/// and the status file's write time from before it, so a later call of the same key resumes it and no other call does.</remarks>
public static partial class UnityActions
{
    /// <summary>How long an editor may take to begin a run it was asked for before the call ends 1.</summary>
    static readonly TimeSpan StartWait = TimeSpan.FromSeconds(30);

    /// <summary>How long after its start a run that ended unread is still read by the next call of its key.</summary>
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

    /// <summary>Whether the status file is one written since the run was asked for, and so not an earlier run's.</summary>
    static bool Fresh(string project, TestRunRecord run) => WrittenAt(StatusFile(project)) is { } written && (run.Before is null || written > run.Before);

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

    /// <summary>The run an earlier call started under this key, mode, filter, kind and commit, that is still going or ended unread, so
    /// it is read and not started again; null when there is none, as for another filter, kind or commit.</summary>
    static TestRunRecord? Resumed(string project, string key, string testMode, string filter, string filterType, Func<string, JsonObject, JsonNode?> exec)
    {
        const System.Globalization.DateTimeStyles Round = System.Globalization.DateTimeStyles.RoundtripKind;
        if (ReadObject(RunFile(project)) is not { } kept || Text(kept["key"]) != key) return null;
        if (!DateTime.TryParse(Text(kept["started"]), null, Round, out var started)) return null;
        DateTime? before = DateTime.TryParse(Text(kept["before"]), null, Round, out var b) ? b.ToUniversalTime() : null;
        var run = new TestRunRecord(key, started.ToUniversalTime(), before);
        var request = RequestIs(project, testMode, filter, filterType);
        if (request == true && Text(exec("test status", new JsonObject { ["detail"] = "summary" })?["result"]?["status"]) == "running") return run;
        if (request is null && DateTime.UtcNow - run.Started < ResumeWithin && Fresh(project, run)) return run;
        return null;
    }

    /// <summary>Runs the tests of testMode that filter of filterType names, on the editor exec talks to, whose project holds commit:
    /// starts the run, or resumes the one an earlier call started under the same mode, filter, kind and commit, checks that the
    /// editor took the request and began the run, and prints the result of that run alone; an editor that did not take or begin it
    /// is said so in one line and the call ends 1, an earlier run's counts never printed. exec sends one server command and returns
    /// its reply, null when none came.</summary>
    public static int TestRun(TextWriter output, string project, string testMode, string serverMode, string filter, string filterType, string commit, DateTime deadline,
        Func<string, JsonObject, JsonNode?> exec, TimeSpan? startWait = null, Action<int>? sleep = null)
    {
        var what = filter.Length == 0 ? $"every {testMode} test" : $"the {testMode} tests whose {filterType} names {filter}";
        var wait = startWait ?? StartWait;
        sleep ??= Thread.Sleep;
        var key = RunKey(testMode, filter, filterType, commit);
        TestRunRecord run;
        if (Resumed(project, key, testMode, filter, filterType, exec) is { } going)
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
            if (reply is not null && reply["success"]?.GetValue<bool>() != true)
            {
                output.WriteLine($"the editor did not start the run of {what}: {Said(reply)}");
                return 1;
            }
            // The editor deletes the status file when it takes the run, so one still as it was before the request is an earlier run's.
            var until = DateTime.UtcNow + wait;
            while (!Begun(project, run, reply is not null, testMode, filter, filterType))
            {
                if (DateTime.UtcNow > until)
                {
                    output.WriteLine($"the editor {(reply is null ? "gave no answer to 'test run'" : "answered 'test run'")} and began no run of {what} on {CommitName(commit)} within {wait.TotalSeconds:0} s: {Earlier(project, testMode, filter, filterType)}; no result is read, since it would be an earlier run's");
                    return 1;
                }
                sleep(500);
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RunFile(project))!);
                File.WriteAllText(RunFile(project), new JsonObject { ["key"] = key, ["mode"] = testMode, ["filter"] = filter, ["kind"] = filterType, ["commit"] = commit,
                    ["started"] = run.Started.ToString("o"), ["before"] = run.Before?.ToString("o") }.ToJsonString());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            output.WriteLine($"started the run of {what} on {CommitName(commit)} in {project} at {Local(run.Started)}");
        }
        return AwaitRun(output, project, testMode, filter, filterType, commit, what, run, wait, sleep, deadline, exec);
    }

    /// <summary>Whether the editor began the run asked for: its status file is gone or written anew, and its request file, when it
    /// keeps one, names this run. With no status file and no answer to 'test run', only a request file of this run tells it.</summary>
    static bool Begun(string project, TestRunRecord run, bool answered, string testMode, string filter, string filterType)
    {
        var request = RequestIs(project, testMode, filter, filterType);
        if (request == false) return false;
        if (WrittenAt(StatusFile(project)) is null) return answered || request == true;
        return Fresh(project, run);
    }

    /// <summary>What the editor's files still hold of an earlier run, for the line that says a run did not begin.</summary>
    static string Earlier(string project, string testMode, string filter, string filterType)
    {
        var status = WrittenAt(StatusFile(project)) is { } written ? $"{StatusFile(project)} is still the earlier run's, written {Local(written)}" : $"there is no {StatusFile(project)}";
        return RequestIs(project, testMode, filter, filterType) == false ? $"{status}, and its request file names another run" : status;
    }

    /// <summary>Polls the status of the run this call started or resumed until it ends or the deadline comes, then prints its counts
    /// and each failed test; a finished status that is an earlier run's is not read, and when the editor shows nothing else for
    /// wait, the run did not begin and the call ends 1.</summary>
    static int AwaitRun(TextWriter output, string project, string testMode, string filter, string filterType, string commit, string what, TestRunRecord run,
        TimeSpan wait, Action<int> sleep, DateTime deadline, Func<string, JsonObject, JsonNode?> exec)
    {
        DateTime? stale = null;
        while (true)
        {
            if (exec("test status", new JsonObject { ["detail"] = "failures" })?["result"] is JsonObject status)
            {
                var state = Text(status["status"]);
                if (state.Length > 0 && !NotEnded.Contains(state))
                {
                    if (Fresh(project, run))
                    {
                        Drop(RunFile(project));
                        return Report(output, project, testMode, filter, filterType, commit, run.Started, state, status);
                    }
                    stale ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - stale > wait)
                    {
                        Drop(RunFile(project));
                        output.WriteLine($"the editor shows no run of {what} on {CommitName(commit)} started at {Local(run.Started)}: its status ({state}) is an earlier run's, {Earlier(project, testMode, filter, filterType)}; no result is read from it");
                        return 1;
                    }
                }
                else stale = null;
            }
            if (DateTime.UtcNow > deadline)
            {
                output.WriteLine($"the {testMode} run is still going in the editor; call unity-test again with the same checkout, mode, filter and kind to read it");
                return Going;
            }
            sleep(3000);
        }
    }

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
