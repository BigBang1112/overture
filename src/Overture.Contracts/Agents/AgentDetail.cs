namespace Overture.Contracts.Agents;

/// <summary>How much of a capture agents see. Secrets are redacted at every level.</summary>
public enum AgentDetail
{
    /// <summary>The method, URL, status, and timings.</summary>
    Summary,

    /// <summary>The summary and the headers.</summary>
    Headers,

    /// <summary>The summary, the headers, and text bodies cut to 16 KB.</summary>
    HeadersAndBodies
}
