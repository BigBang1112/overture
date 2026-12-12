using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Overture.Scripting.Api;

namespace Overture.Scripting;

/// <summary>How rules scripts compile. The worker and the desktop's editor share it, so they report the same errors.</summary>
internal static class RuleCompilation
{
    /// <summary>The C# version of rules scripts.</summary>
    public const LanguageVersion Language = LanguageVersion.CSharp15;

    public static ScriptOptions Options { get; } = ScriptOptions.Default
        .WithLanguageVersion(Language)
        .WithReferences(typeof(object).Assembly, typeof(Enumerable).Assembly, typeof(Uri).Assembly, typeof(Request).Assembly)
        .WithImports("System", "System.Collections.Generic", "System.Linq", "System.Text", "Overture.Scripting.Api")
        .WithOptimizationLevel(OptimizationLevel.Release);

    public static Script<object> Create(string source)
    {
        return CSharpScript.Create(source, Options);
    }
}
