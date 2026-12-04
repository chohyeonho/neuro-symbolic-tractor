using System.Text;

namespace Nst;

/// <summary>Reads a shell command as a list of plain commands, each a list of words with quotes removed.</summary>
/// <remarks>It reads only the shell form that bash and PowerShell read the same way. Anything else, such as control flow,
/// groups, substitutions, here-docs or an escape whose meaning differs between shells, it does not read and names instead.</remarks>
public static class Shell
{
    /// <summary>A plain command: its words and the separator before it (empty, ;, newline, &amp;, |, &amp;&amp; or ||).</summary>
    public sealed record Command(List<string> Words, string Before);

    /// <summary>Words that start control flow or change how the next words run, in bash or PowerShell.</summary>
    static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "then", "else", "elif", "fi", "for", "foreach", "while", "until", "do", "done", "case", "esac", "select",
        "function", "filter", "workflow", "switch", "trap", "try", "catch", "finally", "time", "coproc", "!",
        "alias", "set-alias", "new-alias", "sal", "nal",
    };

    /// <summary>The plain commands in command, or why it is not one nst reads; cmd is true for text cmd.exe will read.</summary>
    public static (List<Command> Commands, string? Unread) Read(string command, bool cmd = false)
    {
        var commands = new List<Command>();
        var words = new List<string>();
        var word = new StringBuilder();
        var inWord = false;
        var quote = '\0';
        var before = "";
        void EndWord() { if (inWord) words.Add(word.ToString()); word.Clear(); inWord = false; }
        void EndCommand(string next)
        {
            EndWord();
            if (words.Count > 0) { commands.Add(new(words, before)); before = next; }
            // Separators with no command between them: the first command keeps none, and mixed ones read as ;.
            else if (before.Length > 0 && before != next) before = ";";
            words = [];
        }
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            var next = i + 1 < command.Length ? command[i + 1] : '\0';
            if (c is '‘' or '’' or '‚' or '‛' or '“' or '”' or '„')
                return ([], "a typographic quote, which PowerShell reads as a quote and bash as a letter");
            if (quote == '\'')
            {
                if (c != '\'') { word.Append(c); continue; }
                if (next == '\'') return ([], "'' inside single quotes, which PowerShell reads as one quote and bash as two");
                quote = '\0';
            }
            else if (quote == '"')
            {
                if (c == '"')
                {
                    if (next == '"') return ([], "\"\" inside double quotes, which PowerShell reads as one quote and bash as two");
                    quote = '\0';
                }
                else if (c == '`') return ([], "a backtick, a substitution in bash and an escape in PowerShell");
                else if (c == '$' && next is '(' or '{') return ([], "a substitution, whose commands run in their own folder and order");
                else if (c == '\\' && next is '"' or '\\' or '$' or '`' or '\n' or '\r' or '\0')
                    return ([], "a backslash escape inside double quotes, which bash reads and PowerShell does not");
                else if (cmd && c == '%') return ([], "a cmd variable");
                else word.Append(c);
            }
            else if (c is '\'' or '"')
            {
                if (cmd && c == '\'') return ([], "a single quote, which cmd reads as a letter");
                if (c == '\'' && word.Length > 0 && word[^1] == '$' || c == '"' && word.Length > 0 && word[^1] == '$')
                    return ([], "$'...' or $\"...\" quoting, which bash expands and PowerShell does not");
                if (word.ToString() == "@") return ([], "a PowerShell here-string");
                quote = c;
                inWord = true;
            }
            else if (c is '(' or ')' or '{' or '}') return ([], "a group, subshell, substitution, script block or brace expansion");
            else if (c == '`') return ([], "a backtick, a substitution in bash and an escape in PowerShell");
            else if (c == '<' && next == '<') return ([], "a here-doc or here-string");
            else if (c == '\\')
            {
                // bash drops the backslash and PowerShell keeps it; both keep the word whole, and the guard judges both readings.
                if (!(char.IsLetterOrDigit(next) || next is '/' or '.' or '_' or '-' or ':' or '~' or '+' or ',' or '@' or '='))
                    return ([], "a backslash before a space, quote, separator or line end, which bash and PowerShell split differently");
                word.Append(c);
                inWord = true;
            }
            else if (cmd && c is '^' or '%' or '!') return ([], $"cmd's {c}, an escape or variable nst does not read");
            else if (c is '&' or '|' && next == c) { EndCommand(new string(c, 2)); i++; }
            else if (c is ';' or '&' or '|' or '\n') EndCommand(c.ToString());
            else if (char.IsWhiteSpace(c)) EndWord();
            else { word.Append(c); inWord = true; }
        }
        if (quote != '\0') return ([], "an unclosed quote");
        EndCommand("");
        foreach (var (w, _) in commands)
        {
            var at = 0;
            while (at < w.Count - 1 && Prefixes.Contains(w[at]) && !w[at + 1].StartsWith('-')) at++;
            if (Keywords.Contains(w[at]) || Prefixes.Contains(w[at])) return ([], $"{w[at]} as written");
        }
        return (commands, null);
    }

    /// <summary>Words that run the command after them as it is; any option after one is not read.</summary>
    static readonly HashSet<string> Prefixes = ["sudo", "command", "exec", "builtin", "noglob", "nocorrect", "."];

    /// <summary>The ways a shell may read words: as written, as PowerShell does, and with bash's backslash escapes removed.</summary>
    /// <remarks>The guard judges every reading, so a backslash cannot hide a program or a path from it.</remarks>
    public static IEnumerable<List<string>> Readings(List<string> words)
    {
        yield return words;
        if (words.Any(w => w.Contains('\\'))) yield return [.. words.Select(w => w.Replace("\\", ""))];
    }

    /// <summary>The program a command runs, lower case, without its folder or .exe, past the prefixes and variable assignments.</summary>
    public static (string Program, List<string> Args) Program(List<string> words)
    {
        var i = 0;
        while (i < words.Count - 1 && (Prefixes.Contains(words[i]) || words[i].Contains('='))) i++;
        var name = Path.GetFileName(words[i].Replace('\\', '/')).ToLowerInvariant();
        if (name.EndsWith(".exe")) name = name[..^4];
        return (name, words[(i + 1)..]);
    }
}
