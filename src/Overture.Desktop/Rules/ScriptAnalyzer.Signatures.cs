using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Overture.Scripting;

namespace Overture.Desktop.Rules;

/// <summary>The parameters of the call the user is writing.</summary>
internal static partial class ScriptAnalyzer
{
    private static readonly SymbolDisplayFormat SignatureHeadFormat = DescriptionFormat
        .WithMemberOptions(SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeContainingType);

    /// <summary>The overloads of the innermost call whose arguments contain <paramref name="position"/>, or null outside of one.</summary>
    public static ScriptSignatures? Signatures(string source, int position, CancellationToken cancellationToken)
    {
        position = Math.Clamp(position, 0, source.Length);
        var compilation = RuleCompilation.Create(source).GetCompilation();
        var tree = compilation.SyntaxTrees.Single();
        if (ArgumentsAround(tree.GetRoot(cancellationToken), position) is not { Parent: { } call } list)
        {
            return null;
        }

        var model = compilation.GetSemanticModel(tree);
        var overloads = OverloadsOf(call, model, cancellationToken)
            .OrderBy(method => method.Parameters.Length)
            .ToArray();
        if (overloads.Length == 0)
        {
            return null;
        }

        var index = list.Arguments.GetSeparators().Count(separator => separator.Span.End <= position);
        var name = index < list.Arguments.Count ? list.Arguments[index].NameColon?.Name.Identifier.ValueText : null;
        var items = overloads.Select(method => new ScriptSignature(
                HeadOf(method),
                method.Parameters.Select(parameter => parameter.ToDisplayString(DescriptionFormat)).ToArray(),
                ActiveParameter(method, index, name)))
            .ToArray();

        // The overload the compiler picked, unless the user is already past its parameters.
        var chosen = model.GetSymbolInfo(call, cancellationToken).Symbol;
        var selected = Array.FindIndex(overloads, method => SymbolEqualityComparer.Default.Equals(method, chosen));
        if (selected < 0 || (list.Arguments.Count > 0 && items[selected].ActiveParameter < 0))
        {
            selected = Math.Max(0, Array.FindIndex(items, item => item.ActiveParameter >= 0));
        }

        return new ScriptSignatures(list.OpenParenToken.SpanStart, items, selected);
    }

    private static ArgumentListSyntax? ArgumentsAround(SyntaxNode root, int position)
    {
        var token = root.FindToken(Math.Max(0, position - 1));
        if (token.SpanStart >= position)
        {
            // The caret is in the space before a token, such as on a new line after a comma.
            token = token.GetPreviousToken();
        }

        // A statement inside a lambda is not an argument of the call the lambda is passed to.
        return token.Parent?.AncestorsAndSelf()
            .TakeWhile(node => node is not BlockSyntax)
            .OfType<ArgumentListSyntax>()
            .FirstOrDefault(list => list.OpenParenToken.Span.End <= position &&
                (list.CloseParenToken.IsMissing || position <= list.CloseParenToken.SpanStart));
    }

    private static IEnumerable<IMethodSymbol> OverloadsOf(
        SyntaxNode call, SemanticModel model, CancellationToken cancellationToken)
    {
        if (call is BaseObjectCreationExpressionSyntax creation)
        {
            return model.GetTypeInfo(creation, cancellationToken).Type is INamedTypeSymbol type
                ? type.InstanceConstructors.Where(constructor => constructor.DeclaredAccessibility == Accessibility.Public)
                : [];
        }

        if (call is not InvocationExpressionSyntax invocation)
        {
            return [];
        }

        var methods = model.GetMemberGroup(invocation.Expression, cancellationToken).OfType<IMethodSymbol>().ToArray();
        return methods.Length == 0 &&
            model.GetTypeInfo(invocation.Expression, cancellationToken).Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke }
                ? [invoke]
                : methods;
    }

    private static string HeadOf(IMethodSymbol method)
    {
        return method.MethodKind == MethodKind.Constructor
            ? "new " + method.ContainingType.ToDisplayString(DescriptionFormat)
            : method.ToDisplayString(SignatureHeadFormat);
    }

    private static int ActiveParameter(IMethodSymbol method, int index, string? name)
    {
        if (name is not null)
        {
            return method.Parameters.FirstOrDefault(parameter => parameter.Name == name)?.Ordinal ?? -1;
        }

        var last = method.Parameters.Length - 1;
        return index <= last ? index : last >= 0 && method.Parameters[last].IsParams ? last : -1;
    }
}
