using System.Text;
using Xunit;

namespace Nst.Tests;

/// <summary>nst read, edit, write and move: lines come back numbered under the caps, a change lands only where it is asked
/// and keeps the file's encoding and line ends, and nothing outside the places or not text is touched.</summary>
public sealed class FileActionsTests : IDisposable
{
    /// <summary>This test's own place, a fresh folder named by the time it was made, deleted when the test ends.</summary>
    readonly string root = Directory.CreateTempSubdirectory($"nst-files-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    IReadOnlyList<string> Places => [root];

    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    string File(string name, string text, Encoding? encoding = null)
    {
        var path = Path.Combine(root, name);
        System.IO.File.WriteAllText(path, text, encoding ?? Utf8);
        return path;
    }

    static string Numbered(int from, int to) => string.Concat(Enumerable.Range(from, to - from + 1).Select(n => $"line {n}\n"));

    string Read(string file, string lines, int maxLines = 1000, int maxChars = 100_000)
    {
        using var output = new StringWriter { NewLine = "\n" };
        Assert.Equal(0, FileActions.ReadIn(output, Places, file, lines, maxLines, maxChars));
        return output.ToString();
    }

    static string Printed(Func<TextWriter, int> action)
    {
        using var output = new StringWriter { NewLine = "\n" };
        Assert.Equal(0, action(output));
        return output.ToString();
    }

    [Fact]
    public void Reads_a_range_of_lines_numbered()
    {
        var file = File("ten.txt", Numbered(1, 10));
        Assert.Equal($"{file}: lines 2-4 of 10\n2: line 2\n3: line 3\n4: line 4\n", Read(file, "2-4"));
    }

    [Fact]
    public void Reads_the_lines_around_a_hit()
    {
        var file = File("thirty.txt", Numbered(1, 30));
        var printed = Read(file, "15").Split('\n');
        Assert.Equal($"{file}: lines 5-25 of 30", printed[0]);
        Assert.Equal("15: line 15", printed[11]);
    }

    [Fact]
    public void A_range_past_the_end_prints_to_the_last_line_and_says_where_the_file_ends()
    {
        var file = File("ten.txt", Numbered(1, 10));
        Assert.Equal($"{file}: lines 8-10 of 10; the file ends before line 15\n 8: line 8\n 9: line 9\n10: line 10\n", Read(file, "8-15"));
        var past = Assert.Throws<InvalidOperationException>(() => Read(file, "20-25"));
        Assert.Equal($"{file} has 10 lines; line 20 is past its end", past.Message);
    }

    [Fact]
    public void A_read_cut_by_the_line_cap_says_how_many_lines_were_left_out()
    {
        var file = File("hundred.txt", Numbered(1, 100));
        var printed = Read(file, "", maxLines: 12).TrimEnd('\n').Split('\n');
        Assert.Equal(12, printed.Length);
        Assert.Equal(" 10: line 10", printed[10]);
        Assert.Equal($"[90 lines left out by the output cap: 11-100; nst read {file} 11-100 prints them]", printed[11]);
    }

    [Fact]
    public void A_read_cut_by_the_character_cap_says_how_many_lines_were_left_out()
    {
        var file = File("wide.txt", string.Concat(Enumerable.Range(1, 20).Select(n => new string('x', 100) + "\n")));
        var printed = Read(file, "", maxChars: 1000).TrimEnd('\n').Split('\n');
        Assert.True(printed.Sum(l => l.Length + 1) <= 1000);
        Assert.Matches(@"^\[(\d+) lines left out by the output cap: (\d+)-20; ", printed[^1]);
        var left = int.Parse(System.Text.RegularExpressions.Regex.Match(printed[^1], @"^\[(\d+)").Groups[1].Value);
        Assert.Equal(20, printed.Length - 2 + left);
    }

    [Fact]
    public void The_real_caps_hold_a_read_of_a_long_file()
    {
        var file = File("long.txt", Numbered(1, 5000));
        var printed = Read(file, "", FileActions.MaxLines, FileActions.MaxChars);
        Assert.True(printed.Split('\n').Length - 1 <= FileActions.MaxLines);
        Assert.True(printed.Length <= FileActions.MaxChars);
        Assert.Contains("lines left out by the output cap", printed);
    }

    [Fact]
    public void A_binary_file_is_refused_in_one_line()
    {
        var file = Path.Combine(root, "picture.png");
        System.IO.File.WriteAllBytes(file, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D]);
        var refused = Assert.Throws<InvalidOperationException>(() => Read(file, ""));
        Assert.Equal($"{file} is a binary file (it holds a NUL byte); nst reads and changes text files only", refused.Message);
        Assert.Throws<InvalidOperationException>(() => Printed(o => FileActions.EditIn(o, Places, file, "PNG", "GIF")));
    }

