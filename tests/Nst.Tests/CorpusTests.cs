using System.Text;
using Xunit;

namespace Nst.Tests;

/// <summary>Recall and search read every text file under the work roots, with no list of kinds of source: a file is found by what
/// it holds, whatever its extension or folder, and only what is not anyone's knowledge or not text is left out. A bake reads again
/// only the files whose stamp changed.</summary>
public sealed class CorpusTests : IDisposable
{
    /// <summary>This test's own two roots and index, in a fresh folder named by the time it was made, deleted when the test ends.</summary>
    readonly string top = Directory.CreateTempSubdirectory($"nst-corpus-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-").FullName;

    public void Dispose() => Directory.Delete(top, recursive: true);

    string First => Path.Combine(top, "first");
    string Second => Path.Combine(top, "second");

    CorpusIndex Index() => new([First, Second], Path.Combine(top, "index"));

    string Put(string relative, string text)
    {
        var path = Path.Combine(top, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    /// <summary>The paths of the files whose words name every word of query, after a bake.</summary>
    string[] Found(string query)
    {
        var index = Index();
        index.Bake(TextWriter.Null);
        var words = Recall.QueryWords(query);
        return [.. index.Candidates(words, 100).Where(c => System.Numerics.BitOperations.PopCount(c.Named) == words.Count).Select(c => c.Path)];
    }

    [Fact]
    public void A_text_file_of_any_extension_on_either_root_is_found()
    {
        var odd = Put("first/notes/answer.zzq", "the quokka ledger keeps the sampling schedule\n");
        var other = Put("second/deep/er/log.txt", "a quokka ledger on another root\n");
        Assert.Equal(new[] { odd, other }.Order(), Found("quokka ledger").Order());
    }

    [Theory]
    [InlineData("first/.git/objects/quokka.txt")]
    [InlineData("first/app/node_modules/pkg/quokka.md")]
    [InlineData("first/.nuget/packages/quokka.md")]
    [InlineData("first/user/.cache/quokka.md")]
    [InlineData("first/user/AppData/Local/Temp/quokka.md")]
    [InlineData("first/$RECYCLE.BIN/quokka.md")]
    public void A_file_under_a_left_out_folder_is_not_found(string relative)
    {
        Put(relative, "quokka\n");
        Assert.Empty(Found("quokka"));
    }

    [Fact]
    public void Build_output_is_left_out_only_inside_a_project()
    {
        Put("first/tool/tool.csproj", "<Project />");
        Put("first/tool/bin/Debug/quokka.txt", "quokka\n");
        Put("first/tool/obj/quokka.txt", "quokka\n");
        Put("first/game/Assets/a.txt", "");
        Put("first/game/ProjectSettings/b.txt", "");
        Put("first/game/Library/quokka.txt", "quokka\n");
        Put("first/game/Temp/quokka.txt", "quokka\n");
        // A bin folder with no project beside it is someone's own scripts, and is read.
        var scripts = Put("first/home/bin/quokka.sh", "echo quokka\n");
        Assert.Equal([scripts], Found("quokka"));
    }

    [Fact]
    public void A_binary_file_is_not_found()
    {
        var path = Path.Combine(First, "data.bin");
        Directory.CreateDirectory(First);
        File.WriteAllBytes(path, [.. Encoding.UTF8.GetBytes("quokka"), 0, 1, 2]);
        Assert.Empty(Found("quokka"));
    }

    [Fact]
    public void A_word_of_the_path_counts_as_one_the_file_names()
    {
        var path = Put("second/챗검/1706_검사_답.txt", "기존 피보나치 간격은 유지한다\n");
        Put("second/other/note.txt", "피보나치 간격\n");
        Assert.Equal([path], Found("피보나치 간격 챗검"));
    }

    [Fact]
    public void A_second_bake_reads_only_the_files_whose_stamp_changed()
    {
        Put("first/a.txt", "alpha\n");
        var b = Put("second/b.txt", "beta\n");
        var index = Index();
        Assert.Equal((2, 2, 2), index.Bake(TextWriter.Null));
        Assert.Equal((2, 2, 0), index.Bake(TextWriter.Null));
        File.WriteAllText(b, "beta gamma\n");
        File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal((2, 2, 1), index.Bake(TextWriter.Null));
        Assert.Equal([b], Found("gamma"));
    }

    sealed class SameMeaning : ITextEmbedder
    {
        public float[][] Embed(IReadOnlyList<string> texts, bool query) => [.. texts.Select(_ => new[] { 1f })];
    }

    [Theory]
    [InlineData("zz3og7mannrvkq", true)]
    [InlineData("mgqpqxeywaophqctkdedve", true)]
    [InlineData("tnbxbkzswvltvgxbgahulpvl", true)]
    [InlineData("getalternatelookup", false)]
    [InlineData("strengths", false)]
    [InlineData("sha256", false)]
    [InlineData("피보나치", false)]
    public void A_piece_of_encoded_data_is_no_word(string word, bool encoded) =>
        Assert.Equal(encoded, !Corpus.Words(word).Contains(word));

    [Fact]
    public void A_line_that_answers_comes_before_one_that_only_quotes_the_query()
    {
        Put("first/brief.md", "a recall for \"이론으로 적자\" returns the note\n");
        var note = Put("second/note.md", "- roots (\"이론으로 적자. 실제 출처로 적지 말고\")\n");
        var index = Index();
        index.Bake(TextWriter.Null);
        Assert.Equal(note, Recall.Lines(index, "이론으로 적자", new SameMeaning(), 2)[0].Path);
    }

    [Fact]
    public void Recall_returns_the_line_that_names_the_words_with_its_number()
    {
        var path = Put("first/memory/note.md", "# note\n\n- roots are theories (\"이론으로 적자. 실제 출처로 적지 말고\")\n- other\n");
        Put("second/elsewhere.md", "이론 하나\n");
        var index = Index();
        index.Bake(TextWriter.Null);
        var line = Assert.Single(Recall.Lines(index, "이론으로 적자", new SameMeaning(), 1));
        Assert.Equal((path, 3), (line.Path, line.Line));
        Assert.Contains("이론으로 적자", line.Text);
    }
}
