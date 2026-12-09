using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;

namespace Nst.Tests;

/// <summary>A picture the clipboard holds becomes a PNG under Home's paste folder; look hands a picture to the engine as an
/// image content block; nst with no arguments prints the machine file's own principle lines when it holds them.</summary>
public sealed class PictureTests : IDisposable
{
    readonly string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "nst-picture-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6])).FullName;

    public void Dispose() => HerdrTests.Delete(root);

    static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    sealed class FakeClipboard(byte[]? png) : IClipboard { public byte[]? Png() => png; }

    /// <summary>An engine that keeps every picture it is sent and answers from a script.</summary>
    sealed class Seeing(params string[] replies) : IEngine
    {
        readonly Queue<string> left = new(replies);
        public List<Picture> Pictures { get; } = [];
        public string Turn(string text) => Turn(text, []);
        public string Turn(string text, IReadOnlyList<Picture> pictures) { Pictures.AddRange(pictures); return left.Count > 0 ? left.Dequeue() : "done"; }
        public void Dispose() { }
    }

    [Fact]
    public void A_clipboard_picture_becomes_a_png_named_for_the_time_in_homes_paste_folder_made_when_missing()
    {
        var home = Path.Combine(root, "home");
        var now = new DateTime(2026, 12, 9, 18, 37, 5);
        var file = Paste.Save(new FakeClipboard(Png), home, now);
        Assert.Equal(Path.Combine(home, "tmp", "nst-paste", "20261209-183705.png"), file);
        Assert.Equal(Png, File.ReadAllBytes(file!));
        // A second paste in the same second keeps both pictures.
        Assert.Equal(Path.Combine(home, "tmp", "nst-paste", "20261209-183705-2.png"), Paste.Save(new FakeClipboard(Png), home, now));
        Assert.Null(Paste.Save(new FakeClipboard(null), home, now));
    }

    [Fact]
    public void A_clipboard_bitmap_is_made_a_png()
    {
        // A 2 by 1 bitmap of 32 bits a pixel, bottom-up, as the clipboard's device-independent bitmap holds it.
        var dib = new byte[40 + 8];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes(2).CopyTo(dib, 4);
        BitConverter.GetBytes(1).CopyTo(dib, 8);
        BitConverter.GetBytes((short)1).CopyTo(dib, 12);
        BitConverter.GetBytes((short)32).CopyTo(dib, 14);
        var png = Image.PngOfDib(dib);
        Assert.NotNull(png);
        Assert.Equal("image/png", Image.MediaType(png));
    }

    [Fact]
    public void The_engine_line_carries_each_picture_as_an_image_block()
    {
        var line = ProcessEngine.UserLine("what is this", [new Picture("image/png", Png)]);
        Assert.Equal("what is this", (string?)line["user"]);
        var block = Assert.Single(line["images"]!.AsArray())!;
        Assert.Equal("image", (string?)block["type"]);
        Assert.Equal("base64", (string?)block["source"]!["type"]);
        Assert.Equal("image/png", (string?)block["source"]!["media_type"]);
        Assert.Equal(Convert.ToBase64String(Png), (string?)block["source"]!["data"]);
        Assert.Null(ProcessEngine.UserLine("no picture", [])["images"]);
    }

    [Fact]
    public void Look_hands_the_picture_to_the_engine_with_the_result()
    {
        var file = Path.Combine(root, "shot.png");
        File.WriteAllBytes(file, Png);
        var engine = new Seeing($$"""TOOL {"action":"look","args":[{{JsonValue.Create(file).ToJsonString()}}]}""", "a picture");
        var harness = new Harness(_ => throw new InvalidOperationException(), (_, _) => (1, "no nst here"),
            new Guard(new Dictionary<string, IReadOnlyList<string>>(), "machine.json", _ => true), 5) { PicturePlaces = () => [root] };
        Assert.Equal("a picture", harness.Ask(engine, "look at shot.png", root));
        var picture = Assert.Single(engine.Pictures);
        Assert.Equal("image/png", picture.MediaType);
        Assert.Equal(Png, picture.Bytes);
        // A file that is no picture, or one outside the places nst reads, gives no picture.
        File.WriteAllText(Path.Combine(root, "note.txt"), "words");
        Assert.Null(Harness.Picture(Path.Combine(root, "note.txt"), [root], 1000).Picture);
        Assert.Null(Harness.Picture(file, [Path.Combine(root, "elsewhere")], 1000).Picture);
        Assert.Null(Harness.Picture(file, [root], Png.Length - 1).Picture);
    }

    [Fact]
    public void Shown_principles_are_the_machine_files_own_when_it_holds_them_and_the_english_ones_when_not()
    {
        IReadOnlyList<string> english = ["**Ask** first."];
        Assert.Equal(english, PrincipleLines.Shown(new Dictionary<string, IReadOnlyList<string>>(), english));
        Assert.Equal(english, PrincipleLines.Shown(new Dictionary<string, IReadOnlyList<string>> { [PrincipleLines.Key] = [" "] }, english));
        Assert.Equal(["**먼저** 물어보기."], PrincipleLines.Shown(new Dictionary<string, IReadOnlyList<string>> { [PrincipleLines.Key] = ["**먼저** 물어보기."] }, english));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nst_with_no_arguments_prints_the_machine_files_principles_when_set_and_the_english_ones_when_not(bool own)
    {
        var file = AgentPanesTests.InHome(root, "MachineFile");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, own ? """{ "Principles": ["**먼저** 물어보기.", "둘째 줄"] }""" : "{}");
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "nst")) { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8 };
        start.Environment["HOME"] = start.Environment["USERPROFILE"] = root;
        using var nst = Process.Start(start)!;
        var said = nst.StandardOutput.ReadToEnd();
        nst.StandardError.ReadToEnd();
        Assert.True(nst.WaitForExit(60000));
        if (own)
        {
            Assert.Contains("**먼저** 물어보기.", said);
            Assert.Contains("둘째 줄", said);
            Assert.DoesNotContain("Context comes first.", said);
        }
        else
        {
            Assert.Contains("Context comes first.", said);
            Assert.DoesNotContain("먼저", said);
        }
    }
}
