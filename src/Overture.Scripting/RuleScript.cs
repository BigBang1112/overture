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
    public const string ResponseHook = "OnResponse";

    /// <summary>The C# version of rules scripts; the editor must use the same one.</summary>
    public const LanguageVersion Language = LanguageVersion.CSharp15;

    private static readonly ScriptOptions Options = ScriptOptions.Default
        .WithLanguageVersion(Language)
        .WithReferences(typeof(object).Assembly, typeof(Enumerable).Assembly, typeof(Uri).Assembly, typeof(Request).Assembly)
        .WithImports("System", "System.Collections.Generic", "System.Linq", "System.Text", "Overture.Scripting.Api")
        .WithOptimizationLevel(OptimizationLevel.Release);

    private readonly Action<Request>? _onRequest;
    private readonly Action<Response>? _onResponse;

    private RuleScript(int version, Action<Request>? onRequest, Action<Response>? onResponse)
    {
        Version = version;
        _onRequest = onRequest;
        _onResponse = onResponse;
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

        var scriptClass = script.GetCompilation().ScriptClass;
        var hasRequestHook = scriptClass?.GetMembers(RequestHook).Any() == true;
        var hasResponseHook = scriptClass?.GetMembers(ResponseHook).Any() == true;
        var runnable = script;
        if (hasRequestHook || hasResponseHook)
        {
            // Ending the script with conversions of the method groups checks the hooks' signatures and returns them,
            // without the user having to register them. It is one submission, so the hooks' parameter types and the
            // delegates' are the same symbols even when several scripts compile at once.
            var trailer = "\n#line hidden\nnew System.Delegate[] { " +
                (hasRequestHook ? $"(System.Action<Overture.Scripting.Api.Request>){RequestHook}" : "null") + ", " +
                (hasResponseHook ? $"(System.Action<Overture.Scripting.Api.Response>){ResponseHook}" : "null") + " }";
            runnable = CSharpScript.Create<object>(load.Source + trailer, Options);
            if (runnable.Compile(cancellationToken).Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
            {
                var expected = new List<string>();
                if (hasRequestHook)
                {
                    expected.Add($"{RequestHook} as `void {RequestHook}(Request request)`");
                }

                if (hasResponseHook)
                {
                    expected.Add($"{ResponseHook} as `void {ResponseHook}(Response response)`");
                }

                diagnostics.Add(new ScriptDiagnostic(ScriptDiagnosticSeverity.Error, "OVR0001", 0, 0,
                    $"Declare {string.Join(" and ", expected)}, without overloads."));
                return Failed(load.Version, diagnostics);
            }
        }

        try
        {
            var state = await runnable.RunAsync(cancellationToken: cancellationToken);
            var hooks = state.ReturnValue as Delegate?[];
            var onRequest = hooks?[0] as Action<Request>;
            var onResponse = hooks?[1] as Action<Response>;
            return (new RuleScript(load.Version, onRequest, onResponse),
                new ScriptLoaded(load.Version, true, onRequest is not null, onResponse is not null, diagnostics));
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
        return Run(call.CallId, new Request(call.Request), _onRequest, RequestHook);
    }

    /// <summary>Runs <c>OnResponse</c>; an exception it throws becomes the reply's error.</summary>
    public RuleCompleted RunResponse(RunResponseRule call)
    {
        return Run(call.CallId, new Response(call.Response), _onResponse, ResponseHook);
    }

    private static string Describe(Exception exception)
    {
        return $"{exception.GetType().Name}: {exception.Message}";
    }

    private static (RuleScript? Script, ScriptLoaded Reply) Failed(int version, IReadOnlyList<ScriptDiagnostic> diagnostics)
    {
        return (null, new ScriptLoaded(version, false, false, false, diagnostics));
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

    private RuleCompleted Run<TMessage>(long callId, TMessage message, Action<TMessage>? hook, string name)
        where TMessage : Message
    {
        try
        {
            hook?.Invoke(message);
            return new RuleCompleted(callId, Version, message.Headers.Edits, message.ReplacedBody, null);
        }
        catch (Exception exception)
        {
            return new RuleCompleted(callId, Version, message.Headers.Edits, message.ReplacedBody, $"{name} threw {Describe(exception)}");
        }
    }
}
