using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Nst.Generators;
using Xunit;

namespace Nst.Tests;

/// <summary>Sample actions, written the one way an action is written: a failure is thrown, never caught.</summary>
static class SampleActions
{
    [NstAction("say", "print a word some times")]
    public static int Say(TextWriter output, string word, int times = 2)
    {
        if (times < 0) throw new InvalidOperationException("times is negative");
        for (var i = 0; i < times; i++) output.WriteLine(word);
        return 0;
    }

    [NstAction("shout", "print a word some times through a helper that writes to Console")]
    public static int Shout(TextWriter output, string word, int times) => Loud(word, times);

    static int Loud(string word, int times)
    {
        for (var i = 0; i < times; i++) Console.WriteLine(word);
        return 0;
    }

    [NstAction("cross", "print a CR to the writer and an LF to Console.Error some times")]
    public static int Cross(TextWriter output, int times)
    {
        for (var i = 0; i < times; i++) { output.Write('\r'); ErrorLf(); }
        return 0;
    }

    static void ErrorLf() => Console.Error.Write('\n');

    [NstAction("spill", "print lines, then fail with a reason some lines long")]
    public static int Spill(TextWriter output, int lines, string reason = "spilled", int reasonLines = 1)
    {
        for (var i = 0; i < lines; i++) output.WriteLine("x");
        throw new InvalidOperationException(string.Join("\n", Enumerable.Repeat(reason, reasonLines)));
    }
}

public class ActionTests
{
    static string Run(params string[] args)
    {
        using var output = new StringWriter();
        var code = Actions.Run(args, output);
        return $"{code}:{output.ToString().Replace("\r\n", "\n")}";
    }

    [Fact]
    public void Runs_an_action_with_its_arguments_parsed_and_defaults_filled() =>
        Assert.Equal(["0:a\na\na\n", "0:b\nb\n"], [Run("say", "a", "3"), Run("say", "b")]);

    static int Cap(string name) => int.Parse(XDocument.Load(Path.Combine(Repo.Root, "Directory.Build.props")).Descendants(name).Single().Value);

    [Fact]
    public void Prints_at_most_the_trusted_line_cap_set_in_the_settings_source()
    {
        var cap = Cap("NstMaxOutputLines");
        Assert.Equal(cap - Actions.ReasonLines, Run("say", "x", (cap * 2).ToString()).Count(c => c == '\n'));
    }

    [Fact]
    public void Counts_a_lone_carriage_return_as_a_line_end_toward_the_cap()
    {
        var cap = Cap("NstMaxOutputLines");
        using var reader = new StringReader(Run("say", string.Concat(Enumerable.Repeat("x\r", cap * 2)), "1")["0:".Length..]);
        var lines = 0;
        while (reader.ReadLine() is not null) lines++;
        Assert.Equal(cap - Actions.ReasonLines, lines);
    }

    [Fact]
    public void Counts_a_cr_on_one_stream_and_an_lf_on_the_other_as_two_line_ends()
    {
        var cap = Cap("NstMaxOutputLines");
        // Each CR to the writer and LF to Console.Error ends a line on each stream, so half the cap is spent on the writer's CRs.
        Assert.InRange(Run("cross", cap.ToString())["0:".Length..].Count(c => c == '\r'), cap / 2 - 1, cap / 2 + 1);
    }

    [Fact]
    public void Prints_at_most_the_trusted_character_cap_however_long_the_line() =>
        Assert.Equal("0:".Length + Cap("NstMaxOutputChars") - Actions.ReasonChars, Run("say", new string('x', Cap("NstMaxOutputChars") * 2), "1").Length);

    [Fact]
    public void Caps_what_a_helper_prints_to_console_and_hands_it_to_the_callers_writer()
    {
        var cap = Cap("NstMaxOutputLines");
        Assert.Equal(cap - Actions.ReasonLines, Run("shout", "x", (cap * 2).ToString()).Count(c => c == '\n'));
    }

    [Theory]
    [InlineData]
    [InlineData("nope")]
    [InlineData("say")]
    [InlineData("say", "a", "many")]
    [InlineData("say", "a", "1", "extra")]
    public void Prints_usage_and_fails_on_a_call_no_action_takes(params string[] args) =>
        Assert.StartsWith("1:usage:\n  nst say <word> [times]  print a word some times", Run(args));

    [Fact]
    public void Prints_usage_and_passes_when_asked_for_help() => Assert.StartsWith("0:usage:\n", Run("--help"));

    [Fact]
    public void Prints_the_message_and_fails_when_an_action_throws() => Assert.Equal("1:times is negative\n", Run("say", "a", "-1"));

    [Fact]
    public void Prints_the_failure_reason_even_after_the_output_cap_is_spent() =>
        Assert.EndsWith("x\nspilled\n", Run("spill", (Cap("NstMaxOutputLines") * 2).ToString()));

