using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Nst.Generators;
using Xunit;

namespace Nst.Tests;

/// <summary>Sample actions, written the one way an action is written.</summary>
static class SampleActions
{
    [NstAction("say", "print a word some times")]
    public static int Say(TextWriter output, string word, int times = 2)
    {
        for (var i = 0; i < times; i++) output.WriteLine(word);
        return 0;
    }
}

public class ActionTests
{
    static string Run(params string[] args)
    {
        var output = new StringWriter();
        var code = Actions.Run(args, output);
        return $"{code}:{output.ToString().Replace("\r\n", "\n")}";
    }

    [Fact]
    public void Runs_an_action_with_its_arguments_parsed_and_defaults_filled() =>
        Assert.Equal(["0:a\na\na\n", "0:b\nb\n"], [Run("say", "a", "3"), Run("say", "b")]);

    [Fact]
    public void Prints_at_most_the_trusted_line_cap_set_in_the_settings_source()
    {
        var cap = int.Parse(XDocument.Load(Path.Combine(Repo.Root, "Directory.Build.props")).Descendants("NstMaxOutputLines").Single().Value);
        Assert.Equal(cap, Run("say", "x", (cap * 2).ToString()).Count(c => c == '\n'));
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
    public void Lists_every_action_as_json_from_the_model_that_runs_it() =>
        Assert.Equal("0:[{\"name\":\"say\",\"help\":\"print a word some times\",\"parameters\":[{\"name\":\"word\",\"type\":\"string\",\"optional\":false},{\"name\":\"times\",\"type\":\"int\",\"optional\":true}]}]\n",
            Run("actions", "--json"));

    [Theory]
    [InlineData("NST004", "public static int A(TextWriter o) => 0;", null)]
    [InlineData("NST001", "public static void Bad(TextWriter o) { }")]
    [InlineData("NST001", "public static int Bad(TextWriter o, double x) => 0;")]
    [InlineData("NST002", "public static int A(TextWriter o) => 0; [NstAction(\"a\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST002", "public static int A(TextWriter o) => 0; [NstAction(\"actions\", \"h\")] public static int B(TextWriter o) => 0;")]
    [InlineData("NST003", "public static int Bad(TextWriter o) { Console.WriteLine(1); return 0; }")]
    [InlineData("NST005", "public static int A(TextWriter o) => 0; [NstAction(\"say \\\"hi\\\"\", \"h\")] public static int B(TextWriter o) => 0;")]
    public void Refuses_an_action_written_wrong(string id, string member, string? cap = "5")
    {
        var source = $"using System; using System.IO; using Nst; static class C {{ [NstAction(\"a\", \"h\")] {member} }}";
        var compilation = CSharpCompilation.Create("probe", [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && a.Location.Length > 0).Select(a => MetadataReference.CreateFromFile(a.Location)));
        var options = new Options(cap is null ? [] : new() { ["build_property.NstMaxOutputLines"] = cap });
        CSharpGeneratorDriver.Create([new ActionGenerator().AsSourceGenerator()], optionsProvider: options)
            .RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics, TestContext.Current.CancellationToken);
        Assert.Contains(id, diagnostics.Select(d => d.Id));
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
