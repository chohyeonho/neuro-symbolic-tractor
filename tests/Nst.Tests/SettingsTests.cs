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
    public void A_setting_is_written_in_one_place() =>
        Assert.Empty(Twice(XDocument.Load(Path.Combine(Repo.Root, Source)),
            Files().Where(f => f != Source).Select(f => (f, File.ReadAllText(Path.Combine(Repo.Root, f))))));

    [Fact]
    public void A_constant_holding_an_output_cap_is_a_second_copy()
    {
        var source = XDocument.Load(Path.Combine(Repo.Root, Source));
        // The constant is built from the cap, so this file holds no copy of it.
        var cap = source.Descendants("NstMaxOutputLines").Single().Value;
        Assert.Contains(Twice(source, [("src/nst/Cap.cs", $"const int NstMaxOutputLines = {cap};")]),
            t => t.StartsWith("src/nst/Cap.cs restates NstMaxOutputLines", StringComparison.Ordinal));
    }

    [Fact]
    public void A_count_written_as_a_word_on_a_line_that_names_its_setting_is_a_second_copy()
    {
        // A setting of its own, not a live one: the test holds whatever value the live settings take, and its lines copy none
        // of them, as the same lines would if they named a live setting at its live value.
        var source = XDocument.Parse("""
            <Project><ItemGroup>
              <NstSetting Include="GammaLimit" Value="2" />
            </ItemGroup></Project>
            """);
        Assert.Equal(["README.md restates GammaLimit: Gamma keeps at most two pieces."],
            Twice(source, [("README.md", "Gamma keeps at most two pieces.")]));
    }

    [Fact]
    public void A_word_two_setting_names_share_does_not_name_either()
    {
        var source = XDocument.Parse("""
            <Project><ItemGroup>
              <NstSetting Include="AlphaLimit" Value="7" />
              <NstSetting Include="BetaLimit" Value="8" />
            </ItemGroup></Project>
            """);
        Assert.Empty(Twice(source, [("Tests.cs", "static readonly Limits Small = new(TaskMax: 100, Tries: 7, Max: 8);")]));
        Assert.Equal(["README.md restates BetaLimit: Beta keeps at most eight pieces."],
            Twice(source, [("README.md", "Beta keeps at most eight pieces.")]));
    }

    /// <summary>Each place one of files sets a property of source or writes a value it holds a second time.</summary>
    static List<string> Twice(XDocument source, IEnumerable<(string File, string Text)> files)
    {
        var properties = source.Descendants("PropertyGroup").Elements().Select(e => e.Name.LocalName).ToList();
        // An nst setting is read at run time, so a second copy of it is its value written elsewhere.
        var settings = source.Descendants("NstSetting").Select(s => (
            Name: (string)s.Attribute("Include")!,
            Values: ((string?)s.Attribute("Value") ?? s.Element("Value")?.Value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
            // nst's own properties, such as the output caps, are values too: a constant holding one is a second copy.
            .Concat(source.Descendants("PropertyGroup").Elements().Where(e => e.Name.LocalName.StartsWith("Nst", StringComparison.Ordinal))
                .Select(e => (Name: e.Name.LocalName, Values: new[] { e.Value.Trim() })))
            .ToList();
        // A word that several names share, such as Limit in RecallLimit and RetrievalLimit, names neither.
        var shared = settings.SelectMany(s => Words(s.Name).Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(w => w, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var twice = new List<string>();
        foreach (var (file, text) in files)
        {
            twice.AddRange(properties.Where(p => text.Contains($"<{p}>")).Select(p => $"{file} sets {p}"));
            foreach (var (name, values) in settings)
            {
                // A value of four characters or more counts on any line, as a value of its own. A list of shorter values counts
                // only whole, and only on a line that also names the setting by a word of its name, even inside a longer name:
                // a word no other name has, or any word of it when every one is shared.
                var own = Words(name).Where(w => !shared.Contains(w)).ToArray();
                var named = new Regex(string.Join('|', (own.Length > 0 ? own : Words(name)).Select(Regex.Escape)), RegexOptions.IgnoreCase);
                var small = values.Where(v => v.Length < 4).ToArray();
                foreach (var line in text.Split('\n'))
                {
                    twice.AddRange(values.Where(v => v.Length >= 4 && Restates(line, [v])).Select(v => $"{file} restates {name} {v}: {line.Trim()}"));
                    if (small.Length > 0 && named.IsMatch(line) && Restates(line, small)) twice.Add($"{file} restates {name}: {line.Trim()}");
                }
            }
        }
        return twice;
    }

    /// <summary>The words of a setting's name, such as Herdr and Timeout for HerdrTimeoutMs; Nst, which every name here may carry, is none.</summary>
    static IEnumerable<string> Words(string name) => Regex.Matches(name, "[A-Z][a-z]+|[a-z]+").Select(m => m.Value).Where(w => w.Length >= 3 && w != "Nst");

    static readonly string[] Numbers = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];

    /// <summary>Whether line holds the values as a value of their own, in order, not as part of a longer word or number; a single
    /// count from two to ten also as its English word.</summary>
    static bool Restates(string line, string[] values) =>
        Regex.IsMatch(line, @"(?<![\w.])" + string.Join(@"\s*[;,]\s*", values.Select(Regex.Escape)) + @"(?![\w]|\.\d)")
        || values is [var one] && int.TryParse(one, out var n) && n >= 2 && n < Numbers.Length && Regex.IsMatch(line, $@"\b{Numbers[n]}\b", RegexOptions.IgnoreCase);

    [Theory]
    [InlineData("{ \"AgentProgram\": [\"a\", ", "cannot be read")]
    [InlineData("[\"a\"]", "is not a JSON object")]
    [InlineData("{ \"AgentProgram\": \"a\" }", "AgentProgram is not a list of strings")]
    [InlineData("{ \"AgentProgram\": [\"a\", 1] }", "AgentProgram is not a list of strings")]
    [InlineData("{ \"AgentProgram\": [\"a\", null] }", "AgentProgram is not a list of strings")]
    [InlineData("{\"AgentProgram\":[\"agent-a\"],\"AgentProgram\":[\"agent-b\"]}", "cannot be read")]
    // A lone surrogate in a key, written as a JSON escape: the parser throws InvalidOperationException, not JsonException.
    [InlineData("{\"\\uD800\":[\"a\"]}", "cannot be read")]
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
