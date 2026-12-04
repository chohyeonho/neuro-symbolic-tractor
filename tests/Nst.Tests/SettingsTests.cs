using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Nst.Tests;

/// <summary>Settings live in one file: a second copy anywhere else fails the build's tests.</summary>
public class SettingsTests
{
    const string Source = "Directory.Build.props";
    static readonly string[] Numbers = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];

    /// <summary>Paths of the files git tracks or would add, relative to the root.</summary>
    static IReadOnlyList<string> Files() =>
        Proc.Run("git", ["ls-files", "--cached", "--others", "--exclude-standard", "-z"], Repo.Root).Out
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(f => File.Exists(Path.Combine(Repo.Root, f))).ToList();

    [Fact]
    public void A_setting_is_written_in_one_place()
    {
        var source = XDocument.Load(Path.Combine(Repo.Root, Source));
        var properties = source.Descendants("PropertyGroup").Elements().Select(e => e.Name.LocalName).ToList();
        // An nst setting is read at run time, so a second copy of it is its value written elsewhere.
        var settings = source.Descendants("NstSetting").Select(s => (
            Name: (string)s.Attribute("Include")!,
            Values: ((string?)s.Attribute("Value") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))).ToList();
        var twice = new List<string>();
        foreach (var file in Files().Where(f => f != Source))
        {
            var text = File.ReadAllText(Path.Combine(Repo.Root, file));
            twice.AddRange(properties.Where(p => text.Contains($"<{p}>")).Select(p => $"{file} sets {p}"));
            foreach (var (name, values) in settings)
            {
                // A long value is unique enough to search for anywhere. A short one, such as a small count, reads as any
                // other number, so it counts only on a line that also names the setting by a word of its name, and a list
                // of short values counts only as the whole list, in order.
                twice.AddRange(values.Where(v => v.Length >= 4 && text.Contains(v)).Select(v => $"{file} restates {name} {v}"));
                var small = values.Where(v => v.Length < 4).ToArray();
                if (small.Length == 0) continue;
                var named = new Regex(@"\b(" + string.Join('|', Words(name)) + @")\b", RegexOptions.IgnoreCase);
                twice.AddRange(text.Split('\n').Where(l => named.IsMatch(l) && Restates(l, small)).Select(l => $"{file} restates {name}: {l.Trim()}"));
            }
        }
        Assert.Empty(twice);
    }

    /// <summary>The words of a setting's name, such as Retrieval and Top for RetrievalTop.</summary>
    static IEnumerable<string> Words(string name) => Regex.Matches(name, "[A-Z][a-z]+|[a-z]+").Select(m => m.Value).Where(w => w.Length >= 3);

    /// <summary>Whether line holds the values as a number of their own, in order; a single count from two up also as its word.</summary>
    static bool Restates(string line, string[] values) =>
        Regex.IsMatch(line, @"(?<![\w.])" + string.Join(@"\s*[;,]\s*", values.Select(Regex.Escape)) + @"(?![\w]|\.\d)")
        || values is [var one] && int.TryParse(one, out var n) && n >= 2 && n < Numbers.Length && Regex.IsMatch(line, $@"\b{Numbers[n]}\b", RegexOptions.IgnoreCase);
}
