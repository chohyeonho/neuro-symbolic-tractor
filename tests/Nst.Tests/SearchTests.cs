using System.Text;
using Xunit;

namespace Nst.Tests;

/// <summary>nst search does what grep does to find lines, with grep's own flags: fixed text, regular expressions, ignoring case,
/// a file-name glob, context, counts and file lists, never entering .git, and saying what the output cap left out.</summary>
public sealed class SearchTests : IDisposable
{
    /// <summary>This test's own folder, fresh and named by the time it was made, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory($"nst-search-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string Put(string relative, string text)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    (int Code, string[] Lines) Run(string pattern, string options = "", int maxLines = 1000, int maxChars = 100_000)
    {
        var o = Search.Parse(options);
        using var output = new StringWriter { NewLine = "\n" };
        var code = Search.Print(output, Search.Files(root, o), Search.Pattern(pattern, o), o, pattern, maxLines, maxChars);
        return (code, output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Fixed_text_matches_as_written_and_not_as_a_pattern()
    {
        var a = Put("a.txt", "price is 3.5 (net)\nprice is 345\n");
        Assert.Equal([$"{a}:1:price is 3.5 (net)"], Run("3.5 (net)", "-F").Lines);
    }

    [Fact]
    public void A_regular_expression_matches_by_its_rules()
    {
        var a = Put("a.txt", "step 12 done\nstep x done\n피보나치 간격\n");
        Assert.Equal([$"{a}:1:step 12 done", $"{a}:3:피보나치 간격"], Run(@"step \d+|피보나치").Lines);
    }

    [Fact]
    public void Ignore_case_matches_any_case()
    {
        var a = Put("a.txt", "Quokka\nquokka\nnone\n");
        Assert.Equal([$"{a}:1:Quokka", $"{a}:2:quokka"], Run("QUOKKA", "-i").Lines);
        Assert.Equal(1, Run("QUOKKA").Code);
    }

    [Fact]
    public void A_glob_keeps_only_the_files_whose_name_it_matches()
    {
        var md = Put("docs/a.md", "quokka\n");
        Put("docs/a.txt", "quokka\n");
        Assert.Equal([$"{md}:1:quokka"], Run("quokka", "--include=*.md").Lines);
    }

    [Fact]
    public void Context_prints_the_lines_around_each_match_and_parts_the_groups()
    {
        var a = Put("a.txt", "1\n2\nhit\n4\n5\n6\n7\nhit\n9\n");
        Assert.Equal([$"{a}-2-2", $"{a}:3:hit", $"{a}-4-4", "--", $"{a}-7-7", $"{a}:8:hit", $"{a}-9-9"], Run("hit", "-C 1").Lines);
        Assert.Equal([$"{a}:3:hit", $"{a}-4-4", $"{a}-5-5", "--", $"{a}:8:hit", $"{a}-9-9"], Run("hit", "-A2").Lines);
    }

    [Fact]
    public void Count_prints_each_file_with_its_number_of_matching_lines()
    {
        var a = Put("a.txt", "hit\nhit\nno\n");
        var b = Put("b.txt", "hit\n");
        Put("c.txt", "no\n");
        Assert.Equal([$"{a}:2", $"{b}:1"], Run("hit", "-c").Lines);
    }

    [Fact]
    public void Files_only_prints_each_matching_file_once_and_L_the_others()
    {
        var a = Put("a.txt", "hit\nhit\n");
        var c = Put("c.txt", "no\n");
        Assert.Equal([a], Run("hit", "-l").Lines);
        Assert.Equal([c], Run("hit", "-L").Lines);
    }

    [Fact]
    public void Recursion_never_enters_git_and_skips_binary_files()
    {
        var a = Put("src/a.txt", "quokka\n");
        Put(".git/objects/x.txt", "quokka\n");
        Put("sub/.git/HEAD", "quokka\n");
        File.WriteAllBytes(Path.Combine(root, "data.bin"), [.. Encoding.UTF8.GetBytes("quokka"), 0]);
        Assert.Equal([$"{a}:1:quokka"], Run("quokka").Lines);
    }

    [Fact]
    public void A_cut_result_says_how_many_lines_were_left_out()
    {
        var a = Put("a.txt", string.Concat(Enumerable.Range(1, 50).Select(n => $"hit {n}\n")));
        var lines = Run("hit", maxLines: 11).Lines;
        Assert.Equal(11, lines.Length);
        Assert.Equal($"{a}:10:hit 10", lines[9]);
        Assert.StartsWith("[40 more lines left out by the output cap", lines[10]);
    }

    [Fact]
    public void Word_invert_only_and_max_work_as_grep_s()
    {
        var a = Put("a.txt", "cat\ncatalog\ndog cat cat\n");
        Assert.Equal([$"{a}:1:cat", $"{a}:3:dog cat cat"], Run("cat", "-w").Lines);
        Assert.Equal([$"{a}:2:catalog"], Run("cat", "-vw").Lines);
        Assert.Equal([$"{a}:3:cat", $"{a}:3:cat"], Run("cat", "-o -w -m 2").Lines[1..]);
        Assert.Equal([$"{a}:1:cat"], Run("cat", "-m 1").Lines);
    }

    [Fact]
    public void An_unknown_option_is_refused_naming_it() =>
        Assert.Contains("-Z", Assert.Throws<InvalidOperationException>(() => Search.Parse("-i -Z")).Message);

    [Fact]
    public void A_long_line_shows_the_part_around_its_match()
    {
        Put("a.json", new string('x', 2000) + "quokka" + new string('y', 2000) + "\n");
        var line = Assert.Single(Run("quokka").Lines);
        Assert.Contains("quokka", line);
        Assert.Contains("of 4006]", line);
        Assert.True(line.Length < 600);
    }

    [Fact]
    public void A_word_that_only_names_a_folder_is_found_by_that_name()
    {
        var note = Put("Gamebox/Assets/readme.txt", "nothing here names the folder\n");
        var named = Search.Named([note], [root], Search.Pattern("gamebox", Search.Parse("-i")));
        Assert.Equal([Path.Combine(root, "Gamebox")], named);
        // The root itself and the folders above it are not looked at.
        Assert.Empty(Search.Named([note], [root], Search.Pattern(Path.GetFileName(root), Search.Parse("-F"))));
    }
}
