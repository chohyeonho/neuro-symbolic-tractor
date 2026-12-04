using System.Text;

namespace Nst;

/// <summary>Splits a shell command into simple commands, each a list of words with quotes removed.</summary>
/// <remarks>Reads bash and PowerShell alike. Text inside a heredoc becomes commands too, which only makes the guard stricter.</remarks>
public static class Shell
{
    public static List<List<string>> Commands(string command)
    {
        var commands = new List<List<string>>();
        var words = new List<string>();
        var word = new StringBuilder();
        var inWord = false;
        var quote = '\0';
        void EndWord() { if (inWord) words.Add(word.ToString()); word.Clear(); inWord = false; }
        void EndCommand() { EndWord(); if (words.Count > 0) commands.Add(words); words = []; }
        foreach (var c in command)
        {
            if (quote != '\0') { if (c == quote) quote = '\0'; else word.Append(c); }
            else if (c is '\'' or '"') { quote = c; inWord = true; }
            else if (c is ';' or '&' or '|' or '\n' or '(' or ')' or '{' or '}') EndCommand();
            else if (char.IsWhiteSpace(c)) EndWord();
            else { word.Append(c); inWord = true; }
        }
        EndCommand();
        return commands;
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
