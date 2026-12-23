using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Overture.Scripting;
using Overture.Scripting.Api;

namespace Overture.Desktop.Rules;

/// <summary>Completions that depend on where they are written: contents of strings, argument names, and rule hooks.</summary>
internal static partial class ScriptAnalyzer
{
    private static readonly string[] HttpMethods =
        ["CONNECT", "DELETE", "GET", "HEAD", "OPTIONS", "PATCH", "POST", "PUT", "QUERY", "TRACE"];

    /// <summary>Common header fields that rules can set.</summary>
    private static readonly string[] HeaderNames =
    [
        "Accept", "Accept-Encoding", "Accept-Language", "Accept-Ranges", "Access-Control-Allow-Credentials",
        "Access-Control-Allow-Headers", "Access-Control-Allow-Methods", "Access-Control-Allow-Origin",
        "Access-Control-Expose-Headers", "Access-Control-Max-Age", "Access-Control-Request-Headers",
        "Access-Control-Request-Method", "Age", "Allow", "Authorization", "Cache-Control", "Content-Disposition",
        "Content-Encoding", "Content-Language", "Content-Location", "Content-Range", "Content-Security-Policy",
        "Content-Type", "Cookie", "Cross-Origin-Embedder-Policy", "Cross-Origin-Opener-Policy",
        "Cross-Origin-Resource-Policy", "Date", "ETag", "Expires", "Forwarded", "If-Match", "If-Modified-Since",
        "If-None-Match", "If-Range", "If-Unmodified-Since", "Last-Modified", "Link", "Location", "Origin",
        "Permissions-Policy", "Pragma", "Range", "Referer", "Referrer-Policy", "Retry-After", "Server", "Set-Cookie",
        "Strict-Transport-Security", "User-Agent", "Vary", "Via", "WWW-Authenticate", "X-Content-Type-Options",
        "X-Correlation-ID", "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "X-Frame-Options",
        "X-Request-ID", "X-Requested-With"
    ];

    /// <summary>Header fields that rules can read but that Overture manages.</summary>
    private static readonly string[] ManagedHeaderNames = ["Connection", "Content-Length", "Host", "Transfer-Encoding"];

    private static bool IsLiteral(SyntaxToken token)
    {
        return token.Kind() is SyntaxKind.StringLiteralToken or SyntaxKind.NumericLiteralToken or
            SyntaxKind.CharacterLiteralToken or SyntaxKind.SingleLineRawStringLiteralToken or
            SyntaxKind.MultiLineRawStringLiteralToken or SyntaxKind.Utf8StringLiteralToken or
            SyntaxKind.InterpolatedStringStartToken or SyntaxKind.InterpolatedVerbatimStringStartToken or
            SyntaxKind.InterpolatedSingleLineRawStringStartToken or SyntaxKind.InterpolatedMultiLineRawStringStartToken or
            SyntaxKind.InterpolatedStringTextToken or SyntaxKind.InterpolatedStringEndToken;
    }

    /// <summary>What a plain string can contain where the script writes a header name or compares the method.</summary>
    private static ScriptCompletions CompleteString(
        SyntaxToken token, string source, int position, SemanticModel model, CancellationToken cancellationToken)
    {
        var start = token.SpanStart + 1;
        var isClosed = token.Span.Length > 1 && source[token.Span.End - 1] == '"';
        if (!token.IsKind(SyntaxKind.StringLiteralToken) || source[token.SpanStart] != '"' || position < start ||
            (isClosed && position == token.Span.End) || token.Parent is not LiteralExpressionSyntax literal)
        {
            return ScriptCompletions.None;
        }

        string kind;
        IEnumerable<string> values;
        var names = HeaderNamesFor(literal, model, cancellationToken);
        if (names is not null)
        {
            kind = "Header";
            values = names;
        }
        else if (IsComparedWithMethod(literal, model, cancellationToken))
        {
            kind = "HTTP method";
            values = HttpMethods;
        }
        else
        {
            return ScriptCompletions.None;
        }

        var items = values
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(value => new ScriptCompletion(value, kind, value) { AcceptedByTyping = false })
            .ToArray();
        return new ScriptCompletions(start, position - start, items) { InString = true };
    }

