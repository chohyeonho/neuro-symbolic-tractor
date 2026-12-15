using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The ledger of his corrections still open in a chat window: the producer opens one by the time of his line, nst lines
/// and nst wait show it under his unanswered lines until it is closed, and closing it takes the four items of the report
/// (작동 원인, 바꾼 대상, 실제 조치, 검증) and the rule it changed: the case goes whole into that rule's history, kept apart from the
/// rule and read only on purpose, the four items are handed back for the report, and the entry leaves the ledger.</summary>
/// <remarks>The ledger is corrections.json in the window folder, beside msgs: a list of the open entries, each with his line's
/// time and words. Nothing reads or judges the four items; closing needs only that each is given.</remarks>
public static class Corrections
{
    /// <summary>The four items a correction is closed with, in the order the report gives them.</summary>
    static readonly string[] Items = ["작동 원인", "바꾼 대상", "실제 조치", "검증"];

    /// <summary>One open correction: the time of his line and his words in it.</summary>
    public sealed record Entry(DateTime At, string Words);

    static string FileOf(string window) => Path.Combine(window, "corrections.json");

    /// <summary>The open corrections of window, oldest first.</summary>
    public static List<Entry> Open(string window)
    {
        var file = FileOf(window);
        if (!File.Exists(file)) return [];
        var list = new List<Entry>();
        foreach (var node in JsonNode.Parse(File.ReadAllText(file, TextFile.Utf8)) as JsonArray ?? [])
            if (DateTime.TryParseExact((string?)node?["at"], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                list.Add(new(at, (string?)node!["words"] ?? ""));
        return [.. list.OrderBy(e => e.At)];
    }

    /// <summary>Writes the open corrections of window, and removes the ledger when none is open.</summary>
    static void Save(string window, List<Entry> open)
    {
        var file = FileOf(window);
        if (open.Count == 0) { File.Delete(file); return; }
        var list = new JsonArray([.. open.OrderBy(e => e.At).Select(e => (JsonNode)new JsonObject { ["at"] = Time(e.At), ["words"] = e.Words })]);
        var part = file + ".part";
        File.WriteAllText(part, list.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
        File.Move(part, file, overwrite: true);
    }

    static string Time(DateTime at) => at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>The open corrections as nst lines and nst wait show them under his unanswered lines; empty when none is open.</summary>
    public static string Block(string window)
    {
        List<Entry> open;
        try { open = Open(window); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return $"nst could not read the open corrections in {window}: {e.Message}\n"; }
        if (open.Count == 0) return "";
        return "Corrections of his still open, oldest first; each stays here until nst correction-close gives its 작동 원인, 바꾼 대상, 실제 조치 and 검증:\n"
            + string.Join("\n", open.Select(e => $"[{Time(e.At)}] " + string.Join("\n  ", e.Words.ReplaceLineEndings("\n").Split('\n')))) + "\n";
    }

    [NstAction("correction-open", "open a correction of his in the ledger of open corrections: at is his line's full time, yyyy-MM-dd HH:mm:ss, and his words are read from that line of the window; nst lines and nst wait show it under his unanswered lines until nst correction-close closes it; window, a folder, keeps the ledger of a chat window kept in nst's shape, such as skim's, instead of nst's own", 4)]
    public static int OpenOne(TextWriter output, string at, string window = "")
    {
        var folder = HisLines.Window(window);
        if (!DateTime.TryParseExact(at.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) { output.WriteLine($"at {at} is not yyyy-MM-dd HH:mm:ss, his line's full time"); return 1; }
        var lines = HisLines.Since(folder, time.AddMinutes(-10)).Where(m => m.His && m.At == time).ToList();
        if (lines.Count == 0) { output.WriteLine($"no line of his at {Time(time)} in {folder}"); return 1; }
        var open = Open(folder);
        if (open.Any(e => e.At == time)) { output.WriteLine($"the correction of {Time(time)} is open already"); return 0; }
        var words = string.Join("\n", lines.Select(m => m.Text));
        open.Add(new(time, words));
        Save(folder, open);
        output.WriteLine($"opened the correction of {Time(time)} in {FileOf(folder)}:");
        output.WriteLine(words);
        return 0;
    }

    [NstAction("correction-close", "close his correction at, his line's full time, with the rule it changed and the four items of the report, each given: cause (작동 원인), changed (바꾼 대상), done (실제 조치) and check (검증); his words and the four items go whole into that rule's history, knowledge/history/<rule> 경위.md of nst's checkout, committed alone, so no case is lost though recall never shows it; then the entry leaves the ledger and the four items are printed for your report; window as correction-open", 4)]
    public static int Close(TextWriter output, string at, string rule, string cause, string changed, string done, string check, string window = "")
    {
        var folder = HisLines.Window(window);
        if (!DateTime.TryParseExact(at.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) { output.WriteLine($"at {at} is not yyyy-MM-dd HH:mm:ss, his line's full time"); return 1; }
        var open = Open(folder);
        var entry = open.FirstOrDefault(e => e.At == time);
        if (entry is null) { output.WriteLine($"no open correction at {Time(time)} in {FileOf(folder)}"); return 1; }
        string[] given = [cause, changed, done, check];
        var missing = Items.Where((_, i) => given[i].Trim().Length == 0).ToList();
        if (missing.Count > 0) { output.WriteLine($"the correction of {Time(time)} stays open: closing it takes all four items, and {string.Join(", ", missing)} {(missing.Count == 1 ? "is" : "are")} not given"); return 1; }
        if (rule.Trim().Length == 0) { output.WriteLine($"the correction of {Time(time)} stays open: closing it takes the rule whose history keeps it"); return 1; }
        // The case goes whole into the rule's history before the entry leaves the ledger, so nothing of it is lost.
        var said = Settings.Machine().TryGetValue("OwnerName", out var name) && name.Count == 1 ? name[0] : "owner";
        var record = $"## {Time(time)} 지적\n\n{said}: \"{entry.Words.ReplaceLineEndings(" / ")}\"\n\n" + string.Concat(Items.Select((item, i) => $"- {item}: {given[i].Trim()}\n"));
        if (RuleNotes.AddHistory(rule, record, $"History of {rule.Trim()}: his correction of {Time(time)}") is { } why) { output.WriteLine($"the correction of {Time(time)} stays open: its history was not kept: {why}"); return 1; }
        open.Remove(entry);
        Save(folder, open);
        output.WriteLine($"closed the correction of {Time(time)}: kept whole in {RuleNotes.HistoryFile(rule)} and removed from the ledger; for your report:");
        for (var i = 0; i < Items.Length; i++) output.WriteLine($"- {Items[i]}: {given[i].Trim()}");
        return 0;
    }

    [NstAction("corrections", "print the corrections of his still open, oldest first, each with his line's time and words; window as correction-open", 4)]
    public static int List(TextWriter output, string window = "")
    {
        var folder = HisLines.Window(window);
        var block = Block(folder);
        output.Write(block.Length > 0 ? block : $"no correction of his is open in {folder}\n");
        return 0;
    }
}
