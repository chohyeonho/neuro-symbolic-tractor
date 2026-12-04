using Xunit;
using System.Xml.Linq;

namespace Nst.Tests;

public class SettingsTests
{
    const string Source = "Directory.Build.props";

    [Fact]
    public void A_setting_is_written_in_one_place()
    {
        var settings = XDocument.Load(Path.Combine(Repo.Root, Source)).Descendants("PropertyGroup").Elements().ToList();
        var twice = new List<string>();
        foreach (var file in Repo.Files().Where(f => f != Source))
        {
            var text = File.ReadAllText(Path.Combine(Repo.Root, file));
            foreach (var setting in settings)
            {
                var name = setting.Name.LocalName;
                if (text.Contains($"<{name}>")) twice.Add($"{file} sets {name}");
                // An nst setting is a value nst reads at run time, so restating the value is a second copy.
                if (name.StartsWith("Nst"))
                    twice.AddRange(setting.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(text.Contains).Select(v => $"{file} restates {name}: {v}"));
            }
        }
        Assert.Empty(twice);
    }
}
