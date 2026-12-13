using System.Text.RegularExpressions;

namespace Nst;

/// <summary>The one place a bare #number is found in text he reads in Obsidian, where # and digits, with a Korean particle after
/// them or not, show as a tag chip, as #87을 does.</summary>
/// <remarks>A link's text and target, a code span and the hidden layer are not shown as tags, so a number there is left alone;
/// the hidden layer is the caller's to leave out, as it reads lines.</remarks>
public static partial class HashNumbers
{
    /// <summary>The rule, as nst says it to the engine and in a refusal.</summary>
    public const string Rule = "in text he reads in Obsidian, such as his decision list and a report, never write a bare # and a number, which Obsidian shows as a tag, as #87을 does; write PR 87, or a link [#87](url)";

    /// <summary>A Markdown link, its text and its target, or a code span: places a #number is not a tag.</summary>
    [GeneratedRegex(@"!?\[[^\]]*\]\([^)]*\)|\[[^\]]*\]\[[^\]]*\]|`[^`]*`|<https?://[^>]*>|https?://\S+")]
    private static partial Regex NotTag();

    /// <summary>A # with digits after it that does not follow a letter, a digit, &amp; or /, as in a URL or an HTML entity.</summary>
    [GeneratedRegex(@"(?<![\p{L}\p{N}_&/])#\p{N}+\S*")]
    private static partial Regex Bare();

    /// <summary>The first bare #number in text with what follows it up to a space, as #87을; null when none.</summary>
    public static string? First(string text) => Bare().Match(NotTag().Replace(text, " ")) is { Success: true } m ? m.Value : null;

    /// <summary>Why text, named name, cannot stand as written, in one English line; null when it holds no bare #number.</summary>
    public static string? Refusal(string name, string text) =>
        First(text) is { } found ? $"{name} writes {found} bare, which Obsidian shows as a tag; {Rule}" : null;
}
