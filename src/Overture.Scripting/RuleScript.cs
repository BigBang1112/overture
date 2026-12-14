using System.Globalization;
using Microsoft.CodeAnalysis;
using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;
using Overture.Scripting.Api;

namespace Overture.Scripting;

/// <summary>A compiled rules script and the hooks it defines.</summary>
internal sealed class RuleScript
{
    public const string RequestHook = "OnRequest";
    public const string ResponseHook = "OnResponse";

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
        var script = RuleCompilation.Create(load.Source);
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
            runnable = RuleCompilation.Create(load.Source + trailer);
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
    /// <param name="replacementFolder">
    /// Where to write a replacement too long to send inline; without one, replacements are limited to
    /// <see cref="RuleLimits.InlineBodyLength"/>.
    /// </param>
    public RuleCompleted RunRequest(RunRequestRule call, string? replacementFolder = null)
    {
        var request = call.Request;
        return Run(call.CallId, request.Body, request.BodyPath, request.BodyLimit, replacementFolder,
            (body, limit) => new Request(request, body, limit), _onRequest, RequestHook);
    }

    /// <summary>Runs <c>OnResponse</c>, like <see cref="RunRequest"/>.</summary>
    public RuleCompleted RunResponse(RunResponseRule call, string? replacementFolder = null)
    {
        var response = call.Response;
        return Run(call.CallId, response.Body, response.BodyPath, response.BodyLimit, replacementFolder,
            (body, limit) => new Response(response, body, limit), _onResponse, ResponseHook);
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
            return new ScriptDiagnostic(severity, diagnostic.Id, 0, 0, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        var start = diagnostic.Location.GetLineSpan().StartLinePosition;
        return new ScriptDiagnostic(severity, diagnostic.Id, start.Line + 1, start.Character + 1, diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    /// <param name="inlineBody">The body sent in the frame, if it was short enough.</param>
    /// <param name="bodyPath">The proxy's file holding the body, when it was too long to send inline.</param>
    /// <param name="bodyLimit">The largest body the rule can set, if the proxy allows more than the inline length.</param>
    /// <param name="create">Creates the message from the original body and the largest body the rule can set.</param>
    private RuleCompleted Run<TMessage>(
        long callId,
        byte[]? inlineBody,
        string? bodyPath,
        int? bodyLimit,
        string? replacementFolder,
        Func<byte[]?, int, TMessage> create,
        Action<TMessage>? hook,
        string name)
        where TMessage : Message
    {
        byte[]? original;
        try
        {
            original = bodyPath is null ? inlineBody : ReadOriginal(bodyPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new RuleCompleted(callId, Version, [], null,
                $"{name} did not run because the rules worker could not read the body ({exception.GetType().Name}).");
        }

        // Without a folder for files, a replacement can only travel inline.
        var limit = bodyLimit ?? RuleLimits.InlineBodyLength;
        var message = create(original, replacementFolder is null ? Math.Min(limit, RuleLimits.InlineBodyLength) : limit);
        try
        {
            hook?.Invoke(message);
        }
        catch (Exception exception)
        {
            // The proxy forwards the original, so the replacement is neither sent nor written.
            return new RuleCompleted(callId, Version, message.Headers.Edits, null, $"{name} threw {Describe(exception)}");
        }

        // An answer's body travels the way a replacement body does; an empty one, as no body at all.
        var request = message as Request;
        var answer = request?.Answer;
        var replacement = answer is null ? message.ReplacedBody : request!.AnswerBody is { Length: > 0 } body ? body : null;
        if (replacement is null || replacement.Length <= RuleLimits.InlineBodyLength)
        {
            return new RuleCompleted(callId, Version, message.Headers.Edits, replacement, null, Answer: answer);
        }

        try
        {
            WriteReplacement(
                ReplacementFiles.PathFor(
                    replacementFolder ?? throw new IOException("The worker has no folder for replacement bodies."),
                    callId),
                replacement);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new RuleCompleted(callId, Version, message.Headers.Edits, null,
                $"The rules worker could not pass on the replacement body ({exception.GetType().Name}).");
        }

        return new RuleCompleted(callId, Version, message.Headers.Edits, null, null, replacement.Length, answer);
    }

    private static byte[] ReadOriginal(string path)
    {
        // The proxy holds the file open and deletes it when the exchange ends, so it is shared for deletion too.
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var body = new byte[RandomAccess.GetLength(handle)];
        var read = 0;
        while (read < body.Length)
        {
            var count = RandomAccess.Read(handle, body.AsSpan(read), read);
            if (count == 0)
            {
                throw new EndOfStreamException("The body file ended early.");
            }

            read += count;
        }

        return body;
    }

    private static void WriteReplacement(string path, byte[] replacement)
    {
        try
        {
            // A new file each call: the proxy takes it over once the reply names it.
            using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete);
            RandomAccess.Write(handle, replacement, 0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A partial file would otherwise stay until the worker exits; the reply reports the failure instead.
            try
            {
                File.Delete(path);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }

            throw;
        }
    }
}