    [Fact]
    public void A_file_outside_the_places_is_refused()
    {
        var outside = Path.GetFullPath(Path.Combine(root, "..", "elsewhere.txt"));
        var refused = Assert.Throws<InvalidOperationException>(() => Read(outside, ""));
        Assert.StartsWith($"{outside} is outside the places nst may touch", refused.Message);
    }

    [Fact]
    public void Replaces_the_one_exact_place_and_prints_its_line()
    {
        var file = File("a.txt", "one\ntwo\nthree\n");
        Assert.Equal($"edited {file}: 1 replacement, line 2\n", Printed(o => FileActions.EditIn(o, Places, file, "two", "TWO")));
        Assert.Equal("one\nTWO\nthree\n", System.IO.File.ReadAllText(file));
    }

    [Fact]
    public void Old_text_that_is_missing_is_refused_and_nothing_changes()
    {
        var file = File("a.txt", "one\ntwo\n");
        var refused = Assert.Throws<InvalidOperationException>(() => Printed(o => FileActions.EditIn(o, Places, file, "four", "4")));
        Assert.Equal($"{file}: the old text is not in the file; nothing was changed", refused.Message);
        Assert.Equal("one\ntwo\n", System.IO.File.ReadAllText(file));
    }

    [Fact]
    public void Old_text_found_twice_is_refused_saying_how_many_times()
    {
        var file = File("a.txt", "same\nother\nsame\n");
        var refused = Assert.Throws<InvalidOperationException>(() => Printed(o => FileActions.EditIn(o, Places, file, "same", "new")));
        Assert.StartsWith($"{file}: the old text is in the file 2 times;", refused.Message);
        Assert.Equal("same\nother\nsame\n", System.IO.File.ReadAllText(file));
    }

    [Fact]
    public void All_replaces_every_place_and_prints_each_line()
    {
        var file = File("a.txt", "same\nother\nsame\nsame\n");
        Assert.Equal($"edited {file}: 3 replacements, lines 1, 3, 4\n", Printed(o => FileActions.EditIn(o, Places, file, "same", "new", "--all")));
        Assert.Equal("new\nother\nnew\nnew\n", System.IO.File.ReadAllText(file));
    }

    [Fact]
    public void A_crlf_file_keeps_crlf_when_lines_typed_with_lf_replace_its_lines()
    {
        var file = File("crlf.txt", "one\r\ntwo\r\nthree\r\n");
        Assert.Equal($"edited {file}: 1 replacement, lines 2-3\n", Printed(o => FileActions.EditIn(o, Places, file, "two\nthree", "2\n3")));
        Assert.Equal("one\r\n2\r\n3\r\n", System.IO.File.ReadAllText(file));
    }

    [Fact]
    public void Korean_text_round_trips_in_utf8_without_a_mark()
    {
        var before = "# 제목\n첫째 줄입니다.\n둘째 줄: 고칠 곳\n셋째 줄 — 끝\n";
        var file = File("한글.md", before);
        Printed(o => FileActions.EditIn(o, Places, file, "고칠 곳", "고친 곳"));
        var bytes = System.IO.File.ReadAllBytes(file);
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Equal(Utf8.GetBytes(before.Replace("고칠 곳", "고친 곳", StringComparison.Ordinal)), bytes);
        Assert.Contains("3: 둘째 줄: 고친 곳", Read(file, "1-4"));
    }

