using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Overture.Contracts.Ipc.Events;
using Overture.Contracts.Ipc.Worker;
using Overture.Contracts.Rules;
using Overture.Proxy.Http;

namespace Overture.Proxy.Rules;

/// <summary>
/// Runs the user's rules script in a worker process that starts only when rules are configured. Loads and restarts
/// happen one at a time, in order; rules for requests run concurrently and never hold up forwarding for longer than
/// <see cref="RuleTimeout"/>.
/// </summary>
/// <param name="bodyFolder">Where <see cref="RuleBody"/> files go while rules run; the proxy's capture folder.</param>
internal sealed class RuleHost(Action<RulesChanged> report, string bodyFolder, ILogger logger) : IAsyncDisposable
{
    public static readonly TimeSpan RuleTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(1);

    /// <summary>The most of a rule's error text a capture keeps.</summary>
    private const int MaxErrorLength = 4 * 1024;

    private readonly Channel<Func<CancellationToken, Task>> _operations =
        Channel.CreateUnbounded<Func<CancellationToken, Task>>(new UnboundedChannelOptions { SingleReader = true });

    private readonly Lock _gate = new();
    private RuleWorker? _worker;
    private ActiveScript? _active;
    private int _lastVersion;
    private volatile int _bodyLimit = RuleLimits.DefaultBodyLimit;

    /// <summary>Where the files of long bodies offered to rules go, and each worker's folder for replacements.</summary>
    public string BodyFolder => bodyFolder;

    /// <summary>The largest body rules can read or write, in bytes; larger bodies stream through unbuffered.</summary>
    public int BodyLimit => _bodyLimit;

    /// <summary>Whether requests need to go through <see cref="RunRequestRuleAsync"/>.</summary>
    public bool HasRequestRule
    {
        get
        {
            lock (_gate)
            {
                return _active?.HasRequestRule == true;
            }
        }
    }

    /// <summary>Whether responses need to go through <see cref="RunResponseRuleAsync"/>.</summary>
    public bool HasResponseRule
    {
        get
        {
            lock (_gate)
            {
                return _active?.HasResponseRule == true;
            }
        }
    }

    /// <summary>Queues a script to load, or <see langword="null"/> to stop rules; the result is reported.</summary>
    public void Configure(string? script)
    {
        _operations.Writer.TryWrite(cancellationToken => ConfigureAsync(script, cancellationToken));
    }

    /// <summary>Changes <see cref="BodyLimit"/> for rule calls from now on; ignores a limit the user can't pick.</summary>
    public void SetBodyLimit(int mebibytes)
    {
        if (RuleLimits.IsValidBodyLimit(mebibytes))
        {
            _bodyLimit = mebibytes * RuleLimits.BytesPerMiB;
        }
    }