    /// <summary>The header names that fit a string, or null when it isn't the name of a header.</summary>
    private static IEnumerable<string>? HeaderNamesFor(
        LiteralExpressionSyntax literal, SemanticModel model, CancellationToken cancellationToken)
    {
        if (literal.Parent is not ArgumentSyntax { Parent: BaseArgumentListSyntax list } argument ||
            (argument.NameColon is not null ? argument.NameColon.Name.Identifier.ValueText != "name" : list.Arguments[0] != argument))
        {
            return null;
        }

        switch (list.Parent)
        {
            case ElementAccessExpressionSyntax access when IsHeaders(access.Expression):
                return HeaderNames.Concat(ManagedHeaderNames);

            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax call } when IsHeaders(call.Expression):
                return call.Name.Identifier.ValueText is nameof(Headers.Contains) or nameof(Headers.GetValues)
                    ? HeaderNames.Concat(ManagedHeaderNames)
                    : HeaderNames;

            // Such as request.Respond(200, new() { ["Content-Type"] = … }).
            case ImplicitElementAccessSyntax
                when list.FirstAncestorOrSelf<InvocationExpressionSyntax>()?.Expression is MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: nameof(Request.Respond)
                } respond && TypeName(respond.Expression, model, cancellationToken) == nameof(Request):
                return HeaderNames;

            default:
                return null;
        }

        bool IsHeaders(ExpressionSyntax expression)
        {
            return TypeName(expression, model, cancellationToken) == nameof(Headers);
        }
    }

    /// <summary>Whether a string is compared with a message's method, by an operator or in a pattern.</summary>
    private static bool IsComparedWithMethod(
        LiteralExpressionSyntax literal, SemanticModel model, CancellationToken cancellationToken)
    {
        var other = literal.Parent switch
        {
            BinaryExpressionSyntax binary when binary.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression =>
                binary.Left == literal ? binary.Right : binary.Left,
            ConstantPatternSyntax pattern =>
                pattern.Ancestors().SkipWhile(node => node is PatternSyntax).FirstOrDefault() is IsPatternExpressionSyntax test
                    ? test.Expression
                    : null,
            _ => null
        };
        return other is not null &&
            model.GetSymbolInfo(other, cancellationToken).Symbol is IPropertySymbol { Name: nameof(Request.Method) } property &&
            IsRuleApi(property.ContainingType);
    }

    /// <summary>The names of the parameters of the call whose argument starts after a token.</summary>
    private static IEnumerable<ScriptCompletion> ArgumentNames(
        SyntaxToken before, SemanticModel model, CancellationToken cancellationToken)
    {
        if (before.Kind() is not (SyntaxKind.OpenParenToken or SyntaxKind.CommaToken) ||
            before.Parent is not ArgumentListSyntax { Parent: { } call } list)
        {
            return [];
        }

        var overloads = call switch
        {
            InvocationExpressionSyntax invocation => model.GetMemberGroup(invocation.Expression, cancellationToken),
            ObjectCreationExpressionSyntax creation => model.GetMemberGroup(creation, cancellationToken),
            _ => []
        };
        var used = list.Arguments
            .Select(argument => argument.NameColon?.Name.Identifier.ValueText)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var position = list.Arguments.GetSeparators().Count(separator => separator.SpanStart <= before.SpanStart);
        return overloads
            .OfType<IMethodSymbol>()
            .SelectMany(method => method.Parameters)
            .Where(parameter => parameter.Ordinal >= position && !used.Contains(parameter.Name))
            .DistinctBy(parameter => parameter.Name, StringComparer.Ordinal)
            .Select(parameter => new ScriptCompletion(
                parameter.Name + ":", "Argument", parameter.ToDisplayString(DescriptionFormat))
            {
                ValueType = ValueTypeOf(parameter),
                Insertion = parameter.Name + ": ",
                AcceptedByTyping = false
            });
    }

    /// <summary>Whole hooks, where a new method of the script can start.</summary>
    private static IEnumerable<ScriptCompletion> RuleHooks(SyntaxToken before, string source, int start)
    {
        var lineStart = source.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        var typed = start > lineStart ? source[lineStart..start].Trim() : string.Empty;
        if (typed is not ("" or "void") ||
            before.Parent?.AncestorsAndSelf().Any(node => node is BlockSyntax or BaseTypeDeclarationSyntax &&
                node.Span.End > start) == true)
        {
            return [];
        }

        return new[] { (RuleScript.RequestHook, nameof(Request)), (RuleScript.ResponseHook, nameof(Response)) }
            .Select(hook =>
            {
                var signature = $"void {hook.Item1}({hook.Item2} {hook.Item2.ToLowerInvariant()})";
                return new ScriptCompletion(hook.Item1, "Rule", signature)
                {
                    Insertion = (typed.Length == 0 ? signature : signature["void ".Length..]) + "\n{\n    \n}",
                    CaretFromEnd = "\n}".Length,
                    AcceptedByTyping = false
                };
            });
    }

    /// <summary>The name of an expression's type when it belongs to the rules API.</summary>
    private static string? TypeName(ExpressionSyntax expression, SemanticModel model, CancellationToken cancellationToken)
    {
        var type = model.GetTypeInfo(expression, cancellationToken).Type;
        return type is not null && IsRuleApi(type) ? type.Name : null;
    }

    private static bool IsRuleApi(ITypeSymbol type)
    {
        return type.ContainingAssembly?.Name == typeof(Request).Assembly.GetName().Name;
    }
}
