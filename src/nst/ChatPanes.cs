using System.Globalization;
using System.Text;

namespace Nst;

/// <summary>The two panes of the chat tab, both over the session's WindowLedger: the view draws its lines in the upper pane, and the
/// input pane below takes what the owner types and posts it there. Neither talks to the producer; the chat window does.</summary>
public static class ChatPanes
{
    /// <summary>How many earlier lines the view shows when it opens.</summary>
    const int Shown = 30;

    /// <summary>How long the view waits between looks at the ledger.</summary>
    const int LookMs = 200;

    /// <summary>What clears a pane and its scrollback and puts the cursor at its top, so a pane shows only what nst draws next.</summary>
    public const string Clear = "\x1b[2J\x1b[3J\x1b[H";

    /// <summary>The name the owner goes by in the chat: the machine file's OwnerName, else "owner".</summary>
    static string OwnerWord(IReadOnlyDictionary<string, IReadOnlyList<string>> machine) =>
        machine.TryGetValue("OwnerName", out var name) && name.Count == 1 && name[0].Length > 0 ? name[0] : "owner";

    /// <summary>Draws the ledger's lines on screen from a thread of its own until stop is set: the last Shown at once, then each
    /// new one as it comes, as [HH:MM] who: text, a text of several lines indented under its first, and each reply right under the
    /// message of his it answers. A reply that comes after other lines cannot go under its message by being added at the bottom, so
    /// the screen is drawn again, its last Shown lines in that order.</summary>
    public static Thread View(WindowLedger ledger, TextWriter screen, string owner, CancellationToken stop)
    {
        var thread = new Thread(() =>
        {
            var seen = new List<WindowLedger.Message>(ledger.After(""));
            var last = seen.Count > 0 ? seen[^1].Id : "";
            var drawn = Threaded(seen);
            Draw(screen, drawn.TakeLast(Shown), owner);
            while (!stop.IsCancellationRequested)
            {
                var come = ledger.After(last);
                if (come.Count > 0)
                {
                    seen.AddRange(come);
                    last = come[^1].Id;
                    var now = Threaded(seen);
                    // Lines that only add at the bottom are added; a reply that goes higher up draws the screen again.
                    if (now.Count >= drawn.Count && now.Take(drawn.Count).Select(t => t.Line.Id).SequenceEqual(drawn.Select(t => t.Line.Id)))
                        Draw(screen, now.Skip(drawn.Count), owner);
                    else
                    {
                        screen.Write("\x1b[2J\x1b[3J\x1b[H");
                        Draw(screen, now.TakeLast(Shown), owner);
                    }
                    drawn = now;
                }
                stop.WaitHandle.WaitOne(LookMs);
            }
        }) { IsBackground = true, Name = "chat view" };
        thread.Start();
        return thread;
    }

