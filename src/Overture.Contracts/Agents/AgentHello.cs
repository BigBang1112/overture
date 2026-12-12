namespace Overture.Contracts.Agents;

public sealed record AgentHello(int ProtocolVersion) : AgentRequest;
