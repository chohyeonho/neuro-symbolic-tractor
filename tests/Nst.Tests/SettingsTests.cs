using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Nst.Tests;

/// <summary>Settings live in one file: a second copy anywhere else fails the build's tests.</summary>
public class SettingsTests
{
    const string Source = "Directory.Build.props";

    /// <summary>Paths of the files git tracks or would add, relative to the root; git writes them as raw UTF-8, whatever the console's code page.</summary>
    static IReadOnlyList<string> Files() =>
        Proc.Run("git", ["ls-files", "--cached", "--others", "--exclude-standard", "-z"], Repo.Root, encoding: new System.Text.UTF8Encoding(false)).Out
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(f => File.Exists(Path.Combine(Repo.Root, f))).ToList();

    [Fact]
    public void A_setting_is_written_in_one_place()
    {
        var source = XDocument.Load(Path.Combine(Repo.Root, Source));
        var properties = source.Descendants("PropertyGroup").Elements().Select(e => e.Name.LocalName).ToList();
        // An nst setting is read at run time, so a second copy of it is its value written elsewhere.
        var settings = source.Descendants("NstSetting").Select(s => (
            Name: (string)s.Attribute("Include")!,
            Values: ((string?)s.Attribute("Value") ?? s.Element("Value")?.Value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))).ToList();
        var twice = new List<string>();
        foreach (var file in Files().Where(f => f != Source))
        {
            var text = File.ReadAllText(Path.Combine(Repo.Root, file));
            twice.AddRange(properties.Where(p => text.Contains($"<{p}>")).Select(p => $"{file} sets {p}"));
            foreach (var (name, values) in settings)
            {
                // A value of four characters or more counts on any line, as a value of its own. A list of shorter values counts
                // only whole, and only on a line that also names the setting by a word of its name, even inside a longer name.
                var named = new Regex(string.Join('|', Words(name).Select(Regex.Escape)), RegexOptions.IgnoreCase);
                var small = values.Where(v => v.Length < 4).ToArray();
                foreach (var line in text.Split('\n'))
                {
                    twice.AddRange(values.Where(v => v.Length >= 4 && Restates(line, [v])).Select(v => $"{file} restates {name} {v}: {line.Trim()}"));
                    if (small.Length > 0 && named.IsMatch(line) && Restates(line, small)) twice.Add($"{file} restates {name}: {line.Trim()}");
                }
            }
        }
        Assert.Empty(twice);
    }

    /// <summary>The words of a setting's name, such as Herdr and Timeout for HerdrTimeoutMs.</summary>
    static IEnumerable<string> Words(string name) => Regex.Matches(name, "[A-Z][a-z]+|[a-z]+").Select(m => m.Value).Where(w => w.Length >= 3);

    /// <summary>Whether line holds the values as a value of their own, in order, not as part of a longer word or number.</summary>
    static bool Restates(string line, string[] values) =>
        Regex.IsMatch(line, @"(?<![\w.])" + string.Join(@"\s*[;,]\s*", values.Select(Regex.Escape)) + @"(?![\w]|\.\d)");

    [Theory]
    [InlineData("{ \"AgentProgram\": [\"a\", ", "cannot be read")]
    [InlineData("[\"a\"]", "is not a JSON object")]
    [InlineData("{ \"AgentProgram\": \"a\" }", "AgentProgram is not a list of strings")]
    [InlineData("{ \"AgentProgram\": [\"a\", 1] }", "AgentProgram is not a list of strings")]
    [InlineData("{ \"AgentProgram\": [\"a\", null] }", "AgentProgram is not a list of strings")]
    public void Names_the_machine_file_and_what_is_wrong_with_it(string text, string why)
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("nst-machine-").FullName, "machine.json");
        File.WriteAllText(file, text);
        var e = Assert.Throws<InvalidOperationException>(() => Settings.Machine(file));
        Assert.Contains(file, e.Message);
        Assert.Contains(why, e.Message);
        Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
    }
}
