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
    const string LinesProperty = "NstMaxOutputLines";
    const string CharsProperty = "NstMaxOutputChars";

    static readonly DiagnosticDescriptor Shape = Rule("NST001", "An [NstAction] method is public or internal, static and not generic, in a type that is public or internal and not generic; it returns int and takes a TextWriter first, then only string or int parameters passed by value, the last of them a params string[] when it takes any number of arguments");
    static readonly DiagnosticDescriptor Duplicate = Rule("NST002", "Two [NstAction] methods share the name '{0}'");
    static readonly DiagnosticDescriptor ConsoleUse = Rule("NST003", "An [NstAction] method writes to its TextWriter, never to Console, so the caller that passed the writer gets all it prints");
    static readonly DiagnosticDescriptor NoCap = Rule("NST004", "The trusted limit {0} is not set in Directory.Build.props");

    static readonly DiagnosticDescriptor BadName = Rule("NST005", "The [NstAction] name '{0}' is not lower-case words of letters and digits joined by single dashes");

    static readonly DiagnosticDescriptor NoPrinciple = Rule("NST006", "The [NstAction] '{0}' keeps principle {1}, but knowledge/principles.md, an AdditionalFiles item, has no principle {1}");

    /// <summary>The knowledge file of the first principles, read for the lines nst with no arguments prints.</summary>
    const string PrinciplesFile = "principles.md";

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
            /// <summary>Marks a method as an nst action: name is the command word, help the one line usage shows, and principle the
            /// number of the first principle it keeps (knowledge/principles.md), or 0 while it keeps none yet.</summary>
            [global::System.AttributeUsage(global::System.AttributeTargets.Method)]
            internal sealed class NstActionAttribute : global::System.Attribute
            {
                public NstActionAttribute(string name, string help, int principle = 0) { }
            }

            /// <summary>The lines and characters one call may still print, shared by every writer the call prints through.</summary>
            internal sealed class NstBudget
            {
                readonly int maxLines, maxChars, reasonLines, reasonChars;
                int lines, chars;
                public NstBudget(int maxLines, int maxChars, int reasonLines, int reasonChars)
                {
                    this.maxLines = maxLines; this.maxChars = maxChars; this.reasonLines = reasonLines; this.reasonChars = reasonChars;
                }
                /// <summary>Whether c may still be printed, counting it if so; the room kept for a failure's reason is not given out. pair says c is the LF of a CRLF on its own stream.</summary>
                public bool Take(char c, bool pair) => TakeWithin(c, pair, maxLines - reasonLines, maxChars - reasonChars);
                /// <summary>Whether a character of a failure's reason may still be printed, within the whole caps.</summary>
                public bool TakeReason(char c, bool pair) => TakeWithin(c, pair, maxLines, maxChars);
                /// <summary>Whether text could still be printed whole, outside the room kept for a failure's reason, after a stream whose last character was a CR when lastCr.</summary>
                public bool Fits(string text, bool lastCr)
                {
                    lock (this)
                    {
                        int l = lines, n = chars;
                        foreach (var c in text)
                        {
                            var pair = c == '\n' && lastCr;
                            if ((!pair && l >= maxLines - reasonLines) || n >= maxChars - reasonChars) return false;
                            n++;
                            if (c == '\r' || (c == '\n' && !pair)) l++;
                            lastCr = c == '\r';
                        }
                        return true;
                    }
                }
                /// <summary>Characters kept for a failure's reason that are still free, or -1 when no line is left for it.</summary>
                public int ReasonRoom() { lock (this) return lines >= maxLines ? -1 : global::System.Math.Min(reasonChars, maxChars - chars); }
                /// <summary>A CR, LF or CRLF ends a line, as readers such as TextReader.ReadLine take it; the LF of a CRLF ends the line its CR already counted.</summary>
                bool TakeWithin(char c, bool pair, int lineCap, int charCap)
                {
                    lock (this)
                    {
                        if ((!pair && lines >= lineCap) || chars >= charCap) return false;
                        chars++;
                        if (c == '\r' || (c == '\n' && !pair)) lines++;
                        return true;
                    }
                }
            }

            /// <summary>Passes text through while its budget lasts, then drops the rest.</summary>
            internal sealed class NstCappedWriter : global::System.IO.TextWriter
            {
                readonly global::System.IO.TextWriter inner;
                readonly NstBudget budget;
                public NstCappedWriter(global::System.IO.TextWriter inner, NstBudget budget) { this.inner = inner; this.budget = budget; }
                public override global::System.Text.Encoding Encoding => inner.Encoding;
                /// <summary>Whether the last character this writer printed was a CR; each stream keeps its own, since a reader pairs CR and LF only on one stream.</summary>
                bool lastCr;
                public override void Write(char value)
                {
                    if (budget.Take(value, value == '\n' && lastCr)) { inner.Write(value); lastCr = value == '\r'; }
                }
                public override void Flush() => inner.Flush();
                /// <summary>Prints line and a line end through writer whole, or throws the reason when the cap cannot hold it, so a reply such as JSON is never printed cut.</summary>
                public static void WriteWhole(global::System.IO.TextWriter writer, string line)
                {
                    if (writer is NstCappedWriter capped && !capped.budget.Fits(line + new string(capped.CoreNewLine), capped.lastCr))
                        throw new global::System.InvalidOperationException($"the reply is {line.Length} characters, more than the output cap leaves, so none of it is printed");
                    writer.WriteLine(line);
                }
                /// <summary>Writes a failure's reason, its lines, ended by CR or LF, joined by ' | ', in the room the budget kept for it, never splitting a surrogate pair.</summary>
                public void WriteReason(string reason)
                {
                    var line = global::System.Text.RegularExpressions.Regex.Replace(reason.Trim(), @"\s*[\r\n]\s*", " | ");
                    var room = budget.ReasonRoom() - CoreNewLine.Length;
                    if (room < 0) return;
                    if (line.Length > room)
                    {
                        var cut = room > 0 && char.IsHighSurrogate(line[room - 1]) ? room - 1 : room;
                        line = line.Substring(0, cut);
                    }
                    foreach (var c in line + new string(CoreNewLine))
                        if (budget.TakeReason(c, c == '\n' && lastCr)) { inner.Write(c); lastCr = c == '\r'; }
                }
            }
        }
        """;

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(c => c.AddSource("NstRuntime.g.cs", Runtime));
        var actions = context.SyntaxProvider.ForAttributeWithMetadataName(Attribute,
            static (node, _) => node is MethodDeclarationSyntax,
            static (c, _) => Describe((IMethodSymbol)c.TargetSymbol, c.Attributes[0], (MethodDeclarationSyntax)c.TargetNode, c.SemanticModel)).Collect();
        var caps = context.AnalyzerConfigOptionsProvider.Select(static (o, _) => (Lines: Limit(o, LinesProperty), Chars: Limit(o, CharsProperty)));
        var principles = context.AdditionalTextsProvider
            .Where(static t => string.Equals(System.IO.Path.GetFileName(t.Path), PrinciplesFile, StringComparison.OrdinalIgnoreCase))
            .Select(static (t, ct) => PrincipleLines(t.GetText(ct)?.ToString() ?? "")).Collect();
        context.RegisterSourceOutput(actions.Combine(caps).Combine(principles),
            static (c, pair) => Emit(c, pair.Left.Left, pair.Left.Right.Lines, pair.Left.Right.Chars, pair.Right.IsEmpty ? ImmutableArray<string>.Empty : pair.Right[0]));
    }

    /// <summary>The line of each principle in a knowledge file, in order: the first sentence of the text under each "## id"
    /// heading of its "# Knowledge" section, after its Keywords and Related lines.</summary>
    static ImmutableArray<string> PrincipleLines(string markdown)
    {
        var lines = ImmutableArray.CreateBuilder<string>();
        var (inKnowledge, waiting) = (false, false);
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("# ", StringComparison.Ordinal)) (inKnowledge, waiting) = (line.Substring(2).Trim() == "Knowledge", false);
            else if (inKnowledge && line.StartsWith("## ", StringComparison.Ordinal)) waiting = true;
            else if (waiting && line.Length > 0 && !line.StartsWith("Keywords:", StringComparison.Ordinal) && !line.StartsWith("Related:", StringComparison.Ordinal))
            {
                var end = line.IndexOf(". ", StringComparison.Ordinal);
                lines.Add(end >= 0 ? line.Substring(0, end + 1) : line);
                waiting = false;
            }
        }
        return lines.ToImmutable();
    }

    /// <summary>The trusted limit the build property name sets, or null when it is not set to a whole number.</summary>
    static int? Limit(Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptionsProvider options, string name) =>
        options.GlobalOptions.TryGetValue("build_property." + name, out var v) && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    sealed class Action
    {
        public string Name = "", Help = "", Call = "";
        public int Principle;
        public List<Parameter> Parameters = [];
        public List<Diagnostic> Problems = [];
        public Location? Where;
    }

    static readonly Action[] Reserved = [new() { Name = "actions" }, new() { Name = "--help" }, new() { Name = "help" }];

    sealed class Parameter
    {
        public string Name = "", Type = "";
        public string? Default;
        /// <summary>Whether it is the last parameter, params string[], that takes every argument after the ones before it, however many.</summary>
        public bool Rest;
        /// <summary>The parameter as a usage line names it: &lt;name&gt; when needed, [name] when it may be left out, [name...] when it takes any number.</summary>
        public string Shown => Rest ? $"[{Name}...]" : Default is null ? $"<{Name}>" : $"[{Name}]";
    }

    /// <summary>Whether type is string[], the only array an action takes, as its last parameter with params.</summary>
    static bool IsStrings(ITypeSymbol type) => type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_String };

    static Action Describe(IMethodSymbol method, AttributeData attribute, MethodDeclarationSyntax syntax, SemanticModel model)
    {
        var args = attribute.ConstructorArguments;
        var action = new Action
        {
            Name = args.Length > 0 ? args[0].Value as string ?? "" : "",
            Help = args.Length > 1 ? args[1].Value as string ?? "" : "",
            Principle = args.Length > 2 && args[2].Value is int principle ? principle : 0,
            // A method named by a keyword, as @event, is called with its @.
            Call = method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "."
                + (SyntaxFacts.GetKeywordKind(method.Name) != SyntaxKind.None ? "@" : "") + method.Name,
            Where = syntax.Identifier.GetLocation(),
        };
        var ps = method.Parameters;
        // The baked call is written in this assembly outside the method's type, without type arguments, passing each value as is.
        var shaped = method.IsStatic && !method.IsGenericMethod && Reachable(method) && method.ReturnType.SpecialType == SpecialType.System_Int32
            && ps.Length > 0 && ps[0].Type.ToDisplayString() == "System.IO.TextWriter"
            && ps.All(p => p.RefKind == RefKind.None)
            && ps.Skip(1).All(p => p.IsParams ? p.Ordinal == ps.Length - 1 && IsStrings(p.Type) : p.Type.SpecialType is SpecialType.System_String or SpecialType.System_Int32);
        if (!shaped) action.Problems.Add(Diagnostic.Create(Shape, action.Where));
        if (!IsName(action.Name)) action.Problems.Add(Diagnostic.Create(BadName, action.Where, action.Name));
        foreach (var p in ps.Skip(1))
            action.Parameters.Add(new Parameter
            {
                Name = p.Name,
                Type = p.Type.SpecialType == SpecialType.System_Int32 ? "int" : "string",
                Rest = p.IsParams,
                Default = p.IsParams ? "global::System.Array.Empty<string>()" : !p.HasExplicitDefaultValue ? null
                    : p.ExplicitDefaultValue is string s ? SymbolDisplay.FormatLiteral(s, quote: true)
                    : p.ExplicitDefaultValue is int i ? i.ToString(CultureInfo.InvariantCulture)
                    : "null",
            });
        // Only what prints counts; reading Console, such as whether its input is redirected, prints nothing.
        foreach (var access in syntax.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Where(Writes))
            if (model.GetSymbolInfo(access.Expression).Symbol is INamedTypeSymbol { Name: "Console", ContainingNamespace.Name: "System" })
                action.Problems.Add(Diagnostic.Create(ConsoleUse, access.GetLocation()));
        return action;
    }

    /// <summary>Whether a member access on Console prints or hands out a writer: a Write call, SetOut or SetError, a standard output or error stream, or Out or Error used other than to read one of its properties.</summary>
    static bool Writes(MemberAccessExpressionSyntax access)
    {
        var member = access.Name.Identifier.ValueText;
        if (member is "Out" or "Error")
            return !(access.Parent is MemberAccessExpressionSyntax read && read.Expression == access && read.Parent is not InvocationExpressionSyntax);
        return member.StartsWith("Write", StringComparison.Ordinal) || member is "SetOut" or "SetError" or "OpenStandardOutput" or "OpenStandardError";
    }

    /// <summary>Whether the method and every type around it are public or internal, and none of those types is generic.</summary>
    static bool Reachable(IMethodSymbol method)
    {
        static bool Open(Accessibility a) => a is Accessibility.Public or Accessibility.Internal;
        if (!Open(method.DeclaredAccessibility)) return false;
        for (var type = method.ContainingType; type is not null; type = type.ContainingType)
            if (!Open(type.DeclaredAccessibility) || type.IsGenericType) return false;
        return true;
    }

    static string Json(string s)
    {
        var b = new StringBuilder("\"");
        foreach (var c in s)
            b.Append(c switch { '"' => "\\\"", '\\' => "\\\\", < ' ' => $"\\u{(int)c:x4}", _ => c.ToString() });
        return b.Append('"').ToString();
    }

    static void Emit(SourceProductionContext context, ImmutableArray<Action> actions, int? lines, int? chars, ImmutableArray<string> principles)
    {
        foreach (var problem in actions.SelectMany(a => a.Problems)) context.ReportDiagnostic(problem);
        foreach (var a in actions.Where(a => a.Principle != 0 && (a.Principle < 0 || a.Principle > principles.Length)))
            context.ReportDiagnostic(Diagnostic.Create(NoPrinciple, a.Where, a.Name, a.Principle));
        // "actions", "help" and "--help" are nst's own words, so an action by any of these names is a twin of them.
        foreach (var twin in actions.Concat(Reserved).GroupBy(a => a.Name).Where(g => g.Count() > 1).SelectMany(g => g.Where(a => a.Where is not null).Skip(g.Any(a => a.Where is null) ? 0 : 1)))
            context.ReportDiagnostic(Diagnostic.Create(Duplicate, twin.Where, twin.Name));
        if (lines is null) context.ReportDiagnostic(Diagnostic.Create(NoCap, Location.None, LinesProperty));
        if (chars is null) context.ReportDiagnostic(Diagnostic.Create(NoCap, Location.None, CharsProperty));
        if (lines is null || chars is null) return;

        var cases = new StringBuilder();
        foreach (var a in actions.Where(a => a.Problems.Count == 0).GroupBy(a => a.Name).Select(g => g.First()))
        {
            var required = a.Parameters.Count(p => p.Default is null);
            // An action whose last parameter takes the rest has no most arguments.
            var most = a.Parameters.Any(p => p.Rest) ? "" : $" && args.Length <= {1 + a.Parameters.Count}";
            cases.Append($"                case {SymbolDisplay.FormatLiteral(a.Name, quote: true)} when args.Length >= {1 + required}{most}:\n                {{\n");
            for (var i = 0; i < a.Parameters.Count; i++)
            {
                var p = a.Parameters[i];
                var given = $"args.Length > {i + 1}";
                cases.Append(p.Rest
                    ? $"                    string[] a{i} = {given} ? args[{i + 1}..] : {p.Default};\n"
                    : p.Type == "int"
                    ? $"                    int a{i} = {p.Default ?? "0"};\n                    if ({given} && !int.TryParse(args[{i + 1}], global::System.Globalization.NumberStyles.AllowLeadingSign, global::System.Globalization.CultureInfo.InvariantCulture, out a{i})) break;\n"
                    : $"                    string a{i} = {given} ? args[{i + 1}] : {p.Default ?? "\"\""};\n");
            }
            // Typed as TextWriter, the writer cannot pick a generic overload of the action's name over the action itself.
            cases.Append($"                    return {a.Call}((global::System.IO.TextWriter)output{string.Concat(Enumerable.Range(0, a.Parameters.Count).Select(i => $", a{i}"))});\n                }}\n");
        }
        string Line(Action a, string indent) => indent + "nst " + string.Join(" ", new[] { a.Name }.Concat(a.Parameters.Select(p => p.Shown))) + "  " + a.Help;
        bool Kept(Action a) => a.Principle >= 1 && a.Principle <= principles.Length;
        // nst with no arguments, the first thing a session sees, prints what nst is and then the first principle lines as they
        // are; nst help is the plain list of commands. The principle an action keeps is only in the machine-read model below.
        var first = string.Join(",\n            ", principles.Select(p => SymbolDisplay.FormatLiteral(p, quote: true)));
        var listed = new List<string> { "usage:" };
        listed.AddRange(actions.Select(a => Line(a, "  ")));
        var usage = string.Join(",\n            ", listed.Select(l => SymbolDisplay.FormatLiteral(l, quote: true)));
        // Each action's own shape, so a call with wrong arguments answers with that action's usage line and what was wrong, not the
        // whole list: the first action of a name, as the cases above call it.
        var shapes = string.Join(",\n            ", actions.Where(a => a.Problems.Count == 0).GroupBy(a => a.Name).Select(g => g.First()).Select(a =>
            $"({SymbolDisplay.FormatLiteral(a.Name, quote: true)}, {a.Parameters.Count(p => p.Default is null)}, new string[] {{ "
            + string.Join(", ", a.Parameters.Select(p => SymbolDisplay.FormatLiteral(p.Shown, quote: true)))
            + " }, new bool[] { " + string.Join(", ", a.Parameters.Select(p => p.Type == "int" ? "true" : "false")) + " }, " + (a.Parameters.Any(p => p.Rest) ? "true" : "false") + ")"));
        var model = "[" + string.Join(",", actions.Select(a =>
            $"{{\"name\":{Json(a.Name)},\"help\":{Json(a.Help)},\"principle\":{(Kept(a) ? a.Principle : 0)},\"parameters\":[" + string.Join(",", a.Parameters.Select(p =>
                $"{{\"name\":{Json(p.Name)},\"type\":\"{p.Type}\",\"optional\":{(p.Default is null ? "false" : "true")}{(p.Rest ? ",\"rest\":true" : "")}}}")) + "]}")) + "]";

        context.AddSource("NstActions.g.cs", $$"""
            namespace Nst
            {
                /// <summary>Every [NstAction] of this assembly, baked by the action generator.</summary>
                internal static class Actions
                {
                    /// <summary>The trusted line cap: no call prints more lines than this.</summary>
                    public const int MaxOutputLines = {{lines}};

                    /// <summary>The trusted character cap: no call prints more characters than this, however long its lines.</summary>
                    public const int MaxOutputChars = {{chars}};

                    /// <summary>Lines of the line cap kept back for a failure's reason.</summary>
                    public const int ReasonLines = {{(lines > 1 ? 1 : 0)}};

                    /// <summary>Characters of the character cap kept back for a failure's reason.</summary>
                    public const int ReasonChars = {{System.Math.Min(500, chars.Value / 4)}};

                    public static readonly string[] Usage =
                    {
                        {{usage}}
                    };

                    /// <summary>Each action's name, how many of its parameters it needs, its parameters as its usage line names them,
                    /// which of them are whole numbers, and whether its last takes any number of arguments: what a call with wrong arguments is told.</summary>
                    static readonly (string Name, int Required, string[] Parameters, bool[] Whole, bool AnyNumber)[] Shapes =
                    {
                        {{shapes}}
                    };

                    /// <summary>What nst is and does, printed first, above the principle lines.</summary>
                    public static readonly string[] About =
                    {
                        "nst is the harness that owns the work: its state, its memory and knowledge, its tools and their permissions, and the checks that approve its own improvement.",
                        "Claude Code is only the engine that runs the model; a session does its work through nst."
                    };

                    /// <summary>The one line under the principle lines that leads to the commands.</summary>
                    public const string PointerLine = "nst help lists the commands.";

                    /// <summary>The first principle lines, word for word: what nst with no arguments prints.</summary>
                    public static readonly string[] Principles =
                    {
                        {{first}}
                    };

                    /// <summary>Every action, its help and its parameters, as one JSON array: what nst actions --json prints.</summary>
                    public const string Model = {{SymbolDisplay.FormatLiteral(model, quote: true)}};

                    static readonly object Gate = new object(); // Console is one per process, so one call runs at a time.

                    /// <summary>Runs the action args name; an unknown or ill-formed call prints what was wrong and that action's usage line and returns 1, and an action that throws
                    /// prints the exception's message and returns 1. Its writer and Console share the caps while it runs.</summary>
                    public static int Run(string[] args, global::System.IO.TextWriter writer)
                    {
                        lock (Gate)
                        {
                            var budget = new global::Nst.NstBudget(MaxOutputLines, MaxOutputChars, ReasonLines, ReasonChars);
                            var (stdout, stderr) = (global::System.Console.Out, global::System.Console.Error);
                            var output = new global::Nst.NstCappedWriter(writer, budget);
                            var error = new global::Nst.NstCappedWriter(stderr, budget);
                            global::System.Console.SetOut(output);
                            global::System.Console.SetError(error);
                            try { return Call(args, output); }
                            finally
                            {
                                output.Flush();
                                error.Flush();
                                global::System.Console.SetOut(stdout);
                                global::System.Console.SetError(stderr);
                            }
                        }
                    }

                    static int Call(string[] args, global::Nst.NstCappedWriter output)
                    {
                        try
                        {
                            if (args.Length == 0 && Principles.Length > 0)
                            {
                                foreach (var line in About) output.WriteLine(line);
                                foreach (var line in global::Nst.PrincipleLines.Shown(Principles)) output.WriteLine(line);
                                output.WriteLine(PointerLine);
                                return 0;
                            }
                            switch (args.Length > 0 ? args[0] : "")
                            {
            {{cases}}                                case "actions" when args.Length == 2 && args[1] == "--json":
                                    // Cut JSON reads as a model with actions missing, so a model the cap cannot hold whole is a failure instead.
                                    if (Model.Length + global::System.Environment.NewLine.Length > MaxOutputChars - ReasonChars || MaxOutputLines - ReasonLines < 1)
                                        throw new global::System.InvalidOperationException($"nst actions --json is {Model.Length} characters on one line, more than the output cap leaves ({MaxOutputChars - ReasonChars} characters, {MaxOutputLines - ReasonLines} lines); raise NstMaxOutputChars");
                                    output.WriteLine(Model);
                                    return 0;
                                default: break;
                            }
                            if (args.Length == 0 || args[0] is "--help" or "help")
                            {
                                foreach (var line in Usage) output.WriteLine(line);
                                output.WriteLine("  nst actions --json  every action as JSON");
                                return args.Length == 1 ? 0 : 1;
                            }
                            return Wrong(args, output);
                        }
                        catch (global::System.Exception e) { output.WriteReason(e.Message); return 1; }
                    }

                    /// <summary>Answers a call no case took in two lines, what was wrong and that action's own usage line, or, for a name no
                    /// action has, in one line, so the caller sees at once what to change.</summary>
                    static int Wrong(string[] args, global::Nst.NstCappedWriter output)
                    {
                        var name = args[0];
                        if (name == "actions")
                        {
                            output.WriteLine("nst actions: it takes only --json");
                            output.WriteLine("usage: nst actions --json");
                            return 1;
                        }
                        foreach (var shape in Shapes)
                        {
                            if (shape.Name != name) continue;
                            var given = args.Length - 1;
                            var most = shape.Parameters.Length;
                            string wrong;
                            if (given > most && !shape.AnyNumber)
                            {
                                string flag = null;
                                for (var i = 1 + most; i < args.Length && flag is null; i++)
                                    if (args[i].StartsWith("-", global::System.StringComparison.Ordinal) && args[i].Length > 1) flag = args[i];
                                var extra = new global::System.Collections.Generic.List<string>();
                                for (var i = 1 + most; i < args.Length; i++) extra.Add("'" + Cut(args[i]) + "'");
                                wrong = flag is not null ? $"unknown flag '{Cut(flag)}'"
                                    : $"too many arguments: {given} given, it takes at most {most}; left over: {string.Join(" ", extra)}";
                            }
                            else if (given < shape.Required)
                                wrong = "missing " + string.Join(" ", shape.Parameters, given, shape.Required - given);
                            else
                            {
                                wrong = "its arguments do not fit it";
                                for (var i = 0; i < given && i < shape.Whole.Length; i++)
                                    if (shape.Whole[i] && !int.TryParse(args[i + 1], global::System.Globalization.NumberStyles.AllowLeadingSign, global::System.Globalization.CultureInfo.InvariantCulture, out _))
                                    {
                                        wrong = $"{shape.Parameters[i]} must be a whole number, not '{Cut(args[i + 1])}'";
                                        break;
                                    }
                            }
                            output.WriteLine($"nst {name}: {wrong}");
                            output.WriteLine("usage: nst " + name + (most > 0 ? " " + string.Join(" ", shape.Parameters) : ""));
                            return 1;
                        }
                        output.WriteLine($"nst: no action is named '{Cut(name)}'; nst help lists the commands");
                        return 1;
                    }

                    /// <summary>A word of the call as the answer quotes it: one line, at most 60 characters.</summary>
                    static string Cut(string word)
                    {
                        var line = word.Replace("\r", " ").Replace("\n", " ");
                        return line.Length <= 60 ? line : line.Substring(0, 57) + "...";
                    }
                }
            }
            """);
    }
}
