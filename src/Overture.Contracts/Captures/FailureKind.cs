namespace Overture.Contracts.Captures;

/// <summary>What ended a failed exchange, when that is known well enough to say in a word.</summary>
public enum FailureKind
{
    /// <summary>The client closed its connection, perhaps because it had waited long enough.</summary>
    ClientClosed,

    /// <summary>The server closed or reset its connection.</summary>
    ServerClosed,

    /// <summary>A step Overture limits, such as connecting to the server, took too long.</summary>
    TimedOut
}