    [Fact]
    public void A_file_with_a_utf8_mark_keeps_it()
    {
        var file = File("marked.txt", "가나다\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Printed(o => FileActions.EditIn(o, Places, file, "나", "라"));
        Assert.Equal([0xEF, 0xBB, 0xBF, .. Utf8.GetBytes("가라다\n")], System.IO.File.ReadAllBytes(file));
    }

    [Fact]
    public void Writes_a_new_file_in_a_new_folder()
    {
        var file = Path.Combine(root, "new", "deeper", "made.txt");
        using var input = new MemoryStream(Utf8.GetBytes("첫 줄\n둘째 줄\n"));
        Assert.Equal($"wrote {file}: a new file, lines 1-2\n", Printed(o => FileActions.WriteIn(o, Places, file, input)));
        Assert.Equal(Utf8.GetBytes("첫 줄\n둘째 줄\n"), System.IO.File.ReadAllBytes(file));
    }

    [Fact]
    public void Writing_over_a_crlf_file_keeps_crlf_and_prints_the_lines_that_changed()
    {
        var file = File("crlf.txt", "one\r\ntwo\r\nthree\r\n");
        using var input = new MemoryStream(Utf8.GetBytes("one\nTWO\nthree\n"));
        Assert.Equal($"wrote {file}: line 2 changed\n", Printed(o => FileActions.WriteIn(o, Places, file, input)));
        Assert.Equal("one\r\nTWO\r\nthree\r\n", System.IO.File.ReadAllText(file));
    }

    [Fact]
    public void Moves_a_file_and_refuses_onto_one_that_exists_unless_told()
    {
        var (from, onto) = (File("from.txt", "moving\n"), File("onto.txt", "staying\n"));
        var refused = Assert.Throws<InvalidOperationException>(() => Printed(o => FileActions.MoveIn(o, Places, from, onto)));
        Assert.Equal($"{onto} already exists; nothing was moved; --overwrite replaces it", refused.Message);
        Assert.Equal(("moving\n", "staying\n"), (System.IO.File.ReadAllText(from), System.IO.File.ReadAllText(onto)));

        Assert.Equal($"moved {from} to {onto}: line 1\n", Printed(o => FileActions.MoveIn(o, Places, from, onto, "--overwrite")));
        Assert.Equal((false, "moving\n"), (System.IO.File.Exists(from), System.IO.File.ReadAllText(onto)));

        var renamed = Path.Combine(root, "sub", "renamed.txt");
        Printed(o => FileActions.MoveIn(o, Places, onto, renamed));
        Assert.Equal("moving\n", System.IO.File.ReadAllText(renamed));
    }

    [Fact]
    public void Work_roots_come_from_the_machine_file_as_full_paths_and_their_absence_names_the_line_to_add()
    {
        Assert.Equal([Path.GetFullPath(root)], WorkRoots.Read(new Dictionary<string, IReadOnlyList<string>> { ["WorkRoots"] = [root] }, "m.json"));
        foreach (var machine in new[] { new Dictionary<string, IReadOnlyList<string>>(), new() { ["WorkRoots"] = [] } })
        {
            var missing = Assert.Throws<InvalidOperationException>(() => WorkRoots.Read(machine, "m.json"));
            Assert.Contains("add this line to its object", missing.Message);
            Assert.EndsWith("\"WorkRoots\": [\"<folder>\", \"<another folder>\"]", missing.Message);
        }
    }

    [Fact]
    public void Read_never_prints_a_whole_file_and_says_to_search_first()
    {
        var file = File("big.md", Numbered(1, 30));
        using var output = new StringWriter { NewLine = "\n" };
        Assert.Equal(1, FileActions.Part(output, Places, file, "", 1000, 100_000));
        Assert.Contains("nst read never prints a whole file", output.ToString());
        Assert.Contains("has 30 lines", output.ToString());
        Assert.Contains("nst search first, then pass N-M, or a hit line N", output.ToString());
        Assert.DoesNotContain("line 1", output.ToString());
        using var part = new StringWriter { NewLine = "\n" };
        Assert.Equal(0, FileActions.Part(part, Places, file, "2-3", 1000, 100_000));
        Assert.Contains("2: line 2", part.ToString());
    }
}
