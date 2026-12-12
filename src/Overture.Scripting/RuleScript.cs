using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;
using Overture.Scripting.Api;

namespace Overture.Scripting;

/// <summary>A compiled rules script and the hooks it defines.</summary>
internal sealed class RuleScript
{
    public const string RequestHook = "OnRequest";

    /// <summary>The C# version of rules scripts; the editor must use the same one.</summary>
    public const LanguageVersion Language = LanguageVersion.CSharp15;

    private const string HookSignature = "void OnRequest(Request request)";
    private const string HookTrailer = "\n#line hidden\n(System.Action<Overture.Scripting.Api.Request>)" + RequestHook;

    private static readonly ScriptOptions Options = ScriptOptions.Default
        .WithLanguageVersion(Language)
        .WithReferences(typeof(object).Assembly, typeof(Enumerable).Assembly, typeof(Uri).Assembly, typeof(Request).Assembly)
        .WithImports("System", "System.Collections.Generic", "System.Linq", "System.Text", "Overture.Scripting.Api")
        .WithOptimizationLevel(OptimizationLevel.Release);

    private readonly Action<Request>? _onRequest;

    private RuleScript(int version, Action<Request>? onRequest)
    {
        Version = version;
        _onRequest = onRequest;
    }

    public int Version { get; }

    /// <summary>Compiles the script and runs its top-level code once.</summary>
    /// <returns>The script, or <see langword="null"/> if it failed, and the reply that describes the result.</returns>
    public static async Task<(RuleScript? Script, ScriptLoaded Reply)> LoadAsync(
        LoadScript load, CancellationToken cancellationToken)
    {
        var script = CSharpScript.Create(load.Source, Options);
        var compiled = script.Compile(cancellationToken);
        var diagnostics = compiled
            .Where(diagnostic => !diagnostic.IsSuppressed && diagnostic.Severity >= DiagnosticSeverity.Warning)
            .Select(ToContract)
            .ToList();
        if (compiled.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            return Failed(load.Version, diagnostics);
        }

        var definesHook = script.GetCompilation().ScriptClass?.GetMembers(RequestHook).Any() == true;
        var runnable = script;
        if (definesHook)
        {
            // Ending the script with a conversion of the method group checks the hook's signature and returns it,
            // without the user having to register it. It is one submission, so the hook's Request type and the
            // delegate's are the same symbol even when several scripts compile at once.
            runnable = CSharpScript.Create<object>(load.Source + HookTrailer, Options);
            if (runnable.Compile(cancellationToken).Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
            {
                diagnostics.Add(new ScriptDiagnostic(ScriptDiagnosticSeverity.Error, "OVR0001", 0, 0,
                    $"Declare {RequestHook} as `{HookSignature}`, without overloads."));
                return Failed(load.Version, diagnostics);
            }
        }

        try
        {
            var state = await runnable.RunAsync(cancellationToken: cancellationToken);
            var hook = definesHook ? (Action<Request>)state.ReturnValue : null;
            return (new RuleScript(load.Version, hook), new ScriptLoaded(load.Version, true, hook is not null, diagnostics));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            diagnostics.Add(new ScriptDiagnostic(ScriptDiagnosticSeverity.Error, "OVR0002", 0, 0,
                $"The script's top-level code threw {Describe(exception)}"));
            return Failed(load.Version, diagnostics);
        }
    }

    /// <summary>Runs <c>OnRequest</c>; an exception it throws becomes the reply's error.</summary>
    public RuleCompleted RunRequest(RunRequestRule call)
    {
        var request = new Request(call.Request);
        try
        {
            _onRequest?.Invoke(request);
            return new RuleCompleted(call.CallId, Version, request.Headers.Edits, null);
        }
        catch (Exception exception)
        {
            return new RuleCompleted(call.CallId, Version, request.Headers.Edits, $"{RequestHook} threw {Describe(exception)}");
        }
    }

    private static string Describe(Exception exception)
    {
        return $"{exception.GetType().Name}: {exception.Message}";
    }

    private static (RuleScript? Script, ScriptLoaded Reply) Failed(int version, IReadOnlyList<ScriptDiagnostic> diagnostics)
    {
        return (null, new ScriptLoaded(version, false, false, diagnostics));
    }

    private static ScriptDiagnostic ToContract(Diagnostic diagnostic)
    {
        var severity = diagnostic.Severity == DiagnosticSeverity.Error
            ? ScriptDiagnosticSeverity.Error
            : ScriptDiagnosticSeverity.Warning;
        if (!diagnostic.Location.IsInSource)
        {
            return new ScriptDiagnostic(severity, diagnostic.Id, 0, 0, diagnostic.GetMessage());
        }

        var start = diagnostic.Location.GetLineSpan().StartLinePosition;
        return new ScriptDiagnostic(severity, diagnostic.Id, start.Line + 1, start.Character + 1, diagnostic.GetMessage());
    }
}
