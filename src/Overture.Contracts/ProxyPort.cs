using System.Globalization;

namespace Overture.Contracts;

/// <summary>The loopback port clients configure as their proxy, which stays the same between runs.</summary>
public static class ProxyPort
{
    /// <summary>Close to the familiar 8888, but different, so Overture can run next to other debugging proxies.</summary>
    public const int Default = 8866;

    /// <summary>The proxy's command-line option; 0 asks for any free port, which only tests use.</summary>
    public const string Option = "--port";

    public static bool IsValid(int port)
    {
        return port is > 0 and <= 65535;
    }

    /// <summary>Reads the port from the proxy's command line, using <see cref="Default"/> when none is given.</summary>
    public static bool TryParseArguments(IReadOnlyList<string> arguments, out int port)
    {
        port = Default;
        for (var index = 0; index < arguments.Count; index++)
        {
            if (arguments[index] != Option)
            {
                continue;
            }

            return index + 1 < arguments.Count &&
                int.TryParse(arguments[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
                (port == 0 || IsValid(port));
        }

        return true;
    }
}
