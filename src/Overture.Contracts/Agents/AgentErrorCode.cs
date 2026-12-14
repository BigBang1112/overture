namespace Overture.Contracts.Agents;

public enum AgentErrorCode
{
    /// <summary>The helper and the desktop speak different versions of the channel.</summary>
    VersionMismatch,

    /// <summary>The desktop isn't running, so the helper couldn't connect.</summary>
    DesktopNotRunning,

    /// <summary>The desktop accepted the connection but didn't answer in time.</summary>
    NoAnswer,

    /// <summary>The user hasn't let agents see captures.</summary>
    AccessOff,

    /// <summary>No capture has the ID.</summary>
    NotFound,

    /// <summary>The capture was cleared from the desktop.</summary>
    Cleared,

    /// <summary>The capture exists but isn't shared with agents.</summary>
    NotShared,

    /// <summary>The user hasn't let agents control recording or the app's selection.</summary>
    ControlOff,

    /// <summary>The proxy isn't running, so recording can't change.</summary>
    ProxyNotRunning,

    /// <summary>The request was malformed or out of range.</summary>
    InvalidRequest,

    /// <summary>The user hasn't let agents read or propose rules.</summary>
    RulesOff,

    /// <summary>A proposed rules script doesn't compile.</summary>
    InvalidScript
}
