namespace Overture.Contracts.Rules;

public static class RuleLimits
{
    /// <summary>
    /// The largest body rules can read or write. Larger bodies, and bodies without a Content-Length, stream through
    /// unbuffered and rules see none.
    /// </summary>
    public const int MaxBodyLength = 256 * 1024;
}
