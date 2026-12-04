using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nst.Generators;

/// <summary>Bakes every [NstAction] method into one runtime: registration, argument parsing, usage and the output cap.</summary>
/// <remarks>An action is written once as a method; nothing else is written by hand to add it.</remarks>
[Generator]
public sealed class ActionGenerator : IIncrementalGenerator
{
    const string Attribute = "Nst.NstActionAttribute";
    const string CapProperty = "NstMaxOutputLines";

    static readonly DiagnosticDescriptor Shape = Rule("NST001", "An [NstAction] method is static, returns int, and takes a TextWriter first, then only string or int parameters");
    static readonly DiagnosticDescriptor Duplicate = Rule("NST002", "Two [NstAction] methods share the name '{0}'");
    static readonly DiagnosticDescriptor ConsoleUse = Rule("NST003", "An [NstAction] method writes to its TextWriter, never to Console, so the output cap holds");
    static readonly DiagnosticDescriptor NoCap = Rule("NST004", "The trusted limit " + CapProperty + " is not set in Directory.Build.props");

    static readonly DiagnosticDescriptor BadName = Rule("NST005", "The [NstAction] name '{0}' is not lower-case words of letters and digits joined by single dashes");

    /// <summary>Whether name is a command word: lower-case letters and digits in words joined by single dashes, starting with a letter.</summary>
    static bool IsName(string name)
    {
        if (name.Length == 0 || name[0] is < 'a' or > 'z' || name[name.Length - 1] == '-') return false;
        for (var i = 0; i < name.Length; i++)
            if (!(name[i] is >= 'a' and <= 'z' or >= '0' and <= '9' || name[i] == '-' && name[i - 1] != '-')) return false;
        return true;
    }

    static DiagnosticDescriptor Rule(string id, string message) => new(id, message, message, "Nst", DiagnosticSeverity.Error, isEnabledByDefault: true);

