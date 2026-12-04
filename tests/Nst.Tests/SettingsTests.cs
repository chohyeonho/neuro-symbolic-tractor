using System.Xml.Linq;
using Xunit;

namespace Nst.Tests;

/// <summary>Settings live in one file: a second copy anywhere else fails the build's tests.</summary>
public class SettingsTests
{
    const string Source = "Directory.Build.props";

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
        // A value under four characters, such as a small count, reads as any other text, so it is not searched for.
        var values = source.Descendants("NstSetting")
            .SelectMany(s => ((string?)s.Attribute("Value") ?? s.Element("Value")?.Value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(v => v.Length >= 4)
            .ToList();
        var twice = new List<string>();
        foreach (var file in Files().Where(f => f != Source))
        {
            var text = File.ReadAllText(Path.Combine(Repo.Root, file));
            twice.AddRange(properties.Where(p => text.Contains($"<{p}>")).Select(p => $"{file} sets {p}"));
            twice.AddRange(values.Where(text.Contains).Select(v => $"{file} restates {v}"));
        }
        Assert.Empty(twice);
    }
}
