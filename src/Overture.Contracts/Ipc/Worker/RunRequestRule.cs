namespace Overture.Contracts.Ipc.Worker;

/// <param name="CallId">Matches the reply to this call; the proxy ignores replies to calls it gave up on.</param>
public sealed record RunRequestRule(long CallId, RuleRequest Request) : WorkerCommand;
