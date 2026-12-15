using System.Text.RegularExpressions;

namespace Nst;

/// <summary>Finds links to private DJ documents in the PR text of a repository outside DJ, so a PR the team sees does not point at them.</summary>
/// <remarks>Outside DJ means docs.explanations is an absolute path.
/// The origin of the wiki repository holding that folder is the address to block.</remarks>
public static class PrivateDocs
{
    /// <summary>A GitHub remote URL, https or ssh, capturing owner/name.</summary>
    static readonly Regex Remote = new(@"github\.com[:/]([\w.-]+/[\w.-]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase);

    /// <summary>A path into DJ's .wiki folder that is not part of a longer name.</summary>
    static readonly Regex WikiPath = new(@"(?<![\w.])\.wiki/", RegexOptions.IgnoreCase);

    /// <summary>Private wiki owner/name for a repository outside DJ ("" without an origin), else null.</summary>
    public static string? Slug(string repo, Func<string, string[], (int, string)> git)
    {
        var dir = PrGuard.Explanations(repo, git);
        if (dir is null || !Path.IsPathRooted(dir)) return null;
        var (tc, top) = git(dir, ["rev-parse", "--show-toplevel"]);
        return tc != 0 || top.Length == 0 ? "" : Origin(top, git);
    }

    /// <summary>GitHub owner/name of the wiki's origin; "" without one, so only .wiki/ paths are checked.</summary>
    public static string Origin(string wiki, Func<string, string[], (int, string)> git)
    {
        var (rc, url) = git(wiki, ["remote", "get-url", "origin"]);
        var m = rc == 0 ? Remote.Match(url.Trim()) : Match.Empty;
        return m.Success ? m.Groups[1].Value : "";
    }

    /// <summary>Private document links in the text, with line number and matched fragment.</summary>
    public static IEnumerable<(int Line, string Hit)> Hits(string text, string slug)
    {
        var host = slug.Length == 0 ? null
            : new Regex(@"(?:github\.com|githubusercontent\.com)/" + Regex.Escape(slug) + @"(?![\w.-])", RegexOptions.IgnoreCase);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var m = host?.Match(lines[i]);
            if (m is { Success: true }) { yield return (i + 1, m.Value); continue; }
            var w = WikiPath.Match(lines[i]);
            if (w.Success) yield return (i + 1, w.Value);
        }
    }

    /// <summary>Why a private link must go, and how the PR shows its explanation instead, printed after each hit.</summary>
    public static string Why(string slug) =>
        $"A PR in a repo the team sees links to private DJ documents ({(slug.Length > 0 ? slug + ", " : "")}.wiki/). The PR shows its explanation and diagrams inside itself (diagrams as ```mermaid) (owner, 2026-11-28 12:33).";
}