    [Fact]
    public void Keeps_every_line_of_a_failure_reason_joined_on_one_line() =>
        Assert.Equal("1:Error: cannot connect | Caused by: | os error 2\n", Run("spill", "0", "Error: cannot connect\n\nCaused by:\n  os error 2"));

    [Fact]
    public void Keeps_the_cause_after_a_bare_carriage_return_in_a_reason_once_the_output_is_spent() =>
        Assert.EndsWith("x\nlaunch failed | permission denied\n", Run("spill", (Cap("NstMaxOutputLines") * 2).ToString(), "launch failed\rpermission denied"));

    [Fact]
    public void Keeps_a_long_failure_reason_after_spent_output_within_both_caps()
    {
        var (lines, chars) = (Cap("NstMaxOutputLines"), Cap("NstMaxOutputChars"));
        var printed = Run("spill", (lines * 2).ToString(), new string('r', chars), "500")["1:".Length..];
        Assert.Equal(lines, printed.Count(c => c == '\n'));
        Assert.True(printed.Length <= chars, $"{printed.Length} chars");
        Assert.EndsWith("x\n" + new string('r', Actions.ReasonChars - Environment.NewLine.Length) + "\n", printed);
    }

    [Fact]
    public void Cuts_a_failure_reason_without_splitting_a_surrogate_pair()
    {
        var chars = Cap("NstMaxOutputChars");
        var printed = Run("spill", "0", string.Concat(Enumerable.Repeat("\U0001F600", chars)))["1:".Length..].TrimEnd('\n');
        Assert.Equal(Actions.ReasonChars - 2, printed.Length);
        Assert.True(char.IsLowSurrogate(printed[^1]), "the reason ends inside a pair");
    }

    [Fact]
    public void Lists_every_action_as_json_from_the_model_that_runs_it() =>
        Assert.Equal("0:[{\"name\":\"say\",\"help\":\"print a word some times\",\"principle\":0,\"parameters\":[{\"name\":\"word\",\"type\":\"string\",\"optional\":false},{\"name\":\"times\",\"type\":\"int\",\"optional\":true}]},"
            + "{\"name\":\"shout\",\"help\":\"print a word some times through a helper that writes to Console\",\"principle\":0,\"parameters\":[{\"name\":\"word\",\"type\":\"string\",\"optional\":false},{\"name\":\"times\",\"type\":\"int\",\"optional\":false}]},"
            + "{\"name\":\"cross\",\"help\":\"print a CR to the writer and an LF to Console.Error some times\",\"principle\":0,\"parameters\":[{\"name\":\"times\",\"type\":\"int\",\"optional\":false}]},"
            + "{\"name\":\"spill\",\"help\":\"print lines, then fail with a reason some lines long\",\"principle\":0,\"parameters\":[{\"name\":\"lines\",\"type\":\"int\",\"optional\":false},{\"name\":\"reason\",\"type\":\"string\",\"optional\":true},{\"name\":\"reasonLines\",\"type\":\"int\",\"optional\":true}]}]\n",
            Run("actions", "--json"));

