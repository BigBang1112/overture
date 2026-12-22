using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Overture.Contracts.Rules;
using Overture.Scripting;

namespace Overture.Desktop.Rules;

/// <summary>Compiler diagnostics and completion for the editor, compiled exactly as the rules worker compiles scripts.</summary>
internal static partial class ScriptAnalyzer
{
    private static readonly SymbolDisplayFormat DescriptionFormat = new(
        SymbolDisplayGlobalNamespaceStyle.Omitted,
        SymbolDisplayTypeQualificationStyle.NameOnly,
        SymbolDisplayGenericsOptions.IncludeTypeParameters,
        SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeContainingType |
            SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeRef,
        SymbolDisplayDelegateStyle.NameAndSignature,
        SymbolDisplayExtensionMethodStyle.Default,
        SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName |
            SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeDefaultValue,
        SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        SymbolDisplayLocalOptions.IncludeType,
        SymbolDisplayKindOptions.None,
        SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly string[] Keywords =
    [
        "and", "as", "async", "await", "bool", "break", "byte", "case", "catch", "char", "class", "const", "continue",
        "decimal", "default", "do", "double", "else", "enum", "false", "finally", "float", "for", "foreach", "from",
        "if", "in", "int", "interface", "is", "long", "nameof", "new", "not", "null", "object", "or", "orderby", "out",
        "private", "public", "readonly", "record", "ref", "return", "sbyte", "select", "short", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "ushort", "using", "var",
        "void", "when", "where", "while", "with", "yield"
    ];

    /// <summary>
    /// Analyzes in the background, for text the user may change meanwhile. Being canceled is routine then, so it is a
    /// result rather than an exception that leaves the background work, which would stop a debugger at every keystroke.
    /// </summary>
    /// <returns>The analysis, or null if it was canceled.</returns>
    public static Task<T?> RunAsync<T>(Func<CancellationToken, T?> analyze, CancellationToken cancellationToken)
        where T : class
    {
        return Task.Run(
            () =>
            {
                try
                {
                    return cancellationToken.IsCancellationRequested ? null : analyze(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }
            },
            CancellationToken.None);
    }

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
        var extras = Enumerable.Empty<ScriptCompletion>();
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
            if (IsLiteral(token) && start <= token.Span.End)
            {
                return CompleteString(token, source, position, model, cancellationToken);
            }

            if (root.FindTrivia(Math.Max(0, start - 1)).Kind() is SyntaxKind.SingleLineCommentTrivia or
                SyntaxKind.MultiLineCommentTrivia or SyntaxKind.SingleLineDocumentationCommentTrivia)
            {
                return ScriptCompletions.None;
            }

            symbols = model.LookupSymbols(start);
            keywords = Keywords;
            extras = start == 0 ? RuleHooks(default, source, start) : ArgumentNames(token, model, cancellationToken)
                .Concat(RuleHooks(token, source, start));
        }

        var items = symbols
            .Where(symbol => symbol.CanBeReferencedByName && !symbol.IsImplicitlyDeclared)
            .Where(symbol => symbol is not INamedTypeSymbol { IsScriptClass: true })
            .Where(symbol => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.NotApplicable ||
                symbol.ContainingType is { IsScriptClass: true })
            .GroupBy(symbol => symbol.Name, StringComparer.Ordinal)
            .Select(group => new ScriptCompletion(group.Key, KindOf(group.First()), Describe(group.ToArray()))
            {
                ValueType = ValueTypeOf(group.First())
            })
            .Concat(extras)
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

    private static string? ValueTypeOf(ISymbol symbol)
    {
        var type = symbol switch
        {
            IMethodSymbol method => method.ReturnType,
            IPropertySymbol property => property.Type,
            IFieldSymbol field => field.Type,
            ILocalSymbol local => local.Type,
            IParameterSymbol parameter => parameter.Type,
            IEventSymbol @event => @event.Type,
            _ => null
        };
        return type is null or IErrorTypeSymbol ? null : type.ToDisplayString(DescriptionFormat);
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
