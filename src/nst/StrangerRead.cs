using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The stranger's read: before a report is told or an explanation body goes out, a separate reader that knows neither the
/// work nor the order, given the document alone, rewrites it in place so the owner can read and choose from it.</summary>
/// <remarks>nst runs it inside tell and draft-request, so no writer can skip it. It runs once per version of a document: the hash of
/// the file as the reader left it is kept beside nst's state, and a call on that same text runs nothing. A read that fails or runs
/// out of time says so in one line and the call goes on, since report-check and the body's checks still stand behind it and a
/// Claude Code that is down must not keep a finished report from being told; it left no mark, so the next call tries again.</remarks>
public static class StrangerRead
{
    /// <summary>How a read ended: whether it ran to its end, and what to say of it.</summary>
    public sealed record Outcome(bool Ok, string Said);

    /// <summary>Runs one read of file under instruction, rewriting file in place when it finds anything to fix.</summary>
    public delegate Outcome Reader(string file, string instruction);

    /// <summary>The file beside nst's machine file that keeps, per document, the hash of its text as the reader left it.</summary>
    public static string MarksFile() => Path.Combine(Path.GetDirectoryName(Settings.Full(Settings.Value("MachineFile")))!, "stranger-reads.json");

    /// <summary>What the reader is told, for a report or for an explanation document named name.</summary>
    public static string Instruction(bool report, string name)
    {
        var top = report
            ? "about three lines: each branch of a choice by its name and one line of what it means, or else the three things he must know"
            : "one or two sentences: what he opens now and what he then sees";
        var last = report ? "the last section before ## 문제, 출처와 한계" : "one last line of ## 확인 that starts with 아직:";
        var length = report ? "A report is two or three screens, about 8 KB" : "An explanation document is one screen, about 2 KB";
        var kept = report
            ? "the ## 문제 section with its numbered questions and its > [!question]- 답 callout, each option's four-character key"
            : "the three headings ## 무엇을, ## 왜 and ## 확인, in that order";
        return string.Join('\n',
            $"You read one document, {name}, in this folder, as a stranger: you know nothing of the work it came from, of the order that asked for it, or of the people who wrote it, and you have only this file. Its reader is the owner, 현호님, who reads Korean and reads it to know or to choose; he does not read code.",
            "Read the file, then rewrite it in place with Edit or Write, in plain Korean, keeping its form, and fix only these four things:",
            "1. Words a stranger does not know: a nickname its writers made up, such as a short name for an answer file, an abbreviation, a term never explained. Say it in plain words, or explain it once where it first comes.",
            "2. Code names: a class, method, field, setting, file path, test name or test count, commit id, branch name, order number. Take each out of the body and say what he sees or does instead; move the name itself to the hidden layer, a line %% ... %% at the document's end.",
            $"3. Telling of the process: how the work went, who said what at what time, what was tried, what was not checked. Keep in the body only what he must know to choose or to look; move a limit or an unchecked source to {last}, and the rest to the hidden layer.",
            $"4. A conclusion missing from the top: before the first ## heading stands all he must know or choose, {top}. When the body holds a conclusion or a choice the top does not, bring it up there.",
            $"Length: {length}. When it is longer, shorten by moving, never by dropping: lose no fact. A fact that leaves the body goes to {last} or to the hidden layer.",
            $"Keep as they are: the first # title line, {kept}, every link's address, and every %% hidden line already there. Write no bare # followed by a number.",
            report
                ? "nst checks the report after you and refuses one that still holds any of these, so fix them too: take out a 틀 hint of the report template left in, the hidden %% 틀: line too, the one hidden line you do not keep; move a commit id or an order number written in the body, such as order 273 or 주문 273, to the hidden layer and say there what he sees instead; and make the top, under the title and before the first ## heading, three to twelve lines, by bringing a conclusion up or moving lines down under a heading."
                : "nst checks the document after you and refuses one with no line of its own words above ## 무엇을, so when that top line is missing, write it.",
            "Change no other file and make none. When the document already reads so, change nothing. End with one line: rewrote, or unchanged.");
    }

    /// <summary>Runs the stranger's read of the document at path once for its text as it stands, and returns the lines to print:
    /// none when the reader already left this very text, one saying what the read did, or one saying it failed and nst goes on.</summary>
    /// <param name="report">Whether the document is a report; else it is an explanation document.</param>
    /// <param name="marks">The file that keeps the hash of each document as the reader left it.</param>
    public static IReadOnlyList<string> Before(string path, bool report, Reader reader, string marks) => Before(path, report, reader, marks, out _);