    [Theory]
    [InlineData("NST004", "public static int A(TextWriter o) => 0;", null)]
    [InlineData("NST004", "public static int A(TextWriter o) => 0;", "5", null)]
    [InlineData("NST001", "public static void Bad(TextWriter o) { }")]
    [InlineData("NST001", "public static int Bad(TextWriter o, double x) => 0;")]
    [InlineData("NST001", "public static int Bad(TextWriter o, ref int x) => 0;")]
    [InlineData("NST001", "public static int Bad(TextWriter o, out string s) { s = \"\"; return 0; }")]
    [InlineData("NST001", "public static int Bad(TextWriter o, in int x) => 0;")]
    [InlineData("NST001", "static int Bad(TextWriter o) => 0;")]
    [InlineData("NST001", "public static int Bad<T>(TextWriter o) => 0;")]
    [InlineData("NST001", "public static int A(TextWriter o) => 0; public class D { [NstAction(\"b\", \"h\")] public int B(TextWriter o) => 0; }")]
    [InlineData("NST001", "public static int Bad(string s) => 0;")]
    [InlineData("NST001", "public static int Bad() => 0;")]
    [InlineData("NST001", "public static int A(TextWriter o) => 0; private static class D { [NstAction(\"b\", \"h\")] public static int B(TextWriter o) => 0; }")]
    [InlineData("NST001", "public static int A(TextWriter o) => 0; internal static class G<T> { [NstAction(\"b\", \"h\")] public static int B(TextWriter o) => 0; }")]
    [InlineData("NST002", "public static int A(TextWriter o) => 0; [NstAction(\"a\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST002", "public static int A(TextWriter o) => 0; [NstAction(\"actions\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST002", "public static int A(TextWriter o) => 0; [NstAction(\"--help\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST003", "public static int Bad(TextWriter o) { Console.WriteLine(1); return 0; }")]
    [InlineData("NST003", "public static int Bad(TextWriter o) { Console.Out.Write(1); return 0; }")]
    [InlineData("NST003", "public static int Bad(TextWriter o) { Console.SetError(o); return 0; }")]
    [InlineData("NST003", "public static int Bad(TextWriter o) { Console.Error.WriteLine(1); return 0; }")]
    [InlineData("NST003", "public static int Bad(TextWriter o) { Console.@WriteLine(1); return 0; }")]
    [InlineData("NST003", "public static int Bad(TextWriter o) { TextWriter w = Console.Out; w.Write(1); return 0; }")]
    [InlineData("NST003", "public static int Bad(TextWriter o) { Console.OpenStandardOutput().WriteByte(1); return 0; }")]
    [InlineData("NST005", "public static int A(TextWriter o) => 0; [NstAction(\"say \\\"hi\\\"\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST005", "public static int A(TextWriter o) => 0; [NstAction(\"Say\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST005", "public static int A(TextWriter o) => 0; [NstAction(\"a--b\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST005", "public static int A(TextWriter o) => 0; [NstAction(\"a-\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST005", "public static int A(TextWriter o) => 0; [NstAction(\"1a\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST005", "public static int A(TextWriter o) => 0; [NstAction(\"a_b\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST005", "public static int A(TextWriter o) => 0; [NstAction(\"\", \"h\")] public static int B(TextWriter o) => 0;")]
    public void Refuses_an_action_written_wrong_and_bakes_code_that_still_compiles(string id, string member, string? lines = "5", string? chars = "500")
    {
        var diagnostics = Generate(member, lines, chars).ToList();
        Assert.Contains(id, diagnostics.Select(d => d.Id));
        Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("CS", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Calls_an_action_whose_method_is_named_by_a_keyword() =>
        Assert.DoesNotContain(Generate("public static int @event(TextWriter o) => 0;", "5", "500"), d => d.Severity == DiagnosticSeverity.Error);

    [Fact]
    public void Lets_an_action_read_console_without_a_diagnostic() =>
        Assert.DoesNotContain(Generate("public static int A(TextWriter o) => Console.IsInputRedirected || Console.Out.Encoding.CodePage != 65001 || Console.Error.NewLine.Length > 2 ? 1 : 0;", "5", "500"),
            d => d.Id == "NST003" || d.Severity == DiagnosticSeverity.Error);

    [Fact]
    public void Fails_with_the_reason_instead_of_cut_json_when_the_model_outgrows_the_cap()
    {
        var (code, printed) = Invoke("public static int A(TextWriter o) => 0; [NstAction(\"b\", \"" + new string('h', 200) + "\")] public static int B(TextWriter o) => 0;", "200", "actions", "--json");
        Assert.Equal(1, code);
        Assert.StartsWith("nst actions --json is ", printed);
        Assert.DoesNotContain("[{", printed);
    }

    [Fact]
    public void Calls_the_action_even_beside_a_generic_overload_of_its_name() =>
        Assert.Equal(0, Invoke("public static int A(TextWriter o) => 0; public static int A<T>(T o) => 42;", "500", "a").Code);

    [Fact]
    public void Prints_a_reply_whole_or_fails_with_the_reason_instead_of_cutting_it()
    {
        const string member = "public static int A(TextWriter o, int n) { NstCappedWriter.WriteWhole(o, new string('x', n)); return 0; }";
        Assert.Equal((0, new string('x', 10) + Environment.NewLine), Invoke(member, "500", "a", "10"));
        var (code, printed) = Invoke(member, "500", "a", "1000");
        Assert.Equal(1, code);
        Assert.StartsWith("the reply is 1000 characters", printed);
    }

    [Fact]
    public void Writes_a_reply_escaped_only_where_json_needs_it() =>
        Assert.Equal("{\"folder\":\"/a&b<c>/café\",\"q\":\"\\\"\"}", Reply.Text(new System.Text.Json.Nodes.JsonObject { ["folder"] = "/a&b<c>/café", ["q"] = "\"" }));

    /// <summary>Compiles member as action "a" under a character cap, runs the generated runtime with args, and returns its code and what it printed.</summary>
    static (int Code, string Printed) Invoke(string member, string chars, params string[] args) => InvokeWith(member, chars, null, args);

    /// <summary>As Invoke, with principles as the text of the generator's principles.md and a line cap of 50 when it is not null.</summary>
    static (int Code, string Printed) InvokeWith(string member, string chars, string? principles, params string[] args)
    {
        var compilation = Compiled(member, principles is null ? "5" : "50", chars, out var diagnostics, principles);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        var run = System.Reflection.Assembly.Load(image.ToArray()).GetType("Nst.Actions")!.GetMethod("Run")!;
        using var output = new StringWriter();
        return ((int)run.Invoke(null, [args, output])!, output.ToString());
    }

    /// <summary>Runs the generator over a class holding member as action "a", and returns every diagnostic of the result.</summary>
    static IEnumerable<Diagnostic> Generate(string member, string? lines, string? chars, string? principles = null)
    {
        var output = Compiled(member, lines, chars, out var diagnostics, principles);
        return diagnostics.Concat(output.GetDiagnostics(TestContext.Current.CancellationToken));
    }

    /// <summary>The probe compilation of member as action "a" after the generator ran, and the generator's diagnostics.</summary>
    static Compilation Compiled(string member, string? lines, string? chars, out IEnumerable<Diagnostic> diagnostics, string? principles = null)
    {
        var source = $"using System; using System.IO; using Nst; static class C {{ [NstAction(\"a\", \"h\")] {member} }}";
        var compilation = CSharpCompilation.Create("probe", [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && a.Location.Length > 0).Select(a => MetadataReference.CreateFromFile(a.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var properties = new Dictionary<string, string>();
        if (lines is not null) properties["build_property.NstMaxOutputLines"] = lines;
        if (chars is not null) properties["build_property.NstMaxOutputChars"] = chars;
        var options = new Options(properties);
        CSharpGeneratorDriver.Create([new ActionGenerator().AsSourceGenerator()], principles is null ? null : [new Text("/k/principles.md", principles)], optionsProvider: options)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generated, TestContext.Current.CancellationToken);
        diagnostics = generated;
        return output;
    }

    /// <summary>Two principles in the knowledge file's form, the second with a line that runs past its first sentence.</summary>
    const string TwoPrinciples = "# Knowledge\n\nIntro.\n\n## first\nKeywords: x\nKeep the first. More of it.\n\n## second\nKeywords: y\nRelated: first\nKeep the second.\n";

    /// <summary>What nst with no arguments says nst is and does, above the principle lines.</summary>
    internal static readonly string[] About =
    [
        "nst is the harness that owns the work: its state, its memory and knowledge, its tools and their permissions, and the checks that approve its own improvement.",
        "Claude Code is only the engine that runs the model; a session does its work through nst.",
    ];

    [Fact]
    public void Prints_what_nst_does_then_the_principle_lines_with_no_arguments_and_only_the_commands_for_help()
    {
        const string member = "public static int A(TextWriter o) => 0; [NstAction(\"b\", \"hb\", 2)] public static int B(TextWriter o) => 0; "
            + "[NstAction(\"c\", \"hc\", 1)] public static int Cee(TextWriter o, string x) => 0; [NstAction(\"d\", \"hd\", 2)] public static int D(TextWriter o) => 0;";
        // The cap is wide enough for the machine file's own principle lines, which stand in place of the English ones when it holds them.
        var bare = InvokeWith(member, "100000", TwoPrinciples);
        Assert.Equal((0, string.Concat(About.Select(l => l + "\n")) + string.Concat(PrincipleLines.Shown(["Keep the first.", "Keep the second."]).Select(l => l + "\n")) + "nst help lists the commands.\n"), (bare.Code, bare.Printed.Replace("\r\n", "\n")));
        const string usage = "usage:\n  nst a  h\n  nst b  hb\n  nst c <x>  hc\n  nst d  hd\n  nst actions --json  every action as JSON\n";
        var help = InvokeWith(member, "2000", TwoPrinciples, "help");
        Assert.Equal((0, usage), (help.Code, help.Printed.Replace("\r\n", "\n")));
        var unknown = InvokeWith(member, "2000", TwoPrinciples, "nope");
        Assert.Equal((1, usage), (unknown.Code, unknown.Printed.Replace("\r\n", "\n")));
        Assert.Contains("{\"name\":\"b\",\"help\":\"hb\",\"principle\":2,", InvokeWith(member, "2000", TwoPrinciples, "actions", "--json").Printed);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(-1)]
    public void Refuses_an_action_that_names_a_principle_the_knowledge_file_does_not_hold(int principle) =>
        Assert.Contains("NST006", Generate($"public static int A(TextWriter o) => 0; [NstAction(\"b\", \"h\", {principle})] public static int B(TextWriter o) => 0;", "5", "500", TwoPrinciples).Select(d => d.Id));

    sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) => Microsoft.CodeAnalysis.Text.SourceText.From(text);
    }

    sealed class Options(Dictionary<string, string> global) : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptionsProvider
    {
        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GlobalOptions { get; } = new Values(global);
        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Values([]);
        public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(AdditionalText text) => new Values([]);
    }

    sealed class Values(Dictionary<string, string> values) : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