    /// <summary>Carries out queued loads and restarts until cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var operation in _operations.Reader.ReadAllAsync(cancellationToken))
            {
                await operation(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Runs <c>OnRequest</c>. Returns <see langword="null"/> when no request rule is loaded; otherwise the run, whose
    /// edits the caller still has to validate.
    /// </summary>
    public Task<RuleResult?> RunRequestRuleAsync(RuleRequest request, CancellationToken cancellationToken)
    {
        return RunAsync(
            "OnRequest", "request", active => active.HasRequestRule, id => new RunRequestRule(id, request), cancellationToken);
    }

    /// <summary>Runs <c>OnResponse</c>, like <see cref="RunRequestRuleAsync"/>.</summary>
    public Task<RuleResult?> RunResponseRuleAsync(RuleResponse response, CancellationToken cancellationToken)
    {
        return RunAsync(
            "OnResponse", "response", active => active.HasResponseRule, id => new RunResponseRule(id, response), cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _operations.Writer.TryComplete();
        RuleWorker? worker;
        lock (_gate)
        {
            worker = _worker;
            _worker = null;
            _active = null;
        }

        if (worker is not null)
        {
            await worker.DisposeAsync();
        }
    }

    private static string Describe(ScriptDiagnostic diagnostic)
    {
        return diagnostic.Line == 0 ? diagnostic.Message : $"Line {diagnostic.Line}: {diagnostic.Message}";
    }

    private async Task<RuleResult?> RunAsync(
        string hook,
        string message,
        Func<ActiveScript, bool> defines,
        Func<long, WorkerCommand> createCall,
        CancellationToken cancellationToken)
    {
        RuleWorker? worker;
        ActiveScript? active;
        lock (_gate)
        {
            worker = _worker;
            active = _active;
        }

        if (active is null || !defines(active))
        {
            return null;
        }

        if (worker is null)
        {
            return Failed(active, RuleOutcome.Failed,
                $"The rules worker is restarting, so the original {message} was forwarded.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RuleTimeout);
        try
        {
            var completed = await worker.RunAsync(createCall, timeout.Token);
            if (EditBytes(completed.Edits) > HttpWireHead.MaxHeadBytes)
            {
                // Never applicable, and each capture records its rules' edits, so they aren't kept either.
                worker.Discard(completed);
                return new RuleResult(new CapturedRuleRun(completed.ScriptVersion, RuleOutcome.InvalidEdit, [],
                    $"The rule's {completed.Edits.Count} header edits are too large: together they exceed the " +
                    $"{HttpWireHead.MaxHeadBytes / 1024} KB a header section can hold. None were applied, and the " +
                    $"original {message} was forwarded."), null);
            }

            if (completed.Error is not null)
            {
                worker.Discard(completed);
                return new RuleResult(new CapturedRuleRun(completed.ScriptVersion, RuleOutcome.Failed, completed.Edits,
                    $"{Shorten(completed.Error)} The original {message} was forwarded."), null);
            }

            // Ownership passes to the result's receiver, which forwards or disposes it.
#pragma warning disable CA2000
            var file = worker.OpenReplacement(completed);
#pragma warning restore CA2000
            if (completed.FileBodyLength is not null && file is null)
            {
                return new RuleResult(new CapturedRuleRun(completed.ScriptVersion, RuleOutcome.Failed, completed.Edits,
                    $"The rules worker did not finish writing the replacement body, so the original {message} was " +
                    "forwarded."), null);
            }

            return new RuleResult(new CapturedRuleRun(completed.ScriptVersion, RuleOutcome.Applied, completed.Edits, null),
                completed.Body, file, completed.Answer);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            Restart(worker, "a rule did not finish in time");
            var seconds = RuleTimeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture);
            return Failed(active, RuleOutcome.TimedOut,
                $"{hook} did not finish within {seconds} seconds, so the original {message} was forwarded and the " +
                "rules worker was restarted.");
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            Restart(worker, "the worker stopped unexpectedly");
            return Failed(active, RuleOutcome.Failed,
                $"The rules worker stopped unexpectedly, so the original {message} was forwarded.");
        }
    }

    /// <summary>The size of the header fields the edits would write.</summary>
    private static long EditBytes(IReadOnlyList<HeaderEdit> edits)
    {
        return edits.Sum(edit => (long)Encoding.UTF8.GetByteCount(edit.Name) +
            (edit.Value is null ? 0 : Encoding.UTF8.GetByteCount(edit.Value)) + ": \r\n".Length);
    }

    /// <summary>Keeps a script's error text, which can quote anything, from swelling the capture.</summary>
    private static string Shorten(string error)
    {
        return error.Length <= MaxErrorLength ? error : error[..MaxErrorLength] + "…";
    }

    private static RuleResult Failed(ActiveScript active, RuleOutcome outcome, string error)
    {
        return new RuleResult(new CapturedRuleRun(active.Version, outcome, [], error), null);
    }

    private void Restart(RuleWorker failed, string reason)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_worker, failed))
            {
                // Another call already noticed, or the script was turned off.
                return;
            }

            _worker = null;
        }

        ProxyLog.RuleWorkerRestarting(logger, reason);
        _operations.Writer.TryWrite(async cancellationToken =>
        {
            await failed.DisposeAsync();
            // Keeps a script that crashes the worker on every request from restarting it in a tight loop.
            await Task.Delay(RestartDelay, cancellationToken);
            await StartWorkerAsync(cancellationToken);
        });
    }

