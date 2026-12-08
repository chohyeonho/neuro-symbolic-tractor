namespace Nst;

/// <summary>Reads a shell call as plain commands of plain words, the one form bash and PowerShell read alike.</summary>
/// <remarks>Anything else, such as a variable, an escape, a redirection or a group, is not read: Read names it instead.</remarks>
public static class Shell
{
    /// <summary>The commands in call, each a list of words, or why nst does not read the call.</summary>
    /// <remarks>Commands are joined by ;, &amp;&amp;, ||, | or a new line, and only a space or a tab parts words. A word is either plain characters
    /// or one whole quoted string: single quotes holding no double quote and not ending in a backslash, or double quotes holding no $, backtick or backslash.</remarks>
    public static (List<List<string>> Commands, string? Unread) Read(string call)
    {
        foreach (var c in call)
            if (Control(c))
                return ([], $"the control character U+{(int)c:X4}, which PowerShell may read as a new statement or a space where bash reads part of a word");
        var commands = new List<List<string>>();
        var words = new List<string>();
        var i = 0;
        while (i < call.Length)
        {
            var c = call[i];
            var next = i + 1 < call.Length ? call[i + 1] : '\0';
            if (c is ' ' or '\t') i++;
            else if (c is '\n' or ';' or '|' || c == '&' && next == '&')
            {
                if (words.Count > 0) commands.Add(words);
                else if (c != '\n') return ([], $"{c} with no command before it");
                words = [];
                i += c is '&' or '|' && next == c ? 2 : 1;
            }
            else if (c is '\'' or '"')
            {
                var end = call.IndexOf(c, i + 1);
                if (end < 0) return ([], "an unclosed quote");
                var text = call[(i + 1)..end];
                if (text.Length == 0) return ([], "an empty quoted word, which Windows PowerShell drops");
                if (c == '"' && text.IndexOfAny(['$', '`', '\\']) >= 0) return ([], "$, a backtick or a backslash inside double quotes");
                if (c == '\'' && (text.Contains('"') || text.EndsWith('\\')))
                    return ([], "a double quote inside single quotes, or a backslash ending them, which Windows PowerShell hands a program as more arguments");
                if (text.IndexOfAny(Typographic) >= 0) return ([], "a typographic quote, which PowerShell reads as a quote");
                if (end + 1 < call.Length && !Ends(call[end + 1])) return ([], "a quoted string joined to more text");
                if (OtherTilde(text)) return ([], "a ~ other than the home folder");
                if (text == "--%") return ([], "--%, after which PowerShell reads the rest as it is, even quoted");
                words.Add(text);
                i = end + 1;
            }
            else
            {
                var start = i;
                while (i < call.Length && Plain(call[i])) i++;
                if (i == start || i < call.Length && !Ends(call[i])) return ([], $"{call[i]} as written");
                var word = call[start..i];
                if (word[0] == '@') return ([], "a word starting with @, which PowerShell reads as a variable");
                if (word == "--%") return ([], "--%, after which PowerShell reads the rest as it is");
                if (OtherTilde(word)) return ([], "a ~ other than the home folder");
                words.Add(word);
            }
        }
        if (words.Count > 0) commands.Add(words);
        return (commands, null);
    }

    /// <summary>Whether word holds a ~ other than a leading home folder, such as an 8.3 short name's, quoted or not.</summary>
    static bool OtherTilde(string word) => word.IndexOf('~') > 0 || word[0] == '~' && word.Length > 1 && word[1] != '/';

    static readonly char[] Typographic = ['‘', '’', '‚', '‛', '“', '”', '„'];

    static bool Plain(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or ':' or '=' or '+' or '@' or '~';

    static bool Ends(char c) => c is ' ' or '\t' or '\n' or ';' or '|' or '&';

    /// <summary>Whether c is a control character or a Unicode line or paragraph separator, but a tab or a new line.</summary>
    /// <remarks>PowerShell reads a lone CR as a new statement and VT, FF, NUL, NEL or a separator as a space, where bash reads part
    /// of a word; quoted, both read text, but a NUL ends a program argument, so they are refused there too.</remarks>
    static bool Control(char c) => c is not ('\t' or '\n')
        && (char.IsControl(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator);
}