    const string Runtime = """
        namespace Nst
        {
            /// <summary>Marks a method as an nst action: name is the command word, help the one line usage shows.</summary>
            [global::System.AttributeUsage(global::System.AttributeTargets.Method)]
            internal sealed class NstActionAttribute : global::System.Attribute
            {
                public NstActionAttribute(string name, string help) { }
            }

            /// <summary>Passes text through until it has written its line cap, then drops the rest.</summary>
            internal sealed class NstCappedWriter : global::System.IO.TextWriter
            {
                readonly global::System.IO.TextWriter inner;
                readonly int cap;
                int lines;
                public NstCappedWriter(global::System.IO.TextWriter inner, int cap) { this.inner = inner; this.cap = cap; }
                public override global::System.Text.Encoding Encoding => inner.Encoding;
                public override void Write(char value)
                {
                    if (lines >= cap) return;
                    inner.Write(value);
                    if (value == '\n') lines++;
                }
                public override void Flush() => inner.Flush();
            }
        }
        """;

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(c => c.AddSource("NstRuntime.g.cs", Runtime));
        var actions = context.SyntaxProvider.ForAttributeWithMetadataName(Attribute,
            static (node, _) => node is MethodDeclarationSyntax,
            static (c, _) => Describe((IMethodSymbol)c.TargetSymbol, c.Attributes[0], (MethodDeclarationSyntax)c.TargetNode, c.SemanticModel)).Collect();
        var cap = context.AnalyzerConfigOptionsProvider.Select(static (o, _) =>
            o.GlobalOptions.TryGetValue("build_property." + CapProperty, out var v) && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : (int?)null);
        context.RegisterSourceOutput(actions.Combine(cap), static (c, pair) => Emit(c, pair.Left, pair.Right));
    }

    sealed class Action
    {
        public string Name = "", Help = "", Call = "";
        public List<Parameter> Parameters = [];
        public List<Diagnostic> Problems = [];
        public Location? Where;
    }

    static readonly Action[] Reserved = [new() { Name = "actions" }, new() { Name = "--help" }];

    sealed class Parameter
    {
        public string Name = "", Type = "";
        public string? Default;
    }

    static Action Describe(IMethodSymbol method, AttributeData attribute, MethodDeclarationSyntax syntax, SemanticModel model)
    {
        var args = attribute.ConstructorArguments;
        var action = new Action
        {
            Name = args.Length > 0 ? args[0].Value as string ?? "" : "",
            Help = args.Length > 1 ? args[1].Value as string ?? "" : "",
            // A method named by a keyword, as @event, is called with its @.
            Call = method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "."
                + (SyntaxFacts.GetKeywordKind(method.Name) != SyntaxKind.None ? "@" : "") + method.Name,
            Where = syntax.Identifier.GetLocation(),
        };
        var ps = method.Parameters;
        var shaped = method.IsStatic && method.ReturnType.SpecialType == SpecialType.System_Int32
            && ps.Length > 0 && ps[0].Type.ToDisplayString() == "System.IO.TextWriter"
            && ps.Skip(1).All(p => p.Type.SpecialType is SpecialType.System_String or SpecialType.System_Int32);
        if (!shaped) action.Problems.Add(Diagnostic.Create(Shape, action.Where));
        if (!IsName(action.Name)) action.Problems.Add(Diagnostic.Create(BadName, action.Where, action.Name));
        foreach (var p in ps.Skip(1))
            action.Parameters.Add(new Parameter
            {
                Name = p.Name,
                Type = p.Type.SpecialType == SpecialType.System_Int32 ? "int" : "string",
                Default = !p.HasExplicitDefaultValue ? null
                    : p.ExplicitDefaultValue is string s ? SymbolDisplay.FormatLiteral(s, quote: true)
                    : p.ExplicitDefaultValue is int i ? i.ToString(CultureInfo.InvariantCulture)
                    : "null",
            });
        foreach (var access in syntax.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
            if (model.GetSymbolInfo(access.Expression).Symbol is INamedTypeSymbol { Name: "Console", ContainingNamespace.Name: "System" })
                action.Problems.Add(Diagnostic.Create(ConsoleUse, access.GetLocation()));
        return action;
    }

    static string Json(string s)
    {
        var b = new StringBuilder("\"");
        foreach (var c in s)
            b.Append(c switch { '"' => "\\\"", '\\' => "\\\\", < ' ' => $"\\u{(int)c:x4}", _ => c.ToString() });
        return b.Append('"').ToString();
    }

    static void Emit(SourceProductionContext context, ImmutableArray<Action> actions, int? cap)
    {
        foreach (var problem in actions.SelectMany(a => a.Problems)) context.ReportDiagnostic(problem);
        // "actions" and "--help" are nst's own words, so an action by either name is a twin of them.
        foreach (var twin in actions.Concat(Reserved).GroupBy(a => a.Name).Where(g => g.Count() > 1).SelectMany(g => g.Where(a => a.Where is not null).Skip(g.Any(a => a.Where is null) ? 0 : 1)))
            context.ReportDiagnostic(Diagnostic.Create(Duplicate, twin.Where, twin.Name));
        if (cap is null) { context.ReportDiagnostic(Diagnostic.Create(NoCap, Location.None)); return; }

        var cases = new StringBuilder();
        foreach (var a in actions.Where(a => a.Problems.Count == 0).GroupBy(a => a.Name).Select(g => g.First()))
        {
            var required = a.Parameters.Count(p => p.Default is null);
            cases.Append($"                case {SymbolDisplay.FormatLiteral(a.Name, quote: true)} when args.Length >= {1 + required} && args.Length <= {1 + a.Parameters.Count}:\n                {{\n");
            for (var i = 0; i < a.Parameters.Count; i++)
            {
                var p = a.Parameters[i];
                var given = $"args.Length > {i + 1}";
                cases.Append(p.Type == "int"
                    ? $"                    int a{i} = {p.Default ?? "0"};\n                    if ({given} && !int.TryParse(args[{i + 1}], global::System.Globalization.NumberStyles.AllowLeadingSign, global::System.Globalization.CultureInfo.InvariantCulture, out a{i})) break;\n"
                    : $"                    string a{i} = {given} ? args[{i + 1}] : {p.Default ?? "\"\""};\n");
            }
            cases.Append($"                    return {a.Call}(output{string.Concat(Enumerable.Range(0, a.Parameters.Count).Select(i => $", a{i}"))});\n                }}\n");
        }
        var usage = string.Join(",\n            ", actions.Select(a =>
            SymbolDisplay.FormatLiteral(string.Join(" ", new[] { a.Name }.Concat(a.Parameters.Select(p => p.Default is null ? $"<{p.Name}>" : $"[{p.Name}]"))) + "  " + a.Help, quote: true)));
        var model = "[" + string.Join(",", actions.Select(a =>
            $"{{\"name\":{Json(a.Name)},\"help\":{Json(a.Help)},\"parameters\":[" + string.Join(",", a.Parameters.Select(p =>
                $"{{\"name\":{Json(p.Name)},\"type\":\"{p.Type}\",\"optional\":{(p.Default is null ? "false" : "true")}}}")) + "]}")) + "]";

        context.AddSource("NstActions.g.cs", $$"""
            namespace Nst
            {
                /// <summary>Every [NstAction] of this assembly, baked by the action generator.</summary>
                internal static class Actions
                {
                    /// <summary>The trusted line cap: no call prints more lines than this.</summary>
                    public const int MaxOutputLines = {{cap}};

                    public static readonly string[] Usage =
                    {
                        {{usage}}
                    };

                    /// <summary>Every action, its help and its parameters, as one JSON array: what nst actions --json prints.</summary>
                    public const string Model = {{SymbolDisplay.FormatLiteral(model, quote: true)}};

                    /// <summary>Runs the action args name, printing through the line cap; unknown or ill-formed calls print usage and return 1,
                    /// and an action that throws prints the exception's message and returns 1, so no action catches for itself.</summary>
                    public static int Run(string[] args, global::System.IO.TextWriter writer)
                    {
                        var output = new global::Nst.NstCappedWriter(writer, MaxOutputLines);
                        try
                        {
                            switch (args.Length > 0 ? args[0] : "")
                            {
            {{cases}}                                case "actions" when args.Length == 2 && args[1] == "--json":
                                    output.WriteLine(Model);
                                    return 0;
                                default: break;
                            }
                            output.WriteLine("usage:");
                            foreach (var line in Usage) output.WriteLine("  nst " + line);
                            output.WriteLine("  nst actions --json  every action as JSON");
                            return args.Length == 1 && args[0] == "--help" ? 0 : 1;
                        }
                        catch (global::System.Exception e) { output.WriteLine(e.Message); return 1; }
                        finally { output.Flush(); }
                    }
                }
            }
            """);
    }
}
