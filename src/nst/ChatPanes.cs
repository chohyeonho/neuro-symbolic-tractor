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

    /// <summary>The name the owner goes by in the chat: the machine file's OwnerName, else "owner".</summary>
    static string OwnerWord(IReadOnlyDictionary<string, IReadOnlyList<string>> machine) =>
        machine.TryGetValue("OwnerName", out var name) && name.Count == 1 && name[0].Length > 0 ? name[0] : "owner";

    /// <summary>Draws the ledger's lines on screen from a thread of its own until stop is set: the last Shown at once, then each
    /// new one as it comes, as [HH:MM] who: text, a text of several lines indented under its first.</summary>
    public static Thread View(WindowLedger ledger, TextWriter screen, string owner, CancellationToken stop)
    {
        var thread = new Thread(() =>
        {
            var last = "";
            var first = ledger.After("");
            if (first.Count > 0) last = first[^1].Id;
            foreach (var m in first.TakeLast(Shown)) Draw(screen, m, owner);
            while (!stop.IsCancellationRequested)
            {
                foreach (var m in ledger.After(last)) { Draw(screen, m, owner); last = m.Id; }
                stop.WaitHandle.WaitOne(LookMs);
            }
        }) { IsBackground = true, Name = "chat view" };
        thread.Start();
        return thread;
    }

    static void Draw(TextWriter screen, WindowLedger.Message m, string owner)
    {
        var time = DateTime.TryParse(m.At, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.ToString("HH:mm", CultureInfo.InvariantCulture) : "--:--";
        var who = m.Kind == "in" ? owner : m.Who;
        var text = m.Text.ReplaceLineEndings("\n").Replace("\n", "\n        ");
        screen.WriteLine($"[{time}] {who}: {text}");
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
        output.Write("> ");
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
                output.WriteLine();
                if (text.Length > 0) ledger.Owner(owner, text);
                line.Clear();
                output.Write("> ");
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