    /// <summary>The messages in the order the view draws them: each in the order posted, except a reply, which stands right after the
    /// message of his it answers and the replies to it before it; Under tells it is drawn there. A reply whose message is not among
    /// them stays where it was posted.</summary>
    internal static List<(WindowLedger.Message Line, bool Under)> Threaded(IReadOnlyList<WindowLedger.Message> all)
    {
        var ids = all.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var replies = all.Where(m => m.Re is { } re && re != m.Id && ids.Contains(re)).GroupBy(m => m.Re!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var order = new List<(WindowLedger.Message, bool)>();
        foreach (var m in all)
        {
            if (m.Re is { } re && re != m.Id && ids.Contains(re)) continue;
            order.Add((m, false));
            if (replies.TryGetValue(m.Id, out var under)) order.AddRange(under.Select(r => (r, true)));
        }
        return order;
    }

    static void Draw(TextWriter screen, IEnumerable<(WindowLedger.Message Line, bool Under)> lines, string owner)
    {
        foreach (var (m, under) in lines) Draw(screen, m, owner, under);
    }

    /// <summary>The head say puts on a reply: his line's time, HH:mm:ss, then a space.</summary>
    static readonly System.Text.RegularExpressions.Regex ReplyHead = new(@"\A\d{2}:\d{2}:\d{2} ", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    static void Draw(TextWriter screen, WindowLedger.Message m, string owner, bool under)
    {
        var time = DateTime.TryParse(m.At, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.ToString("HH:mm", CultureInfo.InvariantCulture) : "--:--";
        var who = m.Kind == "in" ? owner : m.Who;
        var lead = under ? "  └ " : "";
        // A reply drawn under its line already stands by the line's time, so the time say put at its head is not drawn again.
        var words = under && ReplyHead.Match(m.Text) is { Success: true } head ? m.Text[head.Length..] : m.Text;
        var text = words.ReplaceLineEndings("\n").Replace("\n", "\n        " + (under ? "    " : ""));
        screen.WriteLine($"{lead}[{time}] {who}: {text}");
    }

    [NstAction("chat-view", "print the last lines of a chat window as the chat tab's view draws them, each reply right under the message of his it answers: window, a folder, reads a chat window kept in nst's shape, such as skim's, instead of nst's own; count, a number from 1, how many lines, 30 when left out")]
    public static int ViewOnce(TextWriter output, string window = "", string count = "30")
    {
        var folder = HisLines.Window(window);
        if (!Directory.Exists(Path.Combine(folder, "msgs"))) { output.WriteLine($"{folder} holds no chat window (no msgs folder)"); return 1; }
        if (!int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var many) || many < 1) { output.WriteLine($"count {count} is not a whole number from 1"); return 1; }
        Draw(output, Threaded(new WindowLedger(folder).After("")).TakeLast(many), OwnerWord(Settings.Machine()));
        return 0;
    }

    [NstAction("chat-input", "run the chat tab's input pane in this terminal: Enter sends the line to the chat, Shift+Enter or Alt+Enter starts a new line, and Ctrl+V or Alt+V pastes the clipboard's picture as its saved path", 8)]
    public static int Input(TextWriter output)
    {
        if (Console.IsInputRedirected) { output.WriteLine("nst: the chat input runs in a terminal, such as the chat tab nst up opens"); return 1; }
        var machine = Settings.Machine();
        var home = AgentPanes.Home(machine, Environment.CurrentDirectory);
        var ledger = new WindowLedger(WindowLedger.Folder(AgentPanes.SessionName(home)));
        var owner = OwnerWord(machine);
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var line = new StringBuilder();
        // The pane shows only the line being typed: the launch line the shell echoed goes now, and a sent line goes once sent,
        // as the chat pane above shows it.
        output.Write(Clear + "> ");
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            var alt = (key.Modifiers & ConsoleModifiers.Alt) != 0;
            var ctrl = (key.Modifiers & ConsoleModifiers.Control) != 0;
            if (key.Key == ConsoleKey.Enter)
            {
                // Text the terminal pastes arrives as keys at once, so an Enter with more keys behind it is a line of the paste.
                if ((key.Modifiers & (ConsoleModifiers.Shift | ConsoleModifiers.Alt | ConsoleModifiers.Control)) != 0 || Console.KeyAvailable)
                {
                    line.Append('\n');
                    output.Write("\n  ");
                    continue;
                }
                var text = line.ToString().Trim();
                if (text.Length > 0) ledger.Owner(owner, text);
                line.Clear();
                output.Write(Clear + "> ");
                continue;
            }
            if (key.KeyChar == '\x16' || (key.Key == ConsoleKey.V && alt && !ctrl))
            {
                var file = OperatingSystem.IsWindows() ? Paste.Save(new WindowsClipboard(), home, DateTime.Now) : null;
                var put = file ?? "";
                if (file is null) output.Write(" (the clipboard holds no picture) ");
                line.Append(put);
                output.Write(put);
                continue;
            }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (line.Length == 0 || line[^1] == '\n') continue;
                var cut = char.IsLowSurrogate(line[^1]) && line.Length > 1 ? 2 : 1;
                var gone = line.ToString(line.Length - cut, cut);
                line.Length -= cut;
                var width = Wide(gone[0]) ? 2 : 1;
                output.Write(new string('\b', width) + new string(' ', width) + new string('\b', width));
                continue;
            }
            if (key.KeyChar == '\0' || char.IsControl(key.KeyChar)) continue;
            line.Append(key.KeyChar);
            output.Write(key.KeyChar);
        }
    }

    /// <summary>Whether c takes two columns on a terminal: Hangul, CJK and fullwidth forms.</summary>
    static bool Wide(char c) => c is >= 'ᄀ' and <= 'ᅟ' or >= '⺀' and <= '꓏' or >= '가' and <= '힣' or >= '豈' and <= '﫿' or >= '︰' and <= '﹏' or >= '＀' and <= '｠' or >= '￠' and <= '￦';
}
