namespace Overture.Contracts.Ipc.Worker;

/// <summary>
/// Where the rules worker puts replacement bodies too long to send inline. The proxy gives each worker its own folder
/// and takes over each file the worker reports, deleting it when it is no longer needed; it deletes the folder, with
/// any file written for a call it gave up on, when the worker exits.
/// </summary>
public static class ReplacementFiles
{
    /// <summary>The worker's command-line option that names its folder.</summary>
    public const string FolderOption = "--replacement-folder";

    /// <summary>The file for the replacement body of call <paramref name="callId"/>.</summary>
    public static string PathFor(string folder, long callId)
    {
        return Path.Combine(folder, $"{callId}.body");
    }

    /// <summary>The folder named on the worker's command line, if any.</summary>
    public static string? FromArguments(IReadOnlyList<string> arguments)
    {
        var index = arguments.ToList().IndexOf(FolderOption);
        return index >= 0 && index + 1 < arguments.Count && arguments[index + 1].Length > 0 ? arguments[index + 1] : null;
    }
}