    /// <summary>Before, with failed set when the read did not run to its end, so the caller knows the document was not fixed.</summary>
    public static IReadOnlyList<string> Before(string path, bool report, Reader reader, string marks, out bool failed)
    {
        var key = Path.GetFullPath(path).ToLowerInvariant();
        failed = true;
        Outcome outcome;
        string before;
        try
        {
            before = Hash(path);
            if (Marks(marks)[key] is JsonValue seen && seen.TryGetValue<string>(out var hash) && hash == before) { failed = false; return []; }
            outcome = reader(path, Instruction(report, Path.GetFileName(path)));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception) { return [Failed(path, e.Message)]; }
        if (!outcome.Ok) return [Failed(path, outcome.Said)];
        try
        {
            var after = Hash(path);
            var all = Marks(marks);
            all[key] = after;
            if (Path.GetDirectoryName(marks) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            File.WriteAllText(marks, all.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            failed = false;
            return [after == before
                ? $"nst: the stranger's read left {path} as it was"
                : $"nst: the stranger's read rewrote {path}{(outcome.Said.Length > 0 ? " (" + ChatWindow.Line(outcome.Said) + ")" : "")}: read it again before you say what it holds"];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return [Failed(path, e.Message)]; }
    }

    /// <summary>The one line a read that did not run to its end leaves: nst goes on without it.</summary>
    static string Failed(string path, string why) =>
        $"nst: the stranger's read of {path} failed ({ChatWindow.Line(why)}); nst goes on without it, and the next call on this text tries it again";

    /// <summary>The SHA-256 of the file at path, in hex.</summary>
    static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>The marks kept in file, empty when it is missing or cannot be read as an object.</summary>
    static JsonObject Marks(string file)
    {
        if (!File.Exists(file)) return new JsonObject();
        try { return JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { return new JsonObject(); }
    }

    /// <summary>The Claude Code tools the reader gets: it reads and rewrites the one file, and reaches nothing else.</summary>
    static readonly string[] Tools = ["Read", "Edit", "Write"];

    /// <summary>How long the output of a read that ended may still take to arrive.</summary>
    const int DrainMs = 5000;

    /// <summary>The reader nst runs: Claude Code on Sonnet, non-interactive, as engine-check starts it, in a new folder under
    /// Home's tmp/stranger-read that holds a copy of the document and nothing else, so it knows neither the work nor the order;
    /// the text before the read is kept beside that folder, and the copy it rewrote replaces the document. A run past
    /// StrangerReadTimeoutMs is ended and counts as failed.</summary>
    public static Reader Engine(IReadOnlyDictionary<string, IReadOnlyList<string>> machine, string home) => (file, instruction) =>
    {
        if (MachineSetup.Engine(machine, sonnet: false) is not { Count: > 0 } program) return new Outcome(false, $"no AgentProgram in this machine's file ({Settings.Value("MachineFile")})");
        var limit = Settings.Positive("StrangerReadTimeoutMs");
        var root = Path.Combine(home, "tmp", "stranger-read");
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6];
        var folder = Path.Combine(root, stamp);
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, Path.GetFileName(file));
        var kept = Path.Combine(root, stamp + "_before_" + Path.GetFileName(file));
        File.Copy(file, copy);
        File.Copy(file, kept);
        var start = new ProcessStartInfo(program[0])
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        string[] args =
        [
            "--model", "sonnet", "-p", "--output-format", "text",
            "--tools", string.Join(',', Tools), "--setting-sources", "project,local", "--strict-mcp-config", "--disable-slash-commands",
            "--permission-mode", "acceptEdits", "--disallowedTools", .. ClaudeEngine.Denied,
        ];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var (name, value) in ClaudeEngine.Variables) start.Environment[name] = value;
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program[0]} did not start");
        var said = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        // The instruction goes on standard input, as engine-check's prompt does, so none outgrows a Windows command line.
        try { process.StandardInput.Write(instruction); process.StandardInput.Close(); }
        catch (IOException) { }
        var ended = process.WaitForExit(limit);
        if (!ended) process.Kill(entireProcessTree: true);
        Task.WaitAll([said, errors], DrainMs);
        if (!ended) return new Outcome(false, $"it did not end within {limit} ms, StrangerReadTimeoutMs");
        if (process.ExitCode != 0)
        {
            var text = ((said.IsCompletedSuccessfully ? said.Result : "") + (errors.IsCompletedSuccessfully ? errors.Result : "")).Trim();
            return new Outcome(false, $"Claude Code ended with exit code {process.ExitCode}: {(text.Length > 200 ? text[^200..] : text)}");
        }
        if (!File.Exists(copy) || File.ReadAllText(copy).Trim().Length == 0) return new Outcome(false, "the reader left the document empty, so it was not taken");
        if (File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(file))) return new Outcome(true, "");
        File.Copy(copy, file, overwrite: true);
        return new Outcome(true, $"the text before it is kept at {kept}");
    };
}
