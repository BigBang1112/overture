namespace Overture.Contracts;

/// <summary>Where the proxy writes captured bodies, which the desktop chooses for each proxy run.</summary>
public static class CaptureFolder
{
    /// <summary>The proxy's command-line option naming the folder for captured bodies.</summary>
    public const string Option = "--captures";

    /// <summary>Reads the folder from the proxy's command line, or null when none is given.</summary>
    public static string? FromArguments(IReadOnlyList<string> arguments)
    {
        for (var index = 0; index + 1 < arguments.Count; index++)
        {
            if (arguments[index] == Option && arguments[index + 1].Length > 0)
            {
                return arguments[index + 1];
            }
        }

        return null;
    }

    /// <summary>Removes a folder of captured bodies, leaving it if a file is still in use.</summary>
    public static bool TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
