namespace Overture.Contracts.Agents;

public enum AgentErrorCode
{
    /// <summary>The helper and the desktop speak different versions of the channel.</summary>
    VersionMismatch,

    /// <summary>The desktop isn't running, so the helper couldn't connect.</summary>
    DesktopNotRunning,

    /// <summary>The user hasn't let agents see captures.</summary>
    AccessOff,

    /// <summary>No capture has the ID.</summary>
    NotFound,

    /// <summary>The capture was cleared from the desktop.</summary>
    Cleared,

    /// <summary>The capture exists but isn't shared with agents.</summary>
    NotShared,

    /// <summary>The request was malformed or out of range.</summary>
    InvalidRequest
}
