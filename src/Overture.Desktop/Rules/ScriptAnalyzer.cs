using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Overture.Contracts.Rules;
using Overture.Scripting;

namespace Overture.Desktop.Rules;

/// <summary>Compiler diagnostics and completion for the editor, compiled exactly as the rules worker compiles scripts.</summary>
internal static class ScriptAnalyzer
{
    private static readonly SymbolDisplayFormat DescriptionFormat = SymbolDisplayFormat.MinimallyQualifiedFormat
        .AddMemberOptions(SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeContainingType)
        .AddParameterOptions(SymbolDisplayParameterOptions.IncludeName);

    private static readonly string[] Keywords =
    [
        "as", "async", "await", "bool", "break", "byte", "case", "catch", "char", "const", "continue", "decimal",
        "default", "do", "double", "else", "false", "finally", "float", "for", "foreach", "if", "in", "int", "is",
        "long", "new", "null", "object", "out", "return", "static", "string", "switch", "throw", "true", "try",
        "typeof", "var", "void", "when", "while"
    ];

    public static IReadOnlyList<ScriptProblem> Diagnose(string source, CancellationToken cancellationToken)
    {
        var compilation = RuleCompilation.Create(source).GetCompilation();
        return compilation.GetDiagnostics(cancellationToken)
            .Where(diagnostic => !diagnostic.IsSuppressed && diagnostic.Severity >= DiagnosticSeverity.Warning)
            .Select(ToProblem)
            .OrderBy(problem => problem.Start < 0 ? int.MaxValue : problem.Start)
            .ToArray();
    }

    /// <summary>The symbols that can be written at <paramref name="position"/>, after any partial word before it.</summary>
    public static ScriptCompletions Complete(string source, int position, CancellationToken cancellationToken)
    {
        position = Math.Clamp(position, 0, source.Length);
        var start = position;
        while (start > 0 && (char.IsLetterOrDigit(source[start - 1]) || source[start - 1] == '_'))
        {
            start--;
        }

        var compilation = RuleCompilation.Create(source).GetCompilation();
        var tree = compilation.SyntaxTrees.Single();
        var model = compilation.GetSemanticModel(tree);
        var root = tree.GetRoot(cancellationToken);

        IEnumerable<ISymbol> symbols;
        var keywords = Enumerable.Empty<string>();
        var dot = start > 0 && source[start - 1] == '.' ? root.FindToken(start - 1) : default;
        if (dot.IsKind(SyntaxKind.DotToken))
        {
            if (MemberContainer(dot, model, cancellationToken) is not var (container, instance))
            {
                return ScriptCompletions.None;
            }

            symbols = model.LookupSymbols(start, container, includeReducedExtensionMethods: true)
                .Where(symbol => instance ? !symbol.IsStatic || symbol is IMethodSymbol { IsExtensionMethod: true } : symbol.IsStatic || symbol is INamespaceOrTypeSymbol);
        }
        else
        {
            var token = root.FindToken(Math.Max(0, start - 1));
            if (token.IsKind(SyntaxKind.StringLiteralToken) || token.IsKind(SyntaxKind.NumericLiteralToken) ||
                root.FindTrivia(Math.Max(0, start - 1)).IsKind(SyntaxKind.SingleLineCommentTrivia))
            {
                return ScriptCompletions.None;
            }

            symbols = model.LookupSymbols(start);
            keywords = Keywords;
        }

        var items = symbols
            .Where(symbol => symbol.CanBeReferencedByName && !symbol.IsImplicitlyDeclared)
            .Where(symbol => symbol is not INamedTypeSymbol { IsScriptClass: true })
            .Where(symbol => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.NotApplicable ||
                symbol.ContainingType is { IsScriptClass: true })
            .GroupBy(symbol => symbol.Name, StringComparer.Ordinal)
            .Select(group => new ScriptCompletion(group.Key, KindOf(group.First()), Describe(group.ToArray())))
            .Concat(keywords.Select(keyword => new ScriptCompletion(keyword, "Keyword", keyword + " keyword")))
            .DistinctBy(item => item.Text, StringComparer.Ordinal)
            .OrderBy(item => item.Text, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new ScriptCompletions(start, position - start, items);
    }

    /// <summary>The type or namespace whose members can follow the dot, and whether they are instance members.</summary>
    private static (INamespaceOrTypeSymbol Container, bool Instance)? MemberContainer(
        SyntaxToken dot, SemanticModel model, CancellationToken cancellationToken)
    {
        var left = dot.Parent switch
        {
            MemberAccessExpressionSyntax access => access.Expression,
            QualifiedNameSyntax qualified => qualified.Left,
            MemberBindingExpressionSyntax binding =>
                binding.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>()?.Expression,
            _ => null
        };
        if (left is null)
        {
            return null;
        }

        if (model.GetSymbolInfo(left, cancellationToken).Symbol is INamespaceOrTypeSymbol named)
        {
            return (named, false);
        }

        var type = model.GetTypeInfo(left, cancellationToken).Type;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        return type is null or IErrorTypeSymbol ? null : (type, true);
    }

    private static string KindOf(ISymbol symbol)
    {
        return symbol switch
        {
            IMethodSymbol => "Method",
            IPropertySymbol => "Property",
            IFieldSymbol { IsConst: true } => "Constant",
            IFieldSymbol => "Field",
            ILocalSymbol => "Local",
            IParameterSymbol => "Parameter",
            INamespaceSymbol => "Namespace",
            INamedTypeSymbol { TypeKind: TypeKind.Interface } => "Interface",
            INamedTypeSymbol { TypeKind: TypeKind.Enum } => "Enum",
            INamedTypeSymbol { TypeKind: TypeKind.Struct } => "Struct",
            INamedTypeSymbol => "Class",
            IEventSymbol => "Event",
            _ => symbol.Kind.ToString()
        };
    }

    private static string Describe(ISymbol[] overloads)
    {
        var description = overloads[0].ToDisplayString(DescriptionFormat);
        return overloads.Length == 1 ? description : $"{description} (+{overloads.Length - 1} overloads)";
    }

    private static ScriptProblem ToProblem(Diagnostic diagnostic)
    {
        var severity = diagnostic.Severity == DiagnosticSeverity.Error
            ? ScriptDiagnosticSeverity.Error
            : ScriptDiagnosticSeverity.Warning;
        if (!diagnostic.Location.IsInSource)
        {
            return new ScriptProblem(severity, diagnostic.Id, diagnostic.GetMessage(CultureInfo.InvariantCulture), -1, 0, 0, 0);
        }

        var span = diagnostic.Location.SourceSpan;
        var start = diagnostic.Location.GetLineSpan().StartLinePosition;
        return new ScriptProblem(
            severity, diagnostic.Id, diagnostic.GetMessage(CultureInfo.InvariantCulture), span.Start, span.Length, start.Line + 1, start.Character + 1);
    }
}
