using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>His lines on their way into a Claude Code nst set up, whatever it is running: the PostToolUse hook claude-settings writes
/// runs this after every tool call, and the lines of his that came since that session last saw them come in that tool's result, so a
/// line reaches the producer at its next tool call instead of when it next looks.</summary>
/// <remarks>Each session keeps its own cursor in the window folder, under heard, the name of the last message it was shown past, so a
/// line shows once to each session. Nothing is printed when no line came, so a tool call with nothing new carries nothing.</remarks>
public static class Heard
{
    /// <summary>The action the hook runs, so claude-settings finds its own hook among the others of a folder.</summary>
    public const string Action = "heard";

    /// <summary>The folder under the window that keeps each session's cursor.</summary>
    const string Cursors = "heard";

    /// <summary>A message file that cannot be read yet is waited for this long, as one still being written, before it is passed over.</summary>
    static readonly TimeSpan Writing = TimeSpan.FromSeconds(10);

    [NstAction(Action, "print the lines of his in the chat window that came since this Claude Code session last saw them, verbatim with their full time, and nothing when none came: the PostToolUse hook claude-settings writes runs it after every tool call, so the lines come in that tool's result; it reads the hook's JSON on standard input, keeps a cursor per session_id in the window folder so a line shows once, and answers as the hook's additionalContext; a session's first call shows the lines since its transcript began; window, a folder, reads a chat window kept in nst's shape, such as skim's, instead of nst's own, which is the one of the project folder's Home in the machine file")]
    public static int Run(TextWriter output, string window = "")
    {
        var payload = Payload();
        var folder = window.Length > 0 ? Path.GetFullPath(Settings.Full(window)) : HisLines.Own(Project(payload));
        if (!Directory.Exists(Path.Combine(folder, "msgs"))) return 0;
        var now = DateTime.Now;
        var session = (string?)payload?["session_id"] is { Length: > 0 } id ? id : "by-hand";
        var came = Take(folder, session, Begun(payload, now));
        if (came.Count == 0) return 0;
        var text = Text(came, FileActions.MaxChars / 2);
        if (payload is null) { output.Write(text); return 0; }
        // Claude Code puts a hook's additionalContext into the model's context beside the tool's result; plain standard output it shows only in its transcript view.
        var eventName = (string?)payload["hook_event_name"] is { Length: > 0 } e ? e : "PostToolUse";
        Reply.Write(output, new JsonObject { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = eventName, ["additionalContext"] = text } });
        return 0;
    }

    /// <summary>The lines of his in folder that came after session's cursor, oldest first, moving the cursor past them; with no cursor
    /// yet, those posted from begun on. A message file that cannot be read stops the cursor before it while it may still be written.</summary>
    public static List<HisLines.Message> Take(string folder, string session, DateTime begun)
    {
        var dir = Directory.CreateDirectory(Path.Combine(folder, Cursors)).FullName;
        using var held = Hold(Path.Combine(dir, Safe(session) + ".cursor"));
        var cursor = new StreamReader(held, new UTF8Encoding(false), false, 256, leaveOpen: true).ReadToEnd().Trim();
        var cut = cursor.Length > 0 ? cursor : ((begun.ToUniversalTime().Ticks - DateTime.UnixEpoch.Ticks) * 100).ToString("D20", CultureInfo.InvariantCulture);
        var msgs = Path.Combine(folder, "msgs");
        var came = new List<HisLines.Message>();
        var last = cursor;
        foreach (var name in Directory.EnumerateFiles(msgs, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => string.CompareOrdinal(n, cut) > 0).Order(StringComparer.Ordinal))
        {
            // Kinds no line of his has are passed over unopened.
            if (name.Split('-') is [_, "out" or "mark" or "report" or "mail", ..]) { last = name; continue; }
            var file = Path.Combine(msgs, name + ".json");
            JsonObject? m;
            try { m = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { m = null; }
            if (m is null)
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < Writing) break;
                last = name;
                continue;
            }
            last = name;
            if (!DateTime.TryParseExact((string?)m["at"], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            var message = new HisLines.Message(name, at, (string?)m["kind"] ?? "", (string?)m["who"] ?? "", (string?)m["to"], (string?)m["text"] ?? "", (string?)m["re"]);
            if (message.His) came.Add(HisLines.Taken(message));
        }
        // A first call with nothing past begun still leaves a cursor, so the next call reads on from begun's place and not from a moved start.
        if (last.Length == 0) last = cut;
        if (last != cursor)
        {
            held.SetLength(0);
            var bytes = Encoding.UTF8.GetBytes(last);
            held.Write(bytes, 0, bytes.Length);
        }
        return came;
    }

    /// <summary>The lines as the hook prints them, each with its full time and its text whole, oldest first; what does not fit in max
    /// characters is left out from the oldest, and a first line names the time of each left out.</summary>
    static string Text(List<HisLines.Message> came, int max)
    {
        var shown = came.Select(HisLines.Shown).ToList();
        var left = 0;
        while (left < shown.Count - 1 && shown.Skip(left).Sum(s => s.Length + 1) > max) left++;
        var head = left > 0 ? $"(left out here for length: {string.Join(", ", came.Take(left).Select(h => h.At.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)))})\n" : "";
        return head + string.Join("\n", shown.Skip(left)) + "\n";
    }

    /// <summary>The hook's JSON on standard input, or null when nothing is piped in or it is not a JSON object, as when run by hand.</summary>
    static JsonObject? Payload()
    {
        if (!Console.IsInputRedirected) return null;
        try
        {
            using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, throwOnInvalidBytes: true));
            var text = input.ReadToEnd();
            return text.Trim().Length == 0 ? null : JsonNode.Parse(text) as JsonObject;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or DecoderFallbackException) { return null; }
    }

    /// <summary>The project folder of the session, whose Home names nst's own window: the folder Claude Code started in, as it tells
    /// every hook, else the cwd the hook's JSON gives, else the current folder.</summary>
    static string Project(JsonObject? payload)
    {
        foreach (var folder in new[] { Environment.GetEnvironmentVariable("CLAUDE_PROJECT_DIR"), (string?)payload?["cwd"] })
            if (folder is { Length: > 0 } && Directory.Exists(folder)) return folder;
        return Environment.CurrentDirectory;
    }

    /// <summary>Since when a session's first call shows lines: when its transcript was made, as the session began, but no earlier than
    /// UnansweredHours back; now when the hook names no transcript.</summary>
    static DateTime Begun(JsonObject? payload, DateTime now)
    {
        var floor = now.AddHours(-Settings.Positive("UnansweredHours"));
        if ((string?)payload?["transcript_path"] is not { Length: > 0 } transcript || !File.Exists(transcript)) return now;
        var made = File.GetCreationTime(transcript);
        return made < floor ? floor : made > now ? now : made;
    }

    /// <summary>The cursor file held alone, so two hooks of one session, run for tool calls side by side, never show a line twice.</summary>
    static FileStream Hold(string file)
    {
        for (var tries = 0; ; tries++)
        {
            try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (tries < 100) { Thread.Sleep(20); }
        }
    }

    /// <summary>A session id as a file name: its letters, digits, dashes and underscores, anything else turned to an underscore.</summary>
    static string Safe(string session) => new([.. session.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_')]);
}