    private async Task ConfigureAsync(string? script, CancellationToken cancellationToken)
    {
        if (script is null)
        {
            RuleWorker? previous;
            lock (_gate)
            {
                previous = _worker;
                _worker = null;
                _active = null;
            }

            if (previous is not null)
            {
                await previous.DisposeAsync();
            }

            ProxyLog.RulesStopped(logger);
            report(new RulesChanged(false, null, null, [], null));
            return;
        }

        var version = ++_lastVersion;
        RuleWorker? worker;
        lock (_gate)
        {
            worker = _worker;
            if (worker is { HasExited: true })
            {
                _worker = null;
            }
        }

        if (worker is { HasExited: true })
        {
            await worker.DisposeAsync();
            worker = null;
        }

        worker ??= await StartWorkerAsync(cancellationToken);
        if (worker is null)
        {
            Report(version, [], "Overture could not start the rules worker.");
            return;
        }

        ScriptLoaded loaded;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(LoadTimeout);
            try
            {
                loaded = await worker.LoadAsync(version, script, timeout.Token);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException &&
                !cancellationToken.IsCancellationRequested)
            {
                // The worker is stuck in the script's top-level code, or exited; replace it with one running the last
                // valid script.
                lock (_gate)
                {
                    if (ReferenceEquals(_worker, worker))
                    {
                        _worker = null;
                    }
                }

                await worker.DisposeAsync();
                await StartWorkerAsync(cancellationToken);
                Report(version, [], exception is IOException
                    ? "The rules worker stopped while loading the script."
                    : $"The script did not finish loading within {LoadTimeout.TotalSeconds:0} seconds. Check its top-level code.");
                return;
            }
        }

        ProxyLog.RulesLoaded(logger, version, loaded.Succeeded);
        if (loaded.Succeeded)
        {
            lock (_gate)
            {
                _active = new ActiveScript(version, script, loaded.HasRequestRule, loaded.HasResponseRule);
            }

            Report(version, loaded.Diagnostics, null);
            return;
        }

        var firstError = loaded.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity == ScriptDiagnosticSeverity.Error);
        Report(version, loaded.Diagnostics,
            firstError is null ? "The script could not be loaded." : Describe(firstError));
    }

    /// <summary>Starts a worker running the active script, if any; returns it, or <see langword="null"/> on failure.</summary>
    private async Task<RuleWorker?> StartWorkerAsync(CancellationToken cancellationToken)
    {
        ActiveScript? active;
        lock (_gate)
        {
            active = _active;
        }

        RuleWorker? worker = null;
        try
        {
            try
            {
                // Ownership passes to _worker below; the finally disposes it on every other path.
#pragma warning disable CA2000
                worker = new RuleWorker(logger, bodyFolder);
#pragma warning restore CA2000
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
            {
                ProxyLog.RuleWorkerFailed(logger, exception.GetType().FullName);
                return null;
            }

            if (active is not null && !await ReloadAsync(worker, active, cancellationToken))
            {
                ProxyLog.RuleWorkerFailed(logger, "the active script did not reload");
                lock (_gate)
                {
                    _active = null;
                }

                report(new RulesChanged(false, null, null, [],
                    $"The rules worker restarted but could not reload version {active.Version}, so rules are off."));
                return null;
            }

            var started = worker;
            lock (_gate)
            {
                _worker = worker;
            }

            // The host owns it now.
            worker = null;
            return started;
        }
        finally
        {
            if (worker is not null)
            {
                await worker.DisposeAsync();
            }
        }
    }

    private static async Task<bool> ReloadAsync(RuleWorker worker, ActiveScript active, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(LoadTimeout);
        try
        {
            return (await worker.LoadAsync(active.Version, active.Source, timeout.Token)).Succeeded;
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException &&
            !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private void Report(int submittedVersion, IReadOnlyList<ScriptDiagnostic> diagnostics, string? error)
    {
        ActiveScript? active;
        lock (_gate)
        {
            active = _active;
        }

        if (error is not null && active is not null)
        {
            error += $" Version {active.Version} is still running.";
        }

        report(new RulesChanged(active is not null, active?.Version, submittedVersion, diagnostics, error));
    }
}
