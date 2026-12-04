using System.Text;

namespace Nst;

/// <summary>Splits a shell command into simple commands, each a list of words with quotes removed.</summary>
/// <remarks>Reads bash and PowerShell alike. Text inside a heredoc becomes commands too, which only makes the guard stricter.</remarks>
public static class Shell
{
    /// <summary>A simple command: its words, the separator before it (empty, ;, newline, &amp;, |, &amp;&amp; or ||), and how many ( ) it sits in.</summary>
    public sealed record Command(List<string> Words, string Before, int Depth);

    public static List<Command> Commands(string command)
    {
        var commands = new List<Command>();
        var words = new List<string>();
        var word = new StringBuilder();
        var inWord = false;
        var quote = '\0';
        var (depth, start, before) = (0, 0, "");
        void EndWord() { if (inWord) words.Add(word.ToString()); word.Clear(); inWord = false; }
        void EndCommand(string next)
        {
            EndWord();
            if (words.Count > 0) { commands.Add(new(words, before, start)); before = next; }
            // Separators with no command between them: the first command keeps none, and mixed ones read as ;.
            else if (before.Length > 0 && before != next) before = ";";
            words = [];
            start = depth;
        }
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            var pair = i + 1 < command.Length && command[i + 1] == c;
            if (quote != '\0') { if (c == quote) quote = '\0'; else word.Append(c); }
            else if (c is '\'' or '"') { quote = c; inWord = true; }
            else if (c == '(') { EndCommand(";"); start = ++depth; }
            else if (c == ')') { EndCommand(";"); start = depth = Math.Max(0, depth - 1); }
            else if (c is '&' or '|' && pair) { EndCommand(new string(c, 2)); i++; }
            else if (c is ';' or '&' or '|' or '\n' or '{' or '}') EndCommand(c.ToString());
            else if (char.IsWhiteSpace(c)) EndWord();
            else { word.Append(c); inWord = true; }
        }
        EndCommand("");
        return commands;
    }

    /// <summary>The ways a shell may read words: as written, with bash's backslash escapes, and with PowerShell's backtick escapes.</summary>
    /// <remarks>The guard judges every reading, so an escape cannot hide a program or a path from it.</remarks>
    public static IEnumerable<List<string>> Readings(List<string> words)
    {
        yield return words;
        foreach (var escape in new[] { '\\', '`' })
            if (words.Any(w => w.Contains(escape)))
                yield return [.. words.Select(w => Unescape(w, escape))];
    }

    static string Unescape(string word, char escape)
    {
        var plain = new StringBuilder();
        for (var i = 0; i < word.Length; i++)
            if (word[i] == escape && i + 1 < word.Length) plain.Append(word[++i]);
            else plain.Append(word[i]);
        return plain.ToString();
    }

    /// <summary>The commands inside $(...) and backticks outside single quotes, which a shell runs before the command around them.</summary>
    /// <remarks>In PowerShell a backtick escapes the next character; reading its text as a command only makes the guard stricter.</remarks>
    public static List<string> Substitutions(string command)
    {
        var found = new List<string>();
        var quote = '\0';
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (quote == '\'') { if (c == '\'') quote = '\0'; }
            else if (c == '\'' && quote == '\0') quote = '\'';
            else if (c == '"') quote = quote == '"' ? '\0' : '"';
            else if (c == '$' && i + 1 < command.Length && command[i + 1] == '(')
            {
                var (depth, j) = (0, i + 1);
                for (; j < command.Length; j++)
                    if (command[j] == '(') depth++;
                    else if (command[j] == ')' && --depth == 0) break;
                found.Add(command[(i + 2)..Math.Min(j, command.Length)]);
                i = j;
            }
            else if (c == '`')
            {
                var end = command.IndexOf('`', i + 1);
                if (end < 0) end = command.Length;
                found.Add(command[(i + 1)..end]);
                i = end;
            }
        }
        return found;
    }

    /// <summary>The program a command runs, lower case, without its folder or .exe, past sudo and variable assignments.</summary>
    public static (string Program, List<string> Args) Program(List<string> words)
    {
        var i = 0;
        while (i < words.Count - 1 && (words[i] is "sudo" or "command" or "exec" || words[i].Contains('='))) i++;
        var name = Path.GetFileName(words[i].Replace('\\', '/')).ToLowerInvariant();
        if (name.EndsWith(".exe")) name = name[..^4];
        return (name, words[(i + 1)..]);
    }
}
