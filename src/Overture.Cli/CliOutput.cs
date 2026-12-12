using System.Text;

namespace Overture.Cli;

/// <summary>
/// Writes a command's result to stdout and problems to stderr, as UTF-8. Only commands other than
/// <c>overture mcp</c> use it, since that one's stdout carries MCP messages.
/// </summary>
internal static class CliOutput
{
    public const string Usage = """
        Usage:
          overture mcp
              Runs the MCP server that lets agents use Overture's captures.
          overture captures list [--host <host>] [--status <1-5>] [--method <method>]
                                 [--newer-than <id>] [--before <id>] [--limit <1-200>] [--json]
              Lists the captured requests agents may see, newest first.
          overture captures get <id> [--json]
              Shows one captured request in as much detail as the user shares.
          overture captures wait [--host <host>] [--status <1-5>] [--method <method>]
                                 [--after <id>] [--timeout <1-60>] [--json]
              Waits for the next matching request agents may see, and shows it once it has finished.

        --status 4 means 4xx responses. Overture must be running. Exit codes: 0 done; 1 Overture said no, isn't
        running, or nothing arrived in time; 2 wrong arguments.
        """;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static void Out(string text)
    {
#pragma warning disable RS0030 // The captures commands own stdout; overture mcp never calls this.
        Write(Console.OpenStandardOutput(), text);
#pragma warning restore RS0030
    }

    public static void Error(string text)
    {
#pragma warning disable RS0030
        Write(Console.OpenStandardError(), text);
#pragma warning restore RS0030
    }

    /// <summary>Says what was wrong with the arguments, then how to use the commands.</summary>
    public static int UsageError(string? problem)
    {
        Error(problem is null ? Usage : problem + "\n\n" + Usage);
        return 2;
    }

    private static void Write(Stream stream, string text)
    {
        using var writer = new StreamWriter(stream, Utf8);
        writer.Write(text);
        writer.Write('\n');
    }
}
