using Overture.Cli;

return args switch
{
    ["mcp"] => await McpCommand.RunAsync(CancellationToken.None),
    _ => Usage()
};

static int Usage()
{
    // Usage goes to stderr; stdout belongs to the MCP channel.
#pragma warning disable RS0030
    Console.Error.WriteLine("Usage: overture mcp    Runs the MCP server that lets agents read Overture's captures.");
#pragma warning restore RS0030
    return 2;
}
