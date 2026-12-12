using Overture.Cli;

return args switch
{
    ["mcp"] => await McpCommand.RunAsync(CancellationToken.None),
    ["captures", .. var rest] => await CapturesCommand.RunAsync(rest, CancellationToken.None),
    _ => CliOutput.UsageError(null)
};
